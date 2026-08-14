using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Providers.Runtime;

internal sealed class ProviderConnectionProbeSettings
{
    public ProviderConnectionProbeSettings(
        string presetId,
        ProviderProtocol protocol,
        string baseUrl,
        ProviderAuthScheme authScheme,
        string apiKeyHeaderName,
        string? apiKey,
        string modelId,
        IReadOnlyDictionary<string, string> defaultHeaders,
        IReadOnlyDictionary<string, string> customHeaders,
        int timeoutSeconds,
        bool requiresApiKey)
    {
        PresetId = presetId;
        Protocol = protocol;
        BaseUrl = baseUrl;
        AuthScheme = authScheme;
        ApiKeyHeaderName = apiKeyHeaderName;
        ApiKey = apiKey;
        ModelId = modelId;
        DefaultHeaders = defaultHeaders;
        CustomHeaders = customHeaders;
        TimeoutSeconds = timeoutSeconds;
        RequiresApiKey = requiresApiKey;
    }

    public string PresetId { get; }
    public ProviderProtocol Protocol { get; }
    public string BaseUrl { get; }
    public ProviderAuthScheme AuthScheme { get; }
    public string ApiKeyHeaderName { get; }
    public string? ApiKey { get; }
    public string ModelId { get; }
    public IReadOnlyDictionary<string, string> DefaultHeaders { get; }
    public IReadOnlyDictionary<string, string> CustomHeaders { get; }
    public int TimeoutSeconds { get; }
    public bool RequiresApiKey { get; }

    public override string ToString()
    {
        return nameof(ProviderConnectionProbeSettings);
    }
}

internal sealed record ProviderConnectionProbeResult(
    ProviderVerificationOutcome Outcome,
    int? LatencyMilliseconds);

internal sealed class ProviderConnectionProbe
{
    private const int MaxResponseBytes = 64 * 1024;
    private const string VerificationPrompt = "Reply with OK.";

