using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Providers;

public static class ProviderRules
{
    public const int MaxDisplayNameLength = 80;
    public const int MaxModelDisplayNameLength = 80;
    public const int MaxBaseUrlLength = 2048;
    public const int MaxApiKeyLength = 8192;
    public const int MaxModelIdLength = 256;
    public const int MaxModelCount = 100;
    public const int MaxHeaderCount = 32;
    public const int MaxHeaderNameLength = 128;
    public const int MaxHeaderValueLength = 2048;
    public const int MinTimeoutSeconds = 5;
    public const int DefaultTimeoutSeconds = 120;
    public const int MaxTimeoutSeconds = 600;
    public const int MinRetryCount = 0;
    public const int MaxRetryCount = 10;
}

public enum ProviderProtocol
{
    OpenAICompatible,
    AnthropicMessages,
    GeminiNative,
    AzureOpenAI,
    OllamaNative
}

public enum ProviderBaseUrlMode
{
    Fixed,
    RegionChoice,
    Template,
    Custom
}

public enum ProviderAuthScheme
{
    None,
    Bearer,
    ApiKeyHeader
}

public enum ProviderModelReferenceKind
{
    ModelId,
    DeploymentName,
    OllamaModelName
}

public enum SecretChangeMode
{
    Keep,
    Replace,
    Remove
}

public enum ModelReasoningCapability
{
    Inherit = 0,
    Unsupported = 1,
    Toggle = 2,
    Effort = 3
}

public enum ReasoningEffort
{
    ProviderDefault = 0,
    Minimal = 1,
    Low = 2,
    Medium = 3,
    High = 4,
    XHigh = 5,
    Max = 6
}

public enum WorkbenchReasoningMode
{
    Default = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    XHigh = 4
}

public sealed record WorkbenchModelRequestSnapshot(
    Guid ProviderId,
    string ModelId,
    WorkbenchReasoningMode ReasoningMode);

public sealed record ProviderModelDto(
    string ModelId,
    string? DisplayName,
    int? ContextWindowTokens,
    int? MaxOutputTokens,
    ModelReasoningCapability ReasoningCapability,
    bool DefaultThinkingEnabled,
    ReasoningEffort DefaultReasoningEffort,
    ProviderModelVerificationDto Verification);

public sealed record SaveProviderModelCommand(
    string ModelId,
    string? DisplayName,
    int? ContextWindowTokens,
    int? MaxOutputTokens,
    ModelReasoningCapability ReasoningCapability,
    bool DefaultThinkingEnabled,
    ReasoningEffort DefaultReasoningEffort);

public sealed record ProviderEndpointOptionDto(
    string Id,
    string DisplayName,
    string BaseUrl);

public sealed record ProviderPresetDto(
    string Id,
    string DisplayName,
    string Description,
    string Category,
    ProviderProtocol Protocol,
    ProviderBaseUrlMode BaseUrlMode,
    string SuggestedBaseUrl,
    IReadOnlyList<ProviderEndpointOptionDto> EndpointOptions,
    ProviderAuthScheme AuthScheme,
    string ApiKeyHeaderName,
    ProviderModelReferenceKind ModelReferenceKind,
    IReadOnlyDictionary<string, string> DefaultHeaders,
    bool RequiresApiKey);

public sealed record ProviderProfileDto(
    Guid Id,
    string PresetId,
    string DisplayName,
    ProviderProtocol Protocol,
    string BaseUrl,
    ProviderAuthScheme AuthScheme,
    string ApiKeyHeaderName,
    IReadOnlyList<ProviderModelDto> Models,
    string DefaultModelId,
    IReadOnlyDictionary<string, string> CustomHeaders,
    int TimeoutSeconds,
    int RetryCount,
    bool IsEnabled,
    bool IsDefault,
    bool HasApiKey,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ProviderVerificationSummaryDto Verification);

public enum ProviderVerificationOutcome
{
    Unverified,
    Succeeded,
    CredentialsUnavailable,
    AuthenticationFailed,
    PermissionDenied,
    EndpointOrModelNotFound,
    RateLimitedOrQuotaExceeded,
    TimedOut,
    NetworkUnavailable,
    InvalidEndpoint,
    RequestRejected,
    ServiceUnavailable,
    InvalidSuccessPayload,
    ContentBlocked,
    RemoteRequestFailed
}

