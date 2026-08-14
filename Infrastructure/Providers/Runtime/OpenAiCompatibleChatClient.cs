using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Providers.Runtime;

internal enum ChatCompletionFailure
{
    ProviderNotConfigured,
    ProviderDisabled,
    ModelNotConfigured,
    ReasoningOverrideUnsupported,
    ApiKeyUnavailable,
    UnsupportedProtocol,
    InvalidEndpoint,
    SettingsUnavailable,
    TimedOut,
    RateLimited,
    RemoteRequestFailed,
    InvalidResponse
}

internal sealed record ChatCompletionResult(
    bool IsSuccess,
    string? Content,
    ChatCompletionFailure? Failure)
{
    public static ChatCompletionResult Success(string content)
    {
        return new ChatCompletionResult(true, content, null);
    }

    public static ChatCompletionResult Failed(ChatCompletionFailure failure)
    {
        return new ChatCompletionResult(false, null, failure);
    }
}

internal sealed class OpenAiCompatibleChatClient : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const int MaxRetryCount = ProviderRules.MaxRetryCount;

    private static readonly HashSet<string> ManagedHeaderNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Length",
            "Content-Type",
            "Content-Encoding",
            "Content-Range",
            "Connection",
            "Expect",
            "Host",
            "Proxy-Authenticate",
            "Proxy-Authorization",
            "TE",
            "Trailer",
            "Transfer-Encoding",
            "Upgrade"
        };

    private readonly ProviderSettingsService _settingsSource;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public OpenAiCompatibleChatClient(
        ProviderSettingsService settingsSource)
        : this(settingsSource, CreateHandler(), ownsHandler: true)
    {
    }

    internal OpenAiCompatibleChatClient(
        ProviderSettingsService settingsSource,
        HttpMessageHandler handler,
        bool ownsHandler = true)
    {
        _settingsSource = settingsSource ??
            throw new ArgumentNullException(nameof(settingsSource));
        ArgumentNullException.ThrowIfNull(handler);

        _httpClient = new HttpClient(handler, ownsHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _ownsHttpClient = true;
    }

    public async Task<ChatCompletionResult> CompleteAsync(
        string systemPrompt,
        string userPrompt,
        WorkbenchModelRequestSnapshot? modelRequest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemPrompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(userPrompt);

        ProviderRuntimeSettingsResult settingsResult =
            await _settingsSource.GetRuntimeSettingsAsync(
                modelRequest,
                cancellationToken).ConfigureAwait(false);

        if (!settingsResult.IsSuccess ||
            settingsResult.Settings is not ProviderRuntimeSettings settings)
        {
            return ChatCompletionResult.Failed(
                MapSettingsFailure(settingsResult.Failure));
        }

        if (settings.Protocol != ProviderProtocol.OpenAICompatible)
        {
            return ChatCompletionResult.Failed(
                ChatCompletionFailure.UnsupportedProtocol);
        }

        if (!TryCreateEndpoint(settings.BaseUrl, out Uri? endpoint))
        {
            return ChatCompletionResult.Failed(
                ChatCompletionFailure.InvalidEndpoint);
        }

        if (!TryBuildHeaders(
            settings,
            out IReadOnlyDictionary<string, string> headers,
            out ChatCompletionFailure headerFailure))
        {
            return ChatCompletionResult.Failed(headerFailure);
        }

        byte[] requestBody = CreateRequestBody(
            settings,
            systemPrompt,
            userPrompt);
        int retryCount = Math.Min(
            Math.Max(settings.RetryCount, 0),
            MaxRetryCount);

        for (int attempt = 0; attempt <= retryCount; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using HttpRequestMessage? request = CreateRequest(
                    endpoint,
                    requestBody,
                    headers);

                if (request is null)
                {
                    return ChatCompletionResult.Failed(
                        ChatCompletionFailure.SettingsUnavailable);
                }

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

                if (IsTransientStatus(response.StatusCode) &&
                    attempt < retryCount)
                {
                    TimeSpan delay = GetRetryDelay(response, attempt);
                    await Task.Delay(delay, cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return ChatCompletionResult.Failed(
                        MapStatusFailure(response.StatusCode));
                }

                byte[]? responseBody = await ReadBoundedBodyAsync(
                    response,
                    timeoutSource.Token).ConfigureAwait(false);

                if (responseBody is null ||
                    !TryExtractAssistantContent(
                        responseBody,
                        out string assistantContent))
                {
                    return ChatCompletionResult.Failed(
                        ChatCompletionFailure.InvalidResponse);
                }

                return ChatCompletionResult.Success(assistantContent);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt >= retryCount)
                {
                    return ChatCompletionResult.Failed(
                        ChatCompletionFailure.TimedOut);
                }
            }
            catch (Exception exception)
                when (exception is HttpRequestException or IOException)
            {
                if (attempt >= retryCount)
                {
                    return ChatCompletionResult.Failed(
                        ChatCompletionFailure.RemoteRequestFailed);
                }
            }

            await Task.Delay(
                GetBackoffDelay(attempt),
                cancellationToken).ConfigureAwait(false);
        }

        return ChatCompletionResult.Failed(
            ChatCompletionFailure.RemoteRequestFailed);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression =
                DecompressionMethods.GZip |
                DecompressionMethods.Deflate |
                DecompressionMethods.Brotli,
            MaxResponseHeadersLength = 64,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
    }

    private static bool TryCreateEndpoint(
        string baseUrl,
        [NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = null;

        if (!Uri.TryCreate(
                baseUrl,
                UriKind.Absolute,
                out Uri? baseUri) ||
            string.IsNullOrWhiteSpace(baseUri.Host) ||
            !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Fragment))
        {
            return false;
        }

        bool isHttps = string.Equals(
            baseUri.Scheme,
            Uri.UriSchemeHttps,
            StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp =
            string.Equals(
                baseUri.Scheme,
                Uri.UriSchemeHttp,
                StringComparison.OrdinalIgnoreCase) &&
            baseUri.IsLoopback;

        if (!isHttps && !isLoopbackHttp)
        {
            return false;
        }

        UriBuilder builder = new(baseUri);
        string path = builder.Path.TrimEnd('/');

        if (!path.EndsWith(
                "/chat/completions",
                StringComparison.OrdinalIgnoreCase))
        {
            path += "/chat/completions";
        }

        builder.Path = path;
        endpoint = builder.Uri;
        return true;
    }

    private static bool TryBuildHeaders(
        ProviderRuntimeSettings settings,
        out IReadOnlyDictionary<string, string> headers,
        out ChatCompletionFailure failure)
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
            failure = ChatCompletionFailure.SettingsUnavailable;
            return false;
        }

        switch (settings.AuthScheme)
        {
            case ProviderAuthScheme.None:
                if (settings.RequiresApiKey)
                {
                    headers = new Dictionary<string, string>();
                    failure = ChatCompletionFailure.SettingsUnavailable;
                    return false;
                }

                break;

            case ProviderAuthScheme.Bearer:
                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                {
                    headers = new Dictionary<string, string>();
                    failure = ChatCompletionFailure.ApiKeyUnavailable;
                    return false;
                }

                merged["Authorization"] = "Bearer " + settings.ApiKey;
                break;

            case ProviderAuthScheme.ApiKeyHeader:
                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                {
                    headers = new Dictionary<string, string>();
                    failure = ChatCompletionFailure.ApiKeyUnavailable;
                    return false;
                }

                if (string.IsNullOrWhiteSpace(settings.ApiKeyHeaderName) ||
                    ManagedHeaderNames.Contains(settings.ApiKeyHeaderName))
                {
                    headers = new Dictionary<string, string>();
                    failure = ChatCompletionFailure.SettingsUnavailable;
                    return false;
                }

                merged[settings.ApiKeyHeaderName] = settings.ApiKey;
                break;

            default:
                headers = new Dictionary<string, string>();
                failure = ChatCompletionFailure.SettingsUnavailable;
                return false;
        }

        headers = merged;
        failure = default;
        return true;
    }

    private static bool TryMergeHeaders(
        IDictionary<string, string> destination,
        IReadOnlyDictionary<string, string> source)
    {
        foreach (KeyValuePair<string, string> header in source)
        {
            if (ManagedHeaderNames.Contains(header.Key) ||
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

    private static byte[] CreateRequestBody(
        ProviderRuntimeSettings settings,
        string systemPrompt,
        string userPrompt)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("model", settings.ModelId);
            writer.WriteBoolean("stream", false);

            if (settings.MaxOutputTokens is int maxOutputTokens)
            {
                writer.WriteNumber("max_tokens", maxOutputTokens);
            }

            if (settings.ReasoningCapability ==
                ModelReasoningCapability.Toggle)
            {
                writer.WriteBoolean(
                    "enable_thinking",
                    settings.DefaultThinkingEnabled);
            }

            if (settings.ReasoningCapability ==
                    ModelReasoningCapability.Effort &&
                settings.DefaultThinkingEnabled &&
                settings.DefaultReasoningEffort !=
                    ReasoningEffort.ProviderDefault)
            {
                writer.WriteString(
                    "reasoning_effort",
                    ToReasoningEffortValue(
                        settings.DefaultReasoningEffort));
            }

            writer.WriteStartArray("messages");
            WriteMessage(writer, "system", systemPrompt);
            WriteMessage(writer, "user", userPrompt);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteMessage(
        Utf8JsonWriter writer,
        string role,
        string content)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", content);
        writer.WriteEndObject();
    }

    private static string ToReasoningEffortValue(
        ReasoningEffort effort)
    {
        return effort switch
        {
            ReasoningEffort.Minimal => "minimal",
            ReasoningEffort.Low => "low",
            ReasoningEffort.Medium => "medium",
            ReasoningEffort.High => "high",
            ReasoningEffort.XHigh => "xhigh",
            ReasoningEffort.Max => "max",
            _ => throw new InvalidOperationException(
                "默认思考强度无效。")
        };
    }

    private static HttpRequestMessage? CreateRequest(
        Uri endpoint,
        byte[] body,
        IReadOnlyDictionary<string, string> headers)
    {
        HttpRequestMessage request =
            new(HttpMethod.Post, endpoint)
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
                !request.Content!.Headers.TryAddWithoutValidation(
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
        byte[] chunk = new byte[16 * 1024];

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

    private static bool TryExtractAssistantContent(
        byte[] responseBody,
        out string content)
    {
        content = string.Empty;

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

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(
                    "choices",
                    out JsonElement choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return false;
            }

            JsonElement firstChoice = choices[0];

            if (firstChoice.ValueKind != JsonValueKind.Object ||
                !firstChoice.TryGetProperty(
                    "message",
                    out JsonElement message) ||
                message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty(
                    "content",
                    out JsonElement contentElement) ||
                contentElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string? value = contentElement.GetString();

            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            content = value;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;

        return statusCode is
                HttpStatusCode.RequestTimeout or
                HttpStatusCode.TooManyRequests ||
            code >= 500;
    }

    private static ChatCompletionFailure MapStatusFailure(
        HttpStatusCode statusCode)
    {
        return statusCode switch
        {
            HttpStatusCode.RequestTimeout =>
                ChatCompletionFailure.TimedOut,
            HttpStatusCode.TooManyRequests =>
                ChatCompletionFailure.RateLimited,
            _ => ChatCompletionFailure.RemoteRequestFailed
        };
    }

    private static TimeSpan GetRetryDelay(
        HttpResponseMessage response,
        int attempt)
    {
        TimeSpan? delta = response.Headers.RetryAfter?.Delta;

        if (delta is null &&
            response.Headers.RetryAfter?.Date is DateTimeOffset retryDate)
        {
            delta = retryDate - DateTimeOffset.UtcNow;
        }

        if (delta is TimeSpan requested && requested > TimeSpan.Zero)
        {
            return requested > TimeSpan.FromSeconds(2)
                ? TimeSpan.FromSeconds(2)
                : requested;
        }

        return GetBackoffDelay(attempt);
    }

    private static TimeSpan GetBackoffDelay(int attempt)
    {
        int milliseconds = 250 * (1 << Math.Min(attempt, 3));
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private static ChatCompletionFailure MapSettingsFailure(
        ProviderRuntimeSettingsFailure? failure)
    {
        return failure switch
        {
            ProviderRuntimeSettingsFailure.NoDefaultProvider or
                ProviderRuntimeSettingsFailure.SelectedProviderUnavailable =>
                ChatCompletionFailure.ProviderNotConfigured,
            ProviderRuntimeSettingsFailure.DefaultProviderDisabled or
                ProviderRuntimeSettingsFailure.SelectedProviderDisabled =>
                ChatCompletionFailure.ProviderDisabled,
            ProviderRuntimeSettingsFailure.DefaultModelUnavailable or
                ProviderRuntimeSettingsFailure.SelectedModelUnavailable =>
                ChatCompletionFailure.ModelNotConfigured,
            ProviderRuntimeSettingsFailure.ReasoningOverrideUnsupported =>
                ChatCompletionFailure.ReasoningOverrideUnsupported,
            ProviderRuntimeSettingsFailure.ApiKeyUnavailable =>
                ChatCompletionFailure.ApiKeyUnavailable,
            _ => ChatCompletionFailure.SettingsUnavailable
        };
    }
}