    private static readonly HashSet<string> ManagedHeaderNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Length", "Content-Type", "Content-Encoding",
            "Content-Range", "Connection", "Expect", "Host",
            "Proxy-Authenticate", "Proxy-Authorization", "TE",
            "Trailer", "Transfer-Encoding", "Upgrade"
        };

    private static readonly HttpClient SharedHttpClient =
        CreateSharedHttpClient();

    private readonly HttpClient _httpClient;

    public ProviderConnectionProbe()
        : this(SharedHttpClient)
    {
    }

    internal ProviderConnectionProbe(HttpMessageHandler handler)
        : this(CreateTestHttpClient(handler))
    {
    }

    private ProviderConnectionProbe(HttpClient httpClient)
    {
        _httpClient = httpClient ??
            throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<ProviderConnectionProbeResult> ProbeAsync(
        ProviderConnectionProbeSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryCreateEndpoint(settings, out Uri? endpoint))
        {
            return new ProviderConnectionProbeResult(
                ProviderVerificationOutcome.InvalidEndpoint,
                LatencyMilliseconds: null);
        }

        if (!TryBuildHeaders(
                settings,
                out IReadOnlyDictionary<string, string> headers,
                out ProviderVerificationOutcome headerFailure))
        {
            return new ProviderConnectionProbeResult(
                headerFailure,
                LatencyMilliseconds: null);
        }

        if (settings.TimeoutSeconds <= 0 ||
            !TryCreateRequestBody(settings, out byte[] requestBody))
        {
            return new ProviderConnectionProbeResult(
                ProviderVerificationOutcome.RequestRejected,
                LatencyMilliseconds: null);
        }

        using HttpRequestMessage? request = CreateRequest(
            endpoint,
            requestBody,
            headers);

        if (request is null)
        {
            return new ProviderConnectionProbeResult(
                ProviderVerificationOutcome.RequestRejected,
                LatencyMilliseconds: null);
        }

        return await SendAsync(
            request,
            settings,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProviderConnectionProbeResult> SendAsync(
        HttpRequestMessage request,
        ProviderConnectionProbeSettings settings,
        CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            using CancellationTokenSource timeoutSource =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            timeoutSource.CancelAfter(
                TimeSpan.FromSeconds(settings.TimeoutSeconds));

            using HttpResponseMessage response =
                await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeoutSource.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return WithLatency(
                    MapStatusCode(response.StatusCode),
                    stopwatch);
            }

            byte[]? responseBody = await ReadBoundedBodyAsync(
                response,
                timeoutSource.Token).ConfigureAwait(false);

            return WithLatency(
                responseBody is null
                    ? ProviderVerificationOutcome.InvalidSuccessPayload
                    : ValidateSuccessEnvelope(
                        settings.Protocol,
                        responseBody),
                stopwatch);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return WithLatency(
                ProviderVerificationOutcome.TimedOut,
                stopwatch);
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        catch (Exception exception)
            when (exception is HttpRequestException or IOException)
        {
            return WithLatency(
                ProviderVerificationOutcome.NetworkUnavailable,
                stopwatch);
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException)
        {
            return WithLatency(
                ProviderVerificationOutcome.RequestRejected,
                stopwatch);
        }
        catch (Exception)
        {
            return WithLatency(
                ProviderVerificationOutcome.RemoteRequestFailed,
                stopwatch);
        }
    }

    internal static bool TryNormalizeBaseUrl(
        string baseUrl,
        [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;

        if (!Uri.TryCreate(
                baseUrl,
                UriKind.Absolute,
                out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        UriBuilder builder = new(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.IdnHost.ToLowerInvariant(),
            Fragment = string.Empty,
            Path = uri.AbsolutePath.TrimEnd('/')
        };

        if (uri.IsDefaultPort)
        {
            builder.Port = -1;
        }

        string absolute = builder.Uri.AbsoluteUri;

        if (string.IsNullOrEmpty(builder.Query))
        {
            absolute = absolute.TrimEnd('/');
        }

        normalized = absolute;
        return true;
    }

    private static HttpClient CreateSharedHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            AutomaticDecompression =
                DecompressionMethods.GZip |
                DecompressionMethods.Deflate |
                DecompressionMethods.Brotli,
            MaxResponseHeadersLength = 64,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static HttpClient CreateTestHttpClient(
        HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        return new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static bool TryCreateEndpoint(
        ProviderConnectionProbeSettings settings,
        [NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = null;

        if (!TryNormalizeBaseUrl(
                settings.BaseUrl,
                out string? normalizedBaseUrl) ||
            !Uri.TryCreate(
                normalizedBaseUrl,
                UriKind.Absolute,
                out Uri? baseUri))
        {
            return false;
        }

        bool isHttps = string.Equals(
            baseUri.Scheme,
            Uri.UriSchemeHttps,
            StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = string.Equals(
                baseUri.Scheme,
                Uri.UriSchemeHttp,
                StringComparison.OrdinalIgnoreCase) &&
            baseUri.IsLoopback;

        if (!isHttps && !isLoopbackHttp)
        {
            return false;
        }

        if (!TryGetEndpointSuffix(settings, out string? suffix))
        {
            return false;
        }

        UriBuilder builder = new(baseUri);
        string path = builder.Path.TrimEnd('/');

        if (settings.Protocol == ProviderProtocol.AnthropicMessages &&
            path.EndsWith(
                "/v1",
                StringComparison.OrdinalIgnoreCase))
        {
            suffix = "/messages";
        }

        if (!path.EndsWith(
                suffix,
                StringComparison.OrdinalIgnoreCase))
        {
            path += suffix;
        }

        builder.Path = path;
        endpoint = builder.Uri;
        return true;
    }

    private static bool TryGetEndpointSuffix(
        ProviderConnectionProbeSettings settings,
        [NotNullWhen(true)] out string? suffix)
    {
        suffix = settings.Protocol switch
        {
            ProviderProtocol.OpenAICompatible or
                ProviderProtocol.AzureOpenAI => "/chat/completions",
            ProviderProtocol.AnthropicMessages => "/v1/messages",
            ProviderProtocol.OllamaNative => "/chat",
            _ => null
        };

        if (settings.Protocol != ProviderProtocol.GeminiNative)
        {
            return suffix is not null;
        }

        if (!TryNormalizeGeminiModelId(
                settings.ModelId,
                out string? modelId))
        {
            return false;
        }

        suffix = "/models/" +
            Uri.EscapeDataString(modelId) +
            ":generateContent";
        return true;
    }

    private static bool TryNormalizeGeminiModelId(
        string value,
        [NotNullWhen(true)] out string? normalized)
    {
        normalized = value;

        if (normalized.StartsWith(
                "models/",
                StringComparison.Ordinal))
        {
            normalized = normalized["models/".Length..];
        }

        if (normalized.Length == 0 ||
            normalized.Contains('/') ||
            normalized.Contains('\\'))
        {
            normalized = null;
            return false;
        }

        return true;
    }

    private static bool TryBuildHeaders(
        ProviderConnectionProbeSettings settings,
        out IReadOnlyDictionary<string, string> headers,
        out ProviderVerificationOutcome failure)
    {
        Dictionary<string, string> merged =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json"
            };

        if (!TryMergeHeaders(merged, settings.DefaultHeaders) ||
            !TryMergeHeaders(merged, settings.CustomHeaders))
        {
            headers = new Dictionary<string, string>();
            failure = ProviderVerificationOutcome.RequestRejected;
            return false;
        }

        if (!TryApplyAuthentication(settings, merged, out failure))
        {
            headers = new Dictionary<string, string>();
            return false;
        }

        headers = merged;
        return true;
    }

    private static bool TryApplyAuthentication(
        ProviderConnectionProbeSettings settings,
        IDictionary<string, string> headers,
        out ProviderVerificationOutcome failure)
    {
        failure = default;

        switch (settings.AuthScheme)
        {
            case ProviderAuthScheme.None:
                if (!settings.RequiresApiKey)
                {
                    return true;
                }

                failure =
                    ProviderVerificationOutcome.CredentialsUnavailable;
                return false;

            case ProviderAuthScheme.Bearer:
                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                {
                    failure =
                        ProviderVerificationOutcome.CredentialsUnavailable;
                    return false;
                }

                headers["Authorization"] = "Bearer " + settings.ApiKey;
                return true;

            case ProviderAuthScheme.ApiKeyHeader:
                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                {
                    failure =
                        ProviderVerificationOutcome.CredentialsUnavailable;
                    return false;
                }

                if (!IsValidHeaderName(settings.ApiKeyHeaderName) ||
                    ManagedHeaderNames.Contains(
                        settings.ApiKeyHeaderName) ||
                    headers.ContainsKey(settings.ApiKeyHeaderName))
                {
                    failure = ProviderVerificationOutcome.RequestRejected;
                    return false;
                }

                headers[settings.ApiKeyHeaderName] = settings.ApiKey;
                return true;

            default:
                failure = ProviderVerificationOutcome.RequestRejected;
                return false;
        }
    }

    private static bool TryMergeHeaders(
        IDictionary<string, string> destination,
        IReadOnlyDictionary<string, string> source)
    {
        foreach (KeyValuePair<string, string> header in source)
        {
            if (!IsValidHeaderName(header.Key) ||
                !IsValidHeaderValue(header.Value) ||
                ManagedHeaderNames.Contains(header.Key) ||
                string.Equals(
                    header.Key,
                    "Authorization",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            destination[header.Key] = header.Value;
        }

        return true;
    }

    private static bool IsValidHeaderName(string? value)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > ProviderRules.MaxHeaderNameLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            bool valid = (character >= 'a' && character <= 'z') ||
                (character >= 'A' && character <= 'Z') ||
                (character >= '0' && character <= '9') ||
                character is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or
                    '-' or '.' or '^' or '_' or '`' or '|' or '~';

            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidHeaderValue(string? value)
    {
        if (value is null || value.Length > ProviderRules.MaxHeaderValueLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is '\r' or '\n' or '\u007F' ||
                (character < '\u0020' && character != '\t'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryCreateRequestBody(
        ProviderConnectionProbeSettings settings,
        out byte[] body)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            switch (settings.Protocol)
            {
                case ProviderProtocol.OpenAICompatible:
                case ProviderProtocol.AzureOpenAI:
                    WriteOpenAiRequest(writer, settings);
                    break;
                case ProviderProtocol.AnthropicMessages:
                    WriteAnthropicRequest(writer, settings.ModelId);
                    break;
                case ProviderProtocol.GeminiNative:
                    WriteGeminiRequest(writer);
                    break;
                case ProviderProtocol.OllamaNative:
                    WriteOllamaRequest(writer, settings.ModelId);
                    break;
                default:
                    body = Array.Empty<byte>();
                    return false;
            }
        }

        body = stream.ToArray();
        return true;
    }

    private static void WriteOpenAiRequest(
        Utf8JsonWriter writer,
        ProviderConnectionProbeSettings settings)
    {
        writer.WriteStartObject();
        writer.WriteString("model", settings.ModelId);
        WriteMessages(writer);
        writer.WriteBoolean("stream", false);
        writer.WriteNumber(
            settings.Protocol == ProviderProtocol.AzureOpenAI ||
            string.Equals(
                settings.PresetId,
                "openai",
                StringComparison.Ordinal)
                ? "max_completion_tokens"
                : "max_tokens",
            8);
        writer.WriteEndObject();
    }

    private static void WriteAnthropicRequest(
        Utf8JsonWriter writer,
        string modelId)
    {
        writer.WriteStartObject();
        writer.WriteString("model", modelId);
        writer.WriteNumber("max_tokens", 8);
        WriteMessages(writer);
        writer.WriteEndObject();
    }

    private static void WriteGeminiRequest(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("contents");
        writer.WriteStartObject();
        writer.WriteStartArray("parts");
        writer.WriteStartObject();
        writer.WriteString("text", VerificationPrompt);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteStartObject("generationConfig");
        writer.WriteNumber("maxOutputTokens", 8);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteOllamaRequest(
        Utf8JsonWriter writer,
        string modelId)
    {
        writer.WriteStartObject();
        writer.WriteString("model", modelId);
        WriteMessages(writer);
        writer.WriteBoolean("stream", false);
        writer.WriteStartObject("options");
        writer.WriteNumber("num_predict", 8);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteMessages(Utf8JsonWriter writer)
    {
        writer.WriteStartArray("messages");
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WriteString("content", VerificationPrompt);
        writer.WriteEndObject();
        writer.WriteEndArray();
    }

    private static HttpRequestMessage? CreateRequest(
        Uri endpoint,
        byte[] body,
        IReadOnlyDictionary<string, string> headers)
    {
        HttpRequestMessage request = new(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.TryAddWithoutValidation(
            "Content-Type",
            "application/json; charset=utf-8");

        foreach (KeyValuePair<string, string> header in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(
                    header.Key,
                    header.Value) &&
                !request.Content.Headers.TryAddWithoutValidation(
                    header.Key,
                    header.Value))
            {
                request.Dispose();
                return null;
            }
        }

        return request;
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long length &&
            length > MaxResponseBytes)
        {
            return null;
        }

        await using Stream responseStream =
            await response.Content.ReadAsStreamAsync(
                cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8 * 1024];

        while (true)
        {
            int read = await responseStream.ReadAsync(
                chunk.AsMemory(0, chunk.Length),
                cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > MaxResponseBytes)
            {
                return null;
            }

            await buffer.WriteAsync(
                chunk.AsMemory(0, read),
                cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    private static ProviderVerificationOutcome ValidateSuccessEnvelope(
        ProviderProtocol protocol,
        byte[] responseBody)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                responseBody,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 32
                });
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return ProviderVerificationOutcome.InvalidSuccessPayload;
            }

            if (protocol == ProviderProtocol.GeminiNative &&
                HasGeminiBlockReason(root))
            {
                return ProviderVerificationOutcome.ContentBlocked;
            }

            bool valid = protocol switch
            {
                ProviderProtocol.OpenAICompatible or
                    ProviderProtocol.AzureOpenAI =>
                    IsOpenAiEnvelopeValid(root),
                ProviderProtocol.AnthropicMessages =>
                    IsAnthropicEnvelopeValid(root),
                ProviderProtocol.GeminiNative =>
                    IsGeminiEnvelopeValid(root),
                ProviderProtocol.OllamaNative =>
                    IsOllamaEnvelopeValid(root),
                _ => false
            };

            return valid
                ? ProviderVerificationOutcome.Succeeded
                : ProviderVerificationOutcome.InvalidSuccessPayload;
        }
        catch (JsonException)
        {
            return ProviderVerificationOutcome.InvalidSuccessPayload;
        }
    }

    private static bool IsOpenAiEnvelopeValid(JsonElement root)
    {
        return TryGetFirstArrayItem(root, "choices", out JsonElement choice) &&
            choice.ValueKind == JsonValueKind.Object &&
            choice.TryGetProperty("message", out JsonElement message) &&
            message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("content", out JsonElement content) &&
            content.ValueKind == JsonValueKind.String;
    }

    private static bool IsAnthropicEnvelopeValid(JsonElement root)
    {
        if (!root.TryGetProperty("type", out JsonElement type) ||
            type.ValueKind != JsonValueKind.String ||
            !string.Equals(
                type.GetString(),
                "message",
                StringComparison.Ordinal) ||
            !root.TryGetProperty("content", out JsonElement content) ||
            content.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object &&
                block.TryGetProperty("type", out JsonElement blockType) &&
                blockType.ValueKind == JsonValueKind.String &&
                string.Equals(
                    blockType.GetString(),
                    "text",
                    StringComparison.Ordinal) &&
                block.TryGetProperty("text", out JsonElement text) &&
                text.ValueKind == JsonValueKind.String)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasGeminiBlockReason(JsonElement root)
    {
        if (root.TryGetProperty(
                "promptFeedback",
                out JsonElement promptFeedback) &&
            promptFeedback.ValueKind == JsonValueKind.Object &&
            promptFeedback.TryGetProperty(
                "blockReason",
                out JsonElement blockReason) &&
            blockReason.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(blockReason.GetString()))
        {
            return true;
        }

        if (!root.TryGetProperty(
                "candidates",
                out JsonElement candidates) ||
            candidates.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind == JsonValueKind.Object &&
                candidate.TryGetProperty(
                    "finishReason",
                    out JsonElement finishReason) &&
                finishReason.ValueKind == JsonValueKind.String &&
                IsGeminiBlockedFinishReason(finishReason.GetString()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsGeminiBlockedFinishReason(string? value)
    {
        return value is
            "SAFETY" or
            "BLOCKLIST" or
            "PROHIBITED_CONTENT" or
            "SPII" or
            "RECITATION";
    }

    private static bool IsGeminiEnvelopeValid(JsonElement root)
    {
        if (!TryGetFirstArrayItem(
                root,
                "candidates",
                out JsonElement candidate) ||
            candidate.ValueKind != JsonValueKind.Object ||
            !candidate.TryGetProperty(
                "content",
                out JsonElement content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out JsonElement parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object &&
                part.TryGetProperty("text", out JsonElement text) &&
                text.ValueKind == JsonValueKind.String)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOllamaEnvelopeValid(JsonElement root)
    {
        return root.TryGetProperty("message", out JsonElement message) &&
            message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("content", out JsonElement content) &&
            content.ValueKind == JsonValueKind.String &&
            root.TryGetProperty("done", out JsonElement done) &&
            done.ValueKind is JsonValueKind.True;
    }

    private static bool TryGetFirstArrayItem(
        JsonElement root,
        string propertyName,
        out JsonElement first)
    {
        first = default;

        if (!root.TryGetProperty(propertyName, out JsonElement values) ||
            values.ValueKind != JsonValueKind.Array ||
            values.GetArrayLength() == 0)
        {
            return false;
        }

        first = values[0];
        return true;
    }

    private static ProviderVerificationOutcome MapStatusCode(
        HttpStatusCode statusCode)
    {
        int code = (int)statusCode;

        return statusCode switch
        {
            HttpStatusCode.Unauthorized =>
                ProviderVerificationOutcome.AuthenticationFailed,
            HttpStatusCode.Forbidden =>
                ProviderVerificationOutcome.PermissionDenied,
            HttpStatusCode.NotFound =>
                ProviderVerificationOutcome.EndpointOrModelNotFound,
            HttpStatusCode.TooManyRequests =>
                ProviderVerificationOutcome.RateLimitedOrQuotaExceeded,
            HttpStatusCode.RequestTimeout or
                HttpStatusCode.GatewayTimeout =>
                ProviderVerificationOutcome.TimedOut,
            HttpStatusCode.BadRequest or
                HttpStatusCode.UnprocessableEntity =>
                ProviderVerificationOutcome.RequestRejected,
            _ when code >= 500 && code <= 599 =>
                ProviderVerificationOutcome.ServiceUnavailable,
            _ => ProviderVerificationOutcome.RemoteRequestFailed
        };
    }

    private static ProviderConnectionProbeResult WithLatency(
        ProviderVerificationOutcome outcome,
        Stopwatch stopwatch)
    {
        stopwatch.Stop();
        long elapsed = stopwatch.ElapsedMilliseconds;
        int latency = elapsed >= int.MaxValue
            ? int.MaxValue
            : (int)Math.Max(elapsed, 0);

        return new ProviderConnectionProbeResult(outcome, latency);
    }
}