public enum ProviderVerificationAggregateOutcome
{
    Unverified,
    Incomplete,
    AllSucceeded,
    PartiallySucceeded,
    AllFailed
}

public sealed record ProviderModelVerificationDto(
    ProviderVerificationOutcome Outcome,
    DateTimeOffset? CheckedAtUtc,
    int? LatencyMilliseconds);

public sealed record ProviderVerificationSummaryDto(
    ProviderVerificationAggregateOutcome Outcome,
    int TotalModelCount,
    int AttemptedModelCount,
    int SucceededModelCount,
    DateTimeOffset? LastCheckedAtUtc,
    bool IsWorkbenchSupported)
{
    public bool IsConnectionAvailable =>
        Outcome == ProviderVerificationAggregateOutcome.AllSucceeded;
}

public enum ProviderVerificationProgressStage
{
    Starting,
    ModelStarted,
    ModelCompleted,
    Persisting
}

public sealed record ProviderVerificationProgressDto(
    Guid ProviderId,
    ProviderVerificationProgressStage Stage,
    int CompletedModelCount,
    int TotalModelCount,
    string? ModelId,
    ProviderModelVerificationDto? ModelResult);

public sealed record ProviderSettingsSnapshotDto(
    IReadOnlyList<ProviderProfileDto> Profiles,
    Guid? DefaultProviderId,
    DateTimeOffset? UpdatedAtUtc);

public sealed record SaveProviderProfileCommand(
    Guid? Id,
    string PresetId,
    string DisplayName,
    ProviderProtocol Protocol,
    string BaseUrl,
    ProviderAuthScheme AuthScheme,
    string ApiKeyHeaderName,
    IReadOnlyList<SaveProviderModelCommand> Models,
    string DefaultModelId,
    IReadOnlyDictionary<string, string> CustomHeaders,
    int TimeoutSeconds,
    int RetryCount,
    bool IsEnabled,
    bool MakeDefault,
    SecretChangeMode SecretChange,
    string? ApiKey);

public enum ProviderErrorCode
{
    InvalidPreset,
    InvalidDisplayName,
    DisplayNameTooLong,
    DuplicateDisplayName,
    InvalidBaseUrl,
    InvalidAuthScheme,
    InvalidAuthHeaderName,
    ApiKeyRequired,
    ApiKeyTooLong,
    InvalidModelId,
    InvalidModelDisplayName,
    InvalidContextWindowTokens,
    InvalidMaxOutputTokens,
    MaxOutputExceedsContextWindow,
    InvalidReasoningCapability,
    InvalidReasoningEffort,
    InvalidReasoningDefaults,
    TooManyModels,
    DuplicateModelId,
    DefaultModelRequired,
    DefaultModelNotFound,
    NoModelsConfigured,
    InvalidHeader,
    DuplicateHeader,
    TooManyHeaders,
    InvalidTimeout,
    InvalidRetryCount,
    DefaultProviderMustBeEnabled,
    NotFound,
    ConfigurationChanged,
    StorageUnavailable,
    StorageCorrupted
}

public sealed record ProviderError(
    ProviderErrorCode Code,
    string? FieldName,
    string Message);

public sealed record ProviderResult<T>(
    bool IsSuccess,
    T? Value,
    ProviderError? Error)
    where T : class;

public interface IProviderSettingsService
{
    IReadOnlyList<ProviderPresetDto> GetPresets();

    Task<ProviderResult<ProviderSettingsSnapshotDto>> GetSnapshotAsync(
        CancellationToken cancellationToken = default);

    Task<ProviderResult<ProviderProfileDto>> SaveProfileAsync(
        SaveProviderProfileCommand command,
        CancellationToken cancellationToken = default);

    Task<ProviderResult<ProviderProfileDto>> DeleteProfileAsync(
        Guid providerId,
        CancellationToken cancellationToken = default);

    Task<ProviderResult<ProviderProfileDto>> VerifyConnectionAsync(
        Guid providerId,
        IProgress<ProviderVerificationProgressDto>? progress = null,
        CancellationToken cancellationToken = default);
}
