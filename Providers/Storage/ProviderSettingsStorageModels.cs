using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Providers.Storage;

internal sealed class ProviderSettingsDocument
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<StoredProviderProfile> Profiles { get; set; } = [];

    public Guid? DefaultProviderId { get; set; }

    public DateTimeOffset? UpdatedAtUtc { get; set; }

    public static ProviderSettingsDocument CreateEmpty()
    {
        return new ProviderSettingsDocument();
    }
}

internal sealed class StoredProviderProfile
{
    public Guid Id { get; set; }

    public string PresetId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public ProviderProtocol Protocol { get; set; }

    public string BaseUrl { get; set; } = string.Empty;

    public ProviderAuthScheme AuthScheme { get; set; }

    public string ApiKeyHeaderName { get; set; } = string.Empty;

    public string? ApiKey { get; set; }

    public List<StoredProviderModel> Models { get; set; } = [];

    public string DefaultModelId { get; set; } = string.Empty;

    public Dictionary<string, string> CustomHeaders { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public int TimeoutSeconds { get; set; }

    public int RetryCount { get; set; }

    public bool IsEnabled { get; set; }

    public StoredProviderVerificationSet? Verification { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class StoredProviderVerificationSet
{
    public string ConfigurationFingerprint { get; set; } = string.Empty;

    public List<StoredProviderModelVerification> Models { get; set; } = [];
}

internal sealed class StoredProviderModelVerification
{
    public string ModelId { get; set; } = string.Empty;

    public ProviderVerificationOutcome Outcome { get; set; }

    public DateTimeOffset CheckedAtUtc { get; set; }

    public int? LatencyMilliseconds { get; set; }
}

internal sealed class StoredProviderModel
{
    public string ModelId { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public int? ContextWindowTokens { get; set; }

    public int? MaxOutputTokens { get; set; }

    public ModelReasoningCapability ReasoningCapability { get; set; }

    public bool DefaultThinkingEnabled { get; set; }

    public ReasoningEffort DefaultReasoningEffort { get; set; }
}

internal sealed class LegacyProviderSettingsDocumentV2
{
    public int SchemaVersion { get; set; } = 2;

    public List<LegacyStoredProviderProfileV2?>? Profiles { get; set; } = [];

    public Guid? DefaultProviderId { get; set; }

    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

internal sealed class LegacyStoredProviderProfileV2
{
    public Guid Id { get; set; }

    public string PresetId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public ProviderProtocol Protocol { get; set; }

    public string BaseUrl { get; set; } = string.Empty;

    public ProviderAuthScheme AuthScheme { get; set; }

    public string ApiKeyHeaderName { get; set; } = string.Empty;

    public string? ApiKey { get; set; }

    public List<LegacyStoredProviderModelV2?>? Models { get; set; } = [];

    public string DefaultModelId { get; set; } = string.Empty;

    public Dictionary<string, string>? CustomHeaders { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public int TimeoutSeconds { get; set; }

    public int RetryCount { get; set; }

    public bool IsEnabled { get; set; }

    public LegacyStoredProviderVerificationV2? Verification { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class LegacyStoredProviderVerificationV2
{
    public ProviderVerificationOutcome Outcome { get; set; }

    public DateTimeOffset CheckedAtUtc { get; set; }

    public int? LatencyMilliseconds { get; set; }

    public string ConfigurationFingerprint { get; set; } = string.Empty;
}

internal sealed class LegacyStoredProviderModelV2
{
    public string ModelId { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public int? ContextWindowTokens { get; set; }

    public int? MaxOutputTokens { get; set; }

    public ModelReasoningCapability ReasoningCapability { get; set; }

    public bool DefaultThinkingEnabled { get; set; }

    public ReasoningEffort DefaultReasoningEffort { get; set; }
}

internal sealed class LegacyProviderSettingsDocumentV1
{
    public int SchemaVersion { get; set; } = 1;

    public List<LegacyStoredProviderProfileV1?>? Profiles { get; set; } = [];

    public Guid? DefaultProviderId { get; set; }

    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

internal sealed class LegacyStoredProviderProfileV1
{
    public Guid Id { get; set; }

    public string PresetId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public ProviderProtocol Protocol { get; set; }

    public string BaseUrl { get; set; } = string.Empty;

    public ProviderAuthScheme AuthScheme { get; set; }

    public string ApiKeyHeaderName { get; set; } = string.Empty;

    public string? ApiKey { get; set; }

    public List<string?>? ModelIds { get; set; } = [];

    public string DefaultModelId { get; set; } = string.Empty;

    public Dictionary<string, string>? CustomHeaders { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public int TimeoutSeconds { get; set; }

    public int RetryCount { get; set; }

    public bool IsEnabled { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal enum ProviderStorageFailureKind
{
    Unavailable,
    Corrupted
}

internal sealed record ProviderStorageError(
    ProviderStorageFailureKind Kind,
    string Message);

internal sealed record ProviderStorageLoadResult(
    bool IsSuccess,
    ProviderSettingsDocument? Document,
    bool RequiresMigrationSave,
    ProviderStorageError? Error)
{
    public static ProviderStorageLoadResult Success(
        ProviderSettingsDocument document,
        bool requiresMigrationSave = false)
    {
        return new ProviderStorageLoadResult(
            true,
            document,
            requiresMigrationSave,
            null);
    }

    public static ProviderStorageLoadResult Failure(
        ProviderStorageFailureKind kind,
        string message)
    {
        return new ProviderStorageLoadResult(
            false,
            null,
            false,
            new ProviderStorageError(kind, message));
    }
}

internal sealed record ProviderStorageSaveResult(
    bool IsSuccess,
    ProviderStorageError? Error)
{
    public static ProviderStorageSaveResult Success()
    {
        return new ProviderStorageSaveResult(true, null);
    }

    public static ProviderStorageSaveResult Failure(
        ProviderStorageFailureKind kind,
        string message)
    {
        return new ProviderStorageSaveResult(
            false,
            new ProviderStorageError(kind, message));
    }
}

internal interface IProviderSettingsStore
{
    Task<ProviderStorageLoadResult> LoadAsync(
        CancellationToken cancellationToken = default);

    Task<ProviderStorageSaveResult> SaveAsync(
        ProviderSettingsDocument document,
        CancellationToken cancellationToken = default);
}
