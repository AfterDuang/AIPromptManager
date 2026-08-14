using System.Collections.Generic;

namespace AIPromptManager.Providers.Runtime;

internal enum ProviderRuntimeSettingsFailure
{
    SettingsUnavailable,
    NoDefaultProvider,
    DefaultProviderDisabled,
    DefaultModelUnavailable,
    SelectedProviderUnavailable,
    SelectedProviderDisabled,
    SelectedModelUnavailable,
    ReasoningOverrideUnsupported,
    ApiKeyUnavailable
}

internal sealed record ProviderRuntimeSettings(
    ProviderProtocol Protocol,
    string BaseUrl,
    ProviderAuthScheme AuthScheme,
    string ApiKeyHeaderName,
    string? ApiKey,
    string ModelId,
    int? MaxOutputTokens,
    ModelReasoningCapability ReasoningCapability,
    bool DefaultThinkingEnabled,
    ReasoningEffort DefaultReasoningEffort,
    IReadOnlyDictionary<string, string> DefaultHeaders,
    IReadOnlyDictionary<string, string> CustomHeaders,
    int TimeoutSeconds,
    int RetryCount,
    bool RequiresApiKey)
{
    public override string ToString()
    {
        return $"{nameof(ProviderRuntimeSettings)} {{ " +
            $"Protocol = {Protocol}, " +
            "Endpoint = <redacted>, " +
            $"AuthScheme = {AuthScheme}, " +
            $"ModelId = {ModelId}, " +
            "CredentialsAndHeaders = <redacted> }";
    }
}

internal sealed record ProviderRuntimeSettingsResult(
    bool IsSuccess,
    ProviderRuntimeSettings? Settings,
    ProviderRuntimeSettingsFailure? Failure)
{
    public static ProviderRuntimeSettingsResult Success(
        ProviderRuntimeSettings settings)
    {
        return new ProviderRuntimeSettingsResult(true, settings, null);
    }

    public static ProviderRuntimeSettingsResult Failed(
        ProviderRuntimeSettingsFailure failure)
    {
        return new ProviderRuntimeSettingsResult(false, null, failure);
    }
}
