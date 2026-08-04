using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Providers.Runtime;
using AIPromptManager.Providers.Storage;

namespace AIPromptManager.Providers;

public sealed class ProviderSettingsService : IProviderSettingsService
{
    private static readonly StringComparer DisplayNameComparer =
        StringComparer.OrdinalIgnoreCase;

    private static readonly StringComparer ModelIdComparer =
        StringComparer.Ordinal;

    private static readonly StringComparer HeaderNameComparer =
        StringComparer.OrdinalIgnoreCase;

    private static readonly HashSet<string> RuntimeManagedHeaderNames =
        new(HeaderNameComparer)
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

    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _verificationGate = new(1, 1);
    private readonly IProviderSettingsStore _store;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ProviderConnectionProbe _connectionProbe;
    private readonly Dictionary<Guid, long> _configurationVersions = [];

    private ProviderSettingsDocument? _document;

    public ProviderSettingsService()
        : this(
            DpapiProviderSettingsStore.CreateDefault(),
            static () => DateTimeOffset.UtcNow,
            new ProviderConnectionProbe())
    {
    }

    internal ProviderSettingsService(
        IProviderSettingsStore store,
        Func<DateTimeOffset> utcNow)
        : this(store, utcNow, new ProviderConnectionProbe())
    {
    }

    internal ProviderSettingsService(
        IProviderSettingsStore store,
        Func<DateTimeOffset> utcNow,
        ProviderConnectionProbe connectionProbe)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        _connectionProbe = connectionProbe ??
            throw new ArgumentNullException(nameof(connectionProbe));
    }

    public IReadOnlyList<ProviderPresetDto> GetPresets()
    {
        return BuiltInProviderCatalog.GetPresets();
    }

    public async Task<ProviderResult<ProviderSettingsSnapshotDto>> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? loadError = await EnsureLoadedAsync(
                cancellationToken).ConfigureAwait(false);

            if (loadError is not null)
            {
                return Failure<ProviderSettingsSnapshotDto>(loadError);
            }

            return Success(CreateSnapshot(_document!));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ProviderResult<ProviderProfileDto>> SaveProfileAsync(
        SaveProviderProfileCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? loadError = await EnsureLoadedAsync(
                cancellationToken).ConfigureAwait(false);

            if (loadError is not null)
            {
                return Failure<ProviderProfileDto>(loadError);
            }

            ProviderSettingsDocument current = _document!;
            int existingIndex = FindProfileIndex(current, command.Id);

            if (command.Id is not null && existingIndex < 0)
            {
                return Failure<ProviderProfileDto>(Error(
                    ProviderErrorCode.NotFound,
                    nameof(command.Id),
                    "未找到要更新的供应商配置。"));
            }

            StoredProviderProfile? existing =
                existingIndex >= 0 ? current.Profiles[existingIndex] : null;

            ProviderError? validationError = NormalizeAndValidate(
                command,
                current,
                existing,
                out NormalizedProviderInput? normalized);

            if (validationError is not null)
            {
                return Failure<ProviderProfileDto>(validationError);
            }

            ProviderSettingsDocument candidate = CloneDocument(current);
            bool hadEnabledProfileBeforeSave = HasEnabledProfile(candidate);
            DateTimeOffset now = _utcNow().ToUniversalTime();
            Guid profileId = existing?.Id ?? Guid.NewGuid();

            StoredProviderProfile saved = new()
            {
                Id = profileId,
                PresetId = normalized!.PresetId,
                DisplayName = normalized.DisplayName,
                Protocol = normalized.Protocol,
                BaseUrl = normalized.BaseUrl,
                AuthScheme = normalized.AuthScheme,
                ApiKeyHeaderName = normalized.ApiKeyHeaderName,
                ApiKey = normalized.ApiKey,
                Models = CreateStoredModels(normalized.Models),
                DefaultModelId = normalized.DefaultModelId,
                CustomHeaders = new Dictionary<string, string>(
                    normalized.CustomHeaders,
                    HeaderNameComparer),
                TimeoutSeconds = normalized.TimeoutSeconds,
                RetryCount = normalized.RetryCount,
                IsEnabled = normalized.IsEnabled,
                CreatedAtUtc = existing?.CreatedAtUtc ?? now,
                UpdatedAtUtc = now
            };

            ProviderPresetDto savedPreset = FindPreset(saved.PresetId)!;
            saved.Verification = PreserveMatchingVerification(
                existing?.Verification,
                saved,
                savedPreset);

            if (existingIndex >= 0)
            {
                candidate.Profiles[existingIndex] = saved;
            }
            else
            {
                candidate.Profiles.Add(saved);
            }

            if (normalized.MakeDefault)
            {
                candidate.DefaultProviderId = profileId;
            }
            else if (candidate.DefaultProviderId == profileId && !saved.IsEnabled)
            {
                candidate.DefaultProviderId = null;
            }
            else if (candidate.DefaultProviderId is null &&
                     !hadEnabledProfileBeforeSave &&
                     saved.IsEnabled)
            {
                candidate.DefaultProviderId = profileId;
            }

            candidate.UpdatedAtUtc = now;

            ProviderStorageSaveResult storageResult = await _store.SaveAsync(
                candidate,
                cancellationToken).ConfigureAwait(false);

            if (!storageResult.IsSuccess)
            {
                return Failure<ProviderProfileDto>(
                    CreateStorageError(storageResult.Error));
            }

            _document = candidate;
            AdvanceConfigurationVersion(profileId);

            return Success(ToDto(saved, candidate.DefaultProviderId));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ProviderResult<ProviderProfileDto>> DeleteProfileAsync(
        Guid providerId,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? loadError = await EnsureLoadedAsync(
                cancellationToken).ConfigureAwait(false);

            if (loadError is not null)
            {
                return Failure<ProviderProfileDto>(loadError);
            }

            ProviderSettingsDocument current = _document!;
            int profileIndex = FindProfileIndex(current, providerId);

            if (profileIndex < 0)
            {
                return Failure<ProviderProfileDto>(Error(
                    ProviderErrorCode.NotFound,
                    nameof(providerId),
                    "未找到要删除的供应商配置。"));
            }

            StoredProviderProfile deleted = current.Profiles[profileIndex];
            ProviderProfileDto deletedDto = ToDto(
                deleted,
                current.DefaultProviderId);

            ProviderSettingsDocument candidate = CloneDocument(current);
            candidate.Profiles.RemoveAt(profileIndex);

            if (candidate.DefaultProviderId == providerId)
            {
                candidate.DefaultProviderId = null;
            }

            candidate.UpdatedAtUtc = _utcNow().ToUniversalTime();

            ProviderStorageSaveResult storageResult = await _store.SaveAsync(
                candidate,
                cancellationToken).ConfigureAwait(false);

            if (!storageResult.IsSuccess)
            {
                return Failure<ProviderProfileDto>(
                    CreateStorageError(storageResult.Error));
            }

            _document = candidate;
            AdvanceConfigurationVersion(providerId);
            return Success(deletedDto);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ProviderResult<ProviderProfileDto>> VerifyConnectionAsync(
        Guid providerId,
        IProgress<ProviderVerificationProgressDto>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _verificationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderResult<ProviderVerificationPlan> planResult =
                await CaptureVerificationPlanAsync(
                    providerId,
                    cancellationToken).ConfigureAwait(false);

            if (!planResult.IsSuccess ||
                planResult.Value is not ProviderVerificationPlan plan)
            {
                return Failure<ProviderProfileDto>(planResult.Error!);
            }

            int totalModelCount = plan.Models.Count;
            progress?.Report(new ProviderVerificationProgressDto(
                ProviderId: providerId,
                Stage: ProviderVerificationProgressStage.Starting,
                CompletedModelCount: 0,
                TotalModelCount: totalModelCount,
                ModelId: null,
                ModelResult: null));

            List<StoredProviderModelVerification> modelResults =
                new(totalModelCount);

            for (int index = 0; index < totalModelCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                ProviderError? planError =
                    await GetVerificationPlanErrorAsync(
                        plan,
                        cancellationToken).ConfigureAwait(false);

                if (planError is not null)
                {
                    return Failure<ProviderProfileDto>(planError);
                }

                ProviderVerificationModelPlan modelPlan = plan.Models[index];
                progress?.Report(new ProviderVerificationProgressDto(
                    ProviderId: providerId,
                    Stage: ProviderVerificationProgressStage.ModelStarted,
                    CompletedModelCount: index,
                    TotalModelCount: totalModelCount,
                    ModelId: modelPlan.ModelId,
                    ModelResult: null));

                ProviderConnectionProbeResult probeResult =
                    await _connectionProbe.ProbeAsync(
                        modelPlan.Settings,
                        cancellationToken).ConfigureAwait(false);
                DateTimeOffset checkedAtUtc =
                    _utcNow().ToUniversalTime();
                ProviderModelVerificationDto modelResult = new(
                    probeResult.Outcome,
                    checkedAtUtc,
                    probeResult.LatencyMilliseconds);

                modelResults.Add(new StoredProviderModelVerification
                {
                    ModelId = modelPlan.ModelId,
                    Outcome = probeResult.Outcome,
                    CheckedAtUtc = checkedAtUtc,
                    LatencyMilliseconds =
                        probeResult.LatencyMilliseconds
                });

                progress?.Report(new ProviderVerificationProgressDto(
                    ProviderId: providerId,
                    Stage: ProviderVerificationProgressStage.ModelCompleted,
                    CompletedModelCount: index + 1,
                    TotalModelCount: totalModelCount,
                    ModelId: modelPlan.ModelId,
                    ModelResult: modelResult));
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ProviderVerificationProgressDto(
                ProviderId: providerId,
                Stage: ProviderVerificationProgressStage.Persisting,
                CompletedModelCount: totalModelCount,
                TotalModelCount: totalModelCount,
                ModelId: null,
                ModelResult: null));

            return await PersistVerificationResultsAsync(
                plan,
                modelResults,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _verificationGate.Release();
        }
    }

    private async Task<ProviderResult<ProviderVerificationPlan>>
        CaptureVerificationPlanAsync(
            Guid providerId,
            CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? loadError = await EnsureLoadedAsync(
                cancellationToken).ConfigureAwait(false);

            if (loadError is not null)
            {
                return Failure<ProviderVerificationPlan>(loadError);
            }

            ProviderSettingsDocument document = _document!;
            int profileIndex = FindProfileIndex(document, providerId);

            if (profileIndex < 0)
            {
                return Failure<ProviderVerificationPlan>(Error(
                    ProviderErrorCode.NotFound,
                    nameof(providerId),
                    "未找到要验证的供应商配置。"));
            }

            StoredProviderProfile profile = document.Profiles[profileIndex];

            if (profile.Models.Count == 0)
            {
                return Failure<ProviderVerificationPlan>(Error(
                    ProviderErrorCode.NoModelsConfigured,
                    nameof(SaveProviderProfileCommand.Models),
                    "当前供应商尚未配置模型。"));
            }

            ProviderPresetDto preset = FindPreset(profile.PresetId)!;
            string fingerprint = CreateConfigurationFingerprint(
                profile,
                preset);
            ProviderVerificationModelPlan[] models =
                new ProviderVerificationModelPlan[profile.Models.Count];

            for (int index = 0; index < profile.Models.Count; index++)
            {
                string modelId = profile.Models[index].ModelId;
                models[index] = new ProviderVerificationModelPlan(
                    ModelId: modelId,
                    Settings: CreateProbeSettings(
                        profile,
                        preset,
                        modelId));
            }

            return Success(new ProviderVerificationPlan(
                ProviderId: providerId,
                ConfigurationVersion:
                    GetConfigurationVersion(providerId),
                ConfigurationFingerprint: fingerprint,
                SavedProfile: CloneProfile(profile),
                Models: Array.AsReadOnly(models)));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<ProviderError?> GetVerificationPlanErrorAsync(
        ProviderVerificationPlan plan,
        CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return GetVerificationPlanError(plan);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private ProviderError? GetVerificationPlanError(
        ProviderVerificationPlan plan)
    {
        ProviderSettingsDocument current = _document!;
        int profileIndex = FindProfileIndex(current, plan.ProviderId);

        if (profileIndex < 0)
        {
            return Error(
                ProviderErrorCode.NotFound,
                nameof(plan.ProviderId),
                "验证期间供应商配置已被删除。");
        }

        StoredProviderProfile currentProfile =
            current.Profiles[profileIndex];
        ProviderPresetDto? preset = FindPreset(currentProfile.PresetId);

        if (preset is null ||
            GetConfigurationVersion(plan.ProviderId) !=
                plan.ConfigurationVersion ||
            !FingerprintEquals(
                plan.ConfigurationFingerprint,
                CreateConfigurationFingerprint(currentProfile, preset)) ||
            !SavedProfileConfigurationEquals(
                plan.SavedProfile,
                currentProfile))
        {
            return Error(
                ProviderErrorCode.ConfigurationChanged,
                fieldName: null,
                "验证期间供应商配置已发生变化。");
        }

        return null;
    }

    private async Task<ProviderResult<ProviderProfileDto>>
        PersistVerificationResultsAsync(
            ProviderVerificationPlan plan,
            IReadOnlyList<StoredProviderModelVerification> modelResults,
            CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? planError = GetVerificationPlanError(plan);

            if (planError is not null)
            {
                return Failure<ProviderProfileDto>(planError);
            }

            cancellationToken.ThrowIfCancellationRequested();

            ProviderSettingsDocument current = _document!;
            int profileIndex = FindProfileIndex(
                current,
                plan.ProviderId);
            ProviderSettingsDocument candidate = CloneDocument(current);
            StoredProviderProfile candidateProfile =
                candidate.Profiles[profileIndex];
            candidateProfile.Verification = new StoredProviderVerificationSet
            {
                ConfigurationFingerprint =
                    plan.ConfigurationFingerprint,
                Models = CloneModelVerifications(modelResults)
            };
            candidate.UpdatedAtUtc = _utcNow().ToUniversalTime();

            ProviderStorageSaveResult storageResult = await _store.SaveAsync(
                candidate,
                cancellationToken).ConfigureAwait(false);

            if (!storageResult.IsSuccess)
            {
                return Failure<ProviderProfileDto>(
                    CreateStorageError(storageResult.Error));
            }

            _document = candidate;
            return Success(ToDto(
                candidateProfile,
                candidate.DefaultProviderId));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal Task<ProviderRuntimeSettingsResult>
        GetDefaultRuntimeSettingsAsync(
            CancellationToken cancellationToken = default)
    {
        return GetRuntimeSettingsAsync(null, cancellationToken);
    }

    internal async Task<ProviderRuntimeSettingsResult>
        GetRuntimeSettingsAsync(
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProviderError? loadError = await EnsureLoadedAsync(
                cancellationToken).ConfigureAwait(false);

            if (loadError is not null)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    ProviderRuntimeSettingsFailure.SettingsUnavailable);
            }

            ProviderSettingsDocument document = _document!;
            Guid providerId;

            if (modelRequest is null)
            {
                if (document.DefaultProviderId is not Guid defaultProviderId)
                {
                    return ProviderRuntimeSettingsResult.Failed(
                        ProviderRuntimeSettingsFailure.NoDefaultProvider);
                }

                providerId = defaultProviderId;
            }
            else
            {
                providerId = modelRequest.ProviderId;
            }

            int profileIndex = FindProfileIndex(document, providerId);

            if (profileIndex < 0)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    modelRequest is null
                        ? ProviderRuntimeSettingsFailure.NoDefaultProvider
                        : ProviderRuntimeSettingsFailure
                            .SelectedProviderUnavailable);
            }

            StoredProviderProfile profile = document.Profiles[profileIndex];

            if (!profile.IsEnabled)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    modelRequest is null
                        ? ProviderRuntimeSettingsFailure
                            .DefaultProviderDisabled
                        : ProviderRuntimeSettingsFailure
                            .SelectedProviderDisabled);
            }

            ProviderPresetDto? preset = FindPreset(profile.PresetId);

            if (preset is null)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    ProviderRuntimeSettingsFailure.SettingsUnavailable);
            }

            string? requestedModelId = modelRequest is null
                ? profile.DefaultModelId
                : modelRequest.ModelId;
            StoredProviderModel? requestedModel = null;

            foreach (StoredProviderModel model in profile.Models)
            {
                if (ModelIdComparer.Equals(
                        model.ModelId,
                        requestedModelId))
                {
                    requestedModel = model;
                    break;
                }
            }

            if (requestedModel is null)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    modelRequest is null
                        ? ProviderRuntimeSettingsFailure
                            .DefaultModelUnavailable
                        : ProviderRuntimeSettingsFailure
                            .SelectedModelUnavailable);
            }

            bool thinkingEnabled = requestedModel.DefaultThinkingEnabled;
            ReasoningEffort reasoningEffort =
                requestedModel.DefaultReasoningEffort;

            if (modelRequest is not null)
            {
                switch (modelRequest.ReasoningMode)
                {
                    case WorkbenchReasoningMode.Default:
                        break;

                    case WorkbenchReasoningMode.Low:
                    case WorkbenchReasoningMode.Medium:
                    case WorkbenchReasoningMode.High:
                    case WorkbenchReasoningMode.XHigh:
                        if (requestedModel.ReasoningCapability !=
                            ModelReasoningCapability.Effort)
                        {
                            return ProviderRuntimeSettingsResult.Failed(
                                ProviderRuntimeSettingsFailure
                                    .ReasoningOverrideUnsupported);
                        }

                        thinkingEnabled = true;
                        reasoningEffort = modelRequest.ReasoningMode switch
                        {
                            WorkbenchReasoningMode.Low =>
                                ReasoningEffort.Low,
                            WorkbenchReasoningMode.Medium =>
                                ReasoningEffort.Medium,
                            WorkbenchReasoningMode.High =>
                                ReasoningEffort.High,
                            WorkbenchReasoningMode.XHigh =>
                                ReasoningEffort.XHigh,
                            _ => throw new InvalidOperationException()
                        };
                        break;

                    default:
                        return ProviderRuntimeSettingsResult.Failed(
                            ProviderRuntimeSettingsFailure
                                .ReasoningOverrideUnsupported);
                }
            }

            if (NormalizeAuthHeaderName(
                    profile.AuthScheme,
                    profile.ApiKeyHeaderName,
                    out string runtimeApiKeyHeaderName) is not null ||
                NormalizeHeaders(
                    profile.CustomHeaders,
                    profile.AuthScheme,
                    runtimeApiKeyHeaderName,
                    out _) is not null)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    ProviderRuntimeSettingsFailure.SettingsUnavailable);
            }

            if (preset.RequiresApiKey &&
                profile.AuthScheme == ProviderAuthScheme.None)
            {
                return ProviderRuntimeSettingsResult.Failed(
                    ProviderRuntimeSettingsFailure.SettingsUnavailable);
            }

            bool requiresApiKey = preset.RequiresApiKey ||
                profile.AuthScheme != ProviderAuthScheme.None;

            if (requiresApiKey && string.IsNullOrWhiteSpace(profile.ApiKey))
            {
                return ProviderRuntimeSettingsResult.Failed(
                    ProviderRuntimeSettingsFailure.ApiKeyUnavailable);
            }

            return ProviderRuntimeSettingsResult.Success(
                new ProviderRuntimeSettings(
                    Protocol: profile.Protocol,
                    BaseUrl: profile.BaseUrl,
                    AuthScheme: profile.AuthScheme,
                    ApiKeyHeaderName: profile.ApiKeyHeaderName,
                    ApiKey: profile.ApiKey,
                    ModelId: requestedModel.ModelId,
                    MaxOutputTokens: requestedModel.MaxOutputTokens,
                    ReasoningCapability:
                        requestedModel.ReasoningCapability,
                    DefaultThinkingEnabled: thinkingEnabled,
                    DefaultReasoningEffort: reasoningEffort,
                    DefaultHeaders:
                        new ReadOnlyDictionary<string, string>(
                            new Dictionary<string, string>(
                                preset.DefaultHeaders,
                                HeaderNameComparer)),
                    CustomHeaders:
                        new ReadOnlyDictionary<string, string>(
                            new Dictionary<string, string>(
                                profile.CustomHeaders,
                                HeaderNameComparer)),
                    TimeoutSeconds: profile.TimeoutSeconds,
                    RetryCount: profile.RetryCount,
                    RequiresApiKey: requiresApiKey));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<ProviderError?> EnsureLoadedAsync(
        CancellationToken cancellationToken)
    {
        if (_document is not null)
        {
            return null;
        }

        ProviderStorageLoadResult storageResult = await _store.LoadAsync(
            cancellationToken).ConfigureAwait(false);

        if (!storageResult.IsSuccess || storageResult.Document is null)
        {
            return CreateStorageError(storageResult.Error);
        }

        ProviderSettingsDocument loadedDocument = storageResult.Document;

        if (!IsPersistedDocumentValid(loadedDocument))
        {
            return Error(
                ProviderErrorCode.StorageCorrupted,
                fieldName: null,
                "保存的供应商设置未通过完整性校验。");
        }

        if (storageResult.RequiresMigrationSave)
        {
            ProviderStorageSaveResult migrationSaveResult =
                await _store.SaveAsync(
                    loadedDocument,
                    cancellationToken).ConfigureAwait(false);

            if (!migrationSaveResult.IsSuccess)
            {
                return CreateStorageError(migrationSaveResult.Error);
            }
        }

        _document = loadedDocument;
        return null;
    }

    private static ProviderError? NormalizeAndValidate(
        SaveProviderProfileCommand command,
        ProviderSettingsDocument document,
        StoredProviderProfile? existing,
        out NormalizedProviderInput? normalized)
    {
        normalized = null;

        string presetId = command.PresetId?.Trim() ?? string.Empty;
        ProviderPresetDto? preset = FindPreset(presetId);

        if (preset is null ||
            !Enum.IsDefined(command.Protocol) ||
            command.Protocol != preset.Protocol)
        {
            return Error(
                ProviderErrorCode.InvalidPreset,
                nameof(command.PresetId),
                "供应商预设或协议无效。");
        }

        ProviderError? displayNameError = NormalizeDisplayName(
            command.DisplayName,
            out string displayName);

        if (displayNameError is not null)
        {
            return displayNameError;
        }

        foreach (StoredProviderProfile profile in document.Profiles)
        {
            if (existing is not null && profile.Id == existing.Id)
            {
                continue;
            }

            if (DisplayNameComparer.Equals(profile.DisplayName, displayName))
            {
                return Error(
                    ProviderErrorCode.DuplicateDisplayName,
                    nameof(command.DisplayName),
                    "供应商配置名称已存在。");
            }
        }

        ProviderError? baseUrlError = NormalizeBaseUrl(
            command.BaseUrl,
            out string baseUrl);

        if (baseUrlError is not null)
        {
            return baseUrlError;
        }

        if (!Enum.IsDefined(command.AuthScheme))
        {
            return Error(
                ProviderErrorCode.InvalidAuthScheme,
                nameof(command.AuthScheme),
                "鉴权方式无效。");
        }

        if (preset.RequiresApiKey &&
            command.AuthScheme == ProviderAuthScheme.None)
        {
            return Error(
                ProviderErrorCode.InvalidAuthScheme,
                nameof(command.AuthScheme),
                "此供应商预设需要选择一种 API 密钥认证方式。");
        }

        ProviderError? authHeaderError = NormalizeAuthHeaderName(
            command.AuthScheme,
            command.ApiKeyHeaderName,
            out string apiKeyHeaderName);

        if (authHeaderError is not null)
        {
            return authHeaderError;
        }

        ProviderError? modelError = NormalizeModels(
            command.Models,
            command.DefaultModelId,
            out List<NormalizedProviderModel> models,
            out string defaultModelId);

        if (modelError is not null)
        {
            return modelError;
        }

        ProviderError? headerError = NormalizeHeaders(
            command.CustomHeaders,
            command.AuthScheme,
            apiKeyHeaderName,
            out Dictionary<string, string> customHeaders);

        if (headerError is not null)
        {
            return headerError;
        }

        if (command.TimeoutSeconds < ProviderRules.MinTimeoutSeconds ||
            command.TimeoutSeconds > ProviderRules.MaxTimeoutSeconds)
        {
            return Error(
                ProviderErrorCode.InvalidTimeout,
                nameof(command.TimeoutSeconds),
                $"超时秒数必须在 {ProviderRules.MinTimeoutSeconds}–{ProviderRules.MaxTimeoutSeconds} 之间。");
        }

        if (command.RetryCount < ProviderRules.MinRetryCount ||
            command.RetryCount > ProviderRules.MaxRetryCount)
        {
            return Error(
                ProviderErrorCode.InvalidRetryCount,
                nameof(command.RetryCount),
                $"重试次数必须在 {ProviderRules.MinRetryCount}–{ProviderRules.MaxRetryCount} 之间。");
        }

        if (command.MakeDefault && !command.IsEnabled)
        {
            return Error(
                ProviderErrorCode.DefaultProviderMustBeEnabled,
                nameof(command.MakeDefault),
                "只有启用的供应商配置才能设为默认。");
        }

        ProviderError? secretError = ResolveSecret(
            command,
            existing,
            preset,
            out string? apiKey);

        if (secretError is not null)

        {
            return secretError;
        }

        normalized = new NormalizedProviderInput(
            PresetId: presetId,
            DisplayName: displayName,
            Protocol: command.Protocol,
            BaseUrl: baseUrl,
            AuthScheme: command.AuthScheme,
            ApiKeyHeaderName: apiKeyHeaderName,
            ApiKey: apiKey,
            Models: models,
            DefaultModelId: defaultModelId,
            CustomHeaders: customHeaders,
            TimeoutSeconds: command.TimeoutSeconds,
            RetryCount: command.RetryCount,
            IsEnabled: command.IsEnabled,
            MakeDefault: command.MakeDefault);

        return null;
    }

    private static ProviderError? ResolveSecret(
        SaveProviderProfileCommand command,
        StoredProviderProfile? existing,
        ProviderPresetDto preset,
        out string? apiKey)
    {
        apiKey = null;

        if (!Enum.IsDefined(command.SecretChange))
        {
            return Error(
                ProviderErrorCode.ApiKeyRequired,
                nameof(command.SecretChange),
                "密钥变更方式无效。");
        }

        switch (command.SecretChange)
        {
            case SecretChangeMode.Keep:
                apiKey = existing?.ApiKey;
                break;

            case SecretChangeMode.Replace:
                if (string.IsNullOrWhiteSpace(command.ApiKey) ||
                    command.ApiKey.Contains('\r') ||
                    command.ApiKey.Contains('\n'))
                {
                    return Error(
                        ProviderErrorCode.ApiKeyRequired,
                        nameof(command.ApiKey),
                        "替换密钥时必须提供非空且不含换行符的 API 密钥。");
                }

                if (command.ApiKey.Length > ProviderRules.MaxApiKeyLength)
                {
                    return Error(
                        ProviderErrorCode.ApiKeyTooLong,
                        nameof(command.ApiKey),
                        $"API 密钥长度不能超过 {ProviderRules.MaxApiKeyLength} 个字符。");
                }

                apiKey = command.ApiKey;
                break;

            case SecretChangeMode.Remove:
                apiKey = null;
                break;
        }

        bool keyRequired = command.IsEnabled &&
            (preset.RequiresApiKey || command.AuthScheme != ProviderAuthScheme.None);

        if (keyRequired && string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = null;
            return Error(
                ProviderErrorCode.ApiKeyRequired,
                nameof(command.ApiKey),
                "启用此供应商配置前必须提供 API 密钥。");
        }

        return null;
    }

    private static ProviderError? NormalizeDisplayName(
        string? value,
        out string normalized)
    {
        normalized = value?.Trim() ?? string.Empty;

        if (normalized.Length == 0 ||
            normalized.Contains('\r') ||
            normalized.Contains('\n'))
        {
            return Error(
                ProviderErrorCode.InvalidDisplayName,
                nameof(SaveProviderProfileCommand.DisplayName),
                "供应商配置名称不能为空或包含换行符。");
        }

        if (normalized.Length > ProviderRules.MaxDisplayNameLength)
        {
            return Error(
                ProviderErrorCode.DisplayNameTooLong,
                nameof(SaveProviderProfileCommand.DisplayName),
                $"供应商配置名称不能超过 {ProviderRules.MaxDisplayNameLength} 个字符。");
        }

        return null;
    }

    private static ProviderError? NormalizeBaseUrl(
        string? value,
        out string normalized)
    {
        normalized = value?.Trim() ?? string.Empty;

        bool valid = normalized.Length > 0 &&
            normalized.Length <= ProviderRules.MaxBaseUrlLength &&
            !normalized.Contains('\r') &&
            !normalized.Contains('\n') &&
            Uri.TryCreate(normalized, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(uri.Host) &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Fragment);

        if (!valid)
        {
            return Error(
                ProviderErrorCode.InvalidBaseUrl,
                nameof(SaveProviderProfileCommand.BaseUrl),
                "服务地址必须是有效的绝对 HTTP 或 HTTPS URL。");
        }

        return null;
    }

    private static ProviderError? NormalizeAuthHeaderName(
        ProviderAuthScheme authScheme,
        string? value,
        out string normalized,
        bool allowRuntimeManagedHeaders = false)
    {
        normalized = authScheme == ProviderAuthScheme.ApiKeyHeader
            ? value ?? string.Empty
            : string.Empty;

        if (authScheme == ProviderAuthScheme.ApiKeyHeader &&
            (!IsValidHeaderName(normalized) ||
             (!allowRuntimeManagedHeaders &&
              RuntimeManagedHeaderNames.Contains(normalized))))
        {
            return Error(
                ProviderErrorCode.InvalidAuthHeaderName,
                nameof(SaveProviderProfileCommand.ApiKeyHeaderName),
                "API 密钥请求头名称无效或由 HTTP 运行时管理。");
        }

        return null;
    }

    private static ProviderError? NormalizeModels(
        IReadOnlyList<SaveProviderModelCommand>? values,
        string? defaultValue,
        out List<NormalizedProviderModel> normalizedValues,
        out string normalizedDefault)
    {
        normalizedValues = [];
        normalizedDefault = defaultValue?.Trim() ?? string.Empty;

        if (values is null || values.Count == 0)
        {
            return Error(
                ProviderErrorCode.InvalidModelId,
                nameof(SaveProviderProfileCommand.Models),
                "至少需要配置一个模型。");
        }

        if (values.Count > ProviderRules.MaxModelCount)
        {
            return Error(
                ProviderErrorCode.TooManyModels,
                nameof(SaveProviderProfileCommand.Models),
                $"模型数量不能超过 {ProviderRules.MaxModelCount} 个。");
        }

        HashSet<string> seen = new(ModelIdComparer);

        for (int index = 0; index < values.Count; index++)
        {
            SaveProviderModelCommand? value = values[index];
            string modelId = value?.ModelId?.Trim() ?? string.Empty;
            string modelIdField = GetModelFieldName(
                index,
                nameof(SaveProviderModelCommand.ModelId));

            if (modelId.Length == 0 ||
                modelId.Length > ProviderRules.MaxModelIdLength ||
                modelId.Contains('\r') ||
                modelId.Contains('\n'))
            {
                return Error(
                    ProviderErrorCode.InvalidModelId,
                    modelIdField,
                    $"模型标识不能为空、包含换行符或超过 {ProviderRules.MaxModelIdLength} 个字符。");
            }

            if (!seen.Add(modelId))
            {
                return Error(
                    ProviderErrorCode.DuplicateModelId,
                    modelIdField,
                    "模型列表不能包含重复标识。");
            }

            string? displayName = value!.DisplayName?.Trim();

            if (string.IsNullOrEmpty(displayName))
            {
                displayName = null;
            }
            else if (displayName.Length > ProviderRules.MaxModelDisplayNameLength ||
                     displayName.Contains('\r') ||
                     displayName.Contains('\n'))
            {
                return Error(
                    ProviderErrorCode.InvalidModelDisplayName,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.DisplayName)),
                    $"模型显示名称不能包含换行符或超过 {ProviderRules.MaxModelDisplayNameLength} 个字符。");
            }

            if (value.ContextWindowTokens is int contextWindowTokens &&
                contextWindowTokens <= 0)
            {
                return Error(
                    ProviderErrorCode.InvalidContextWindowTokens,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.ContextWindowTokens)),
                    "上下文窗口必须是大于 0 的 token 数，留空表示未知。");
            }

            if (value.MaxOutputTokens is int maxOutputTokens &&
                maxOutputTokens <= 0)
            {
                return Error(
                    ProviderErrorCode.InvalidMaxOutputTokens,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.MaxOutputTokens)),
                    "最大输出必须是大于 0 的 token 数，留空表示未知。");
            }

            if (value.ContextWindowTokens is int contextWindow &&
                value.MaxOutputTokens is int maxOutput &&
                maxOutput > contextWindow)
            {
                return Error(
                    ProviderErrorCode.MaxOutputExceedsContextWindow,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.MaxOutputTokens)),
                    "最大输出 token 数不能超过上下文窗口。");
            }

            if (!Enum.IsDefined(value.ReasoningCapability))
            {
                return Error(
                    ProviderErrorCode.InvalidReasoningCapability,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.ReasoningCapability)),
                    "模型推理能力类型无效。");
            }

            if (!Enum.IsDefined(value.DefaultReasoningEffort))
            {
                return Error(
                    ProviderErrorCode.InvalidReasoningEffort,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.DefaultReasoningEffort)),
                    "默认思考强度无效。");
            }

            bool reasoningDefaultsValid = value.ReasoningCapability switch
            {
                ModelReasoningCapability.Inherit or
                    ModelReasoningCapability.Unsupported =>
                    !value.DefaultThinkingEnabled &&
                    value.DefaultReasoningEffort ==
                        ReasoningEffort.ProviderDefault,
                ModelReasoningCapability.Toggle =>
                    value.DefaultReasoningEffort ==
                        ReasoningEffort.ProviderDefault,
                ModelReasoningCapability.Effort =>
                    value.DefaultThinkingEnabled ||
                    value.DefaultReasoningEffort ==
                        ReasoningEffort.ProviderDefault,
                _ => false
            };

            if (!reasoningDefaultsValid)
            {
                return Error(
                    ProviderErrorCode.InvalidReasoningDefaults,
                    GetModelFieldName(
                        index,
                        nameof(SaveProviderModelCommand.DefaultReasoningEffort)),
                    "当前推理能力类型与默认思考开关或思考强度不一致。");
            }

            normalizedValues.Add(new NormalizedProviderModel(
                ModelId: modelId,
                DisplayName: displayName,
                ContextWindowTokens: value.ContextWindowTokens,
                MaxOutputTokens: value.MaxOutputTokens,
                ReasoningCapability: value.ReasoningCapability,
                DefaultThinkingEnabled: value.DefaultThinkingEnabled,
                DefaultReasoningEffort: value.DefaultReasoningEffort));
        }

        if (normalizedDefault.Length == 0)
        {
            return Error(
                ProviderErrorCode.DefaultModelRequired,
                nameof(SaveProviderProfileCommand.DefaultModelId),
                "必须指定默认模型。");
        }

        if (normalizedDefault.Length > ProviderRules.MaxModelIdLength ||
            normalizedDefault.Contains('\r') ||
            normalizedDefault.Contains('\n'))
        {
            return Error(
                ProviderErrorCode.InvalidModelId,
                nameof(SaveProviderProfileCommand.DefaultModelId),
                $"默认模型标识不能包含换行符或超过 {ProviderRules.MaxModelIdLength} 个字符。");
        }

        string? matchedDefault = null;

        foreach (NormalizedProviderModel model in normalizedValues)
        {
            if (ModelIdComparer.Equals(model.ModelId, normalizedDefault))
            {
                matchedDefault = model.ModelId;
                break;
            }
        }

        if (matchedDefault is null)
        {
            return Error(
                ProviderErrorCode.DefaultModelNotFound,
                nameof(SaveProviderProfileCommand.DefaultModelId),
                "默认模型必须包含在模型列表中。");
        }

        normalizedDefault = matchedDefault;
        return null;
    }

    private static string GetModelFieldName(
        int index,
        string propertyName)
    {
        return $"{nameof(SaveProviderProfileCommand.Models)}[{index}].{propertyName}";
    }

    private static ProviderError? NormalizeHeaders(
        IReadOnlyDictionary<string, string>? values,
        ProviderAuthScheme authScheme,
        string apiKeyHeaderName,
        out Dictionary<string, string> normalizedValues,
        bool allowRuntimeManagedHeaders = false)
    {
        normalizedValues = new Dictionary<string, string>(HeaderNameComparer);

        if (values is null)
        {
            return Error(
                ProviderErrorCode.InvalidHeader,
                nameof(SaveProviderProfileCommand.CustomHeaders),
                "自定义请求头集合无效。");
        }

        if (values.Count > ProviderRules.MaxHeaderCount)
        {
            return Error(
                ProviderErrorCode.TooManyHeaders,
                nameof(SaveProviderProfileCommand.CustomHeaders),
                $"自定义请求头数量不能超过 {ProviderRules.MaxHeaderCount} 个。");
        }

        foreach (KeyValuePair<string, string> pair in values)
        {
            if (!IsValidHeaderName(pair.Key) ||
                !IsValidHeaderValue(pair.Value) ||
                (!allowRuntimeManagedHeaders &&
                 (RuntimeManagedHeaderNames.Contains(pair.Key) ||
                  HeaderNameComparer.Equals(pair.Key, "Authorization"))))
            {
                return Error(
                    ProviderErrorCode.InvalidHeader,
                    nameof(SaveProviderProfileCommand.CustomHeaders),
                    "自定义请求头无效、包含 CR/LF，或与运行时管理的请求头冲突。");
            }

            if (!normalizedValues.TryAdd(pair.Key, pair.Value))
            {
                return Error(
                    ProviderErrorCode.DuplicateHeader,
                    nameof(SaveProviderProfileCommand.CustomHeaders),
                    "自定义请求头名称不能重复。");
            }

            string? credentialHeaderName = authScheme switch
            {
                ProviderAuthScheme.Bearer => "Authorization",
                ProviderAuthScheme.ApiKeyHeader => apiKeyHeaderName,
                _ => null
            };

            if (credentialHeaderName is not null &&
                HeaderNameComparer.Equals(pair.Key, credentialHeaderName))
            {
                return Error(
                    ProviderErrorCode.DuplicateHeader,
                    nameof(SaveProviderProfileCommand.CustomHeaders),
                    "自定义请求头不能与鉴权请求头重复。");
            }
        }

        return null;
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

    private static bool IsPersistedDocumentValid(ProviderSettingsDocument document)
    {
        if (document.SchemaVersion != ProviderSettingsDocument.CurrentSchemaVersion ||
            document.Profiles is null)
        {
            return false;
        }

        HashSet<Guid> ids = [];
        HashSet<string> names = new(DisplayNameComparer);

        foreach (StoredProviderProfile? profile in document.Profiles)
        {
            if (profile is null ||
                profile.Id == Guid.Empty ||
                !ids.Add(profile.Id) ||
                profile.PresetId is null ||
                profile.PresetId != profile.PresetId.Trim() ||
                FindPreset(profile.PresetId) is not ProviderPresetDto preset ||
                !Enum.IsDefined(profile.Protocol) ||
                profile.Protocol != preset.Protocol ||
                !Enum.IsDefined(profile.AuthScheme) ||
                profile.Models is null ||
                profile.CustomHeaders is null ||
                profile.CreatedAtUtc > profile.UpdatedAtUtc)
            {
                return false;
            }

            if (NormalizeDisplayName(profile.DisplayName, out string displayName) is not null ||
                displayName != profile.DisplayName ||
                !names.Add(displayName) ||
                NormalizeBaseUrl(profile.BaseUrl, out string baseUrl) is not null ||
                baseUrl != profile.BaseUrl ||
                NormalizeAuthHeaderName(
                    profile.AuthScheme,
                    profile.ApiKeyHeaderName,
                    out string apiKeyHeaderName,
                    allowRuntimeManagedHeaders: true) is not null ||
                apiKeyHeaderName != profile.ApiKeyHeaderName ||
                !IsPersistedModelsValid(
                    profile.Models,
                    profile.DefaultModelId) ||
                NormalizeHeaders(
                    profile.CustomHeaders,
                    profile.AuthScheme,
                    apiKeyHeaderName,
                    out Dictionary<string, string> headers,
                    allowRuntimeManagedHeaders: true) is not null ||
                !DictionaryEqual(headers, profile.CustomHeaders) ||
                profile.TimeoutSeconds < ProviderRules.MinTimeoutSeconds ||
                profile.TimeoutSeconds > ProviderRules.MaxTimeoutSeconds ||
                profile.RetryCount < ProviderRules.MinRetryCount ||
                profile.RetryCount > ProviderRules.MaxRetryCount ||
                !IsPersistedSecretValid(profile, preset) ||
                !IsPersistedVerificationValid(
                    profile.Verification, profile.Models))
            {
                return false;
            }
        }

        if (document.DefaultProviderId is Guid defaultId)
        {
            StoredProviderProfile? defaultProfile = null;

            foreach (StoredProviderProfile profile in document.Profiles)
            {
                if (profile.Id == defaultId)
                {
                    defaultProfile = profile;
                    break;
                }
            }

            if (defaultProfile is null || !defaultProfile.IsEnabled)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPersistedModelsValid(
        IReadOnlyList<StoredProviderModel> models,
        string defaultModelId)
    {
        List<SaveProviderModelCommand> commands =
            new(models.Count);

        foreach (StoredProviderModel? model in models)
        {
            if (model is null)
            {
                return false;
            }

            commands.Add(new SaveProviderModelCommand(
                ModelId: model.ModelId,
                DisplayName: model.DisplayName,
                ContextWindowTokens: model.ContextWindowTokens,
                MaxOutputTokens: model.MaxOutputTokens,
                ReasoningCapability: model.ReasoningCapability,
                DefaultThinkingEnabled: model.DefaultThinkingEnabled,
                DefaultReasoningEffort: model.DefaultReasoningEffort));
        }

        return NormalizeModels(
                commands,
                defaultModelId,
                out List<NormalizedProviderModel> normalizedModels,
                out string normalizedDefault) is null &&
            normalizedDefault == defaultModelId &&
            ModelsEqual(normalizedModels, models);
    }

    private static bool ModelsEqual(
        IReadOnlyList<NormalizedProviderModel> normalized,
        IReadOnlyList<StoredProviderModel> stored)
    {
        if (normalized.Count != stored.Count)
        {
            return false;
        }

        for (int index = 0; index < normalized.Count; index++)
        {
            NormalizedProviderModel left = normalized[index];
            StoredProviderModel right = stored[index];

            if (!ModelIdComparer.Equals(left.ModelId, right.ModelId) ||
                !string.Equals(
                    left.DisplayName,
                    right.DisplayName,
                    StringComparison.Ordinal) ||
                left.ContextWindowTokens != right.ContextWindowTokens ||
                left.MaxOutputTokens != right.MaxOutputTokens ||
                left.ReasoningCapability != right.ReasoningCapability ||
                left.DefaultThinkingEnabled != right.DefaultThinkingEnabled ||
                left.DefaultReasoningEffort != right.DefaultReasoningEffort)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SavedProfileConfigurationEquals(
        StoredProviderProfile left,
        StoredProviderProfile right)
    {
        return left.Id == right.Id &&
            string.Equals(
                left.PresetId,
                right.PresetId,
                StringComparison.Ordinal) &&
            string.Equals(
                left.DisplayName,
                right.DisplayName,
                StringComparison.Ordinal) &&
            left.Protocol == right.Protocol &&
            string.Equals(
                left.BaseUrl,
                right.BaseUrl,
                StringComparison.Ordinal) &&
            left.AuthScheme == right.AuthScheme &&
            string.Equals(
                left.ApiKeyHeaderName,
                right.ApiKeyHeaderName,
                StringComparison.Ordinal) &&
            string.Equals(
                left.ApiKey,
                right.ApiKey,
                StringComparison.Ordinal) &&
            StoredModelsEqual(left.Models, right.Models) &&
            ModelIdComparer.Equals(
                left.DefaultModelId,
                right.DefaultModelId) &&
            DictionaryEqual(
                left.CustomHeaders,
                right.CustomHeaders) &&
            left.TimeoutSeconds == right.TimeoutSeconds &&
            left.RetryCount == right.RetryCount &&
            left.IsEnabled == right.IsEnabled &&
            left.CreatedAtUtc == right.CreatedAtUtc &&
            left.UpdatedAtUtc == right.UpdatedAtUtc;
    }

    private static bool StoredModelsEqual(
        IReadOnlyList<StoredProviderModel> left,
        IReadOnlyList<StoredProviderModel> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            StoredProviderModel leftModel = left[index];
            StoredProviderModel rightModel = right[index];

            if (!ModelIdComparer.Equals(
                    leftModel.ModelId,
                    rightModel.ModelId) ||
                !string.Equals(
                    leftModel.DisplayName,
                    rightModel.DisplayName,
                    StringComparison.Ordinal) ||
                leftModel.ContextWindowTokens !=
                    rightModel.ContextWindowTokens ||
                leftModel.MaxOutputTokens !=
                    rightModel.MaxOutputTokens ||
                leftModel.ReasoningCapability !=
                    rightModel.ReasoningCapability ||
                leftModel.DefaultThinkingEnabled !=
                    rightModel.DefaultThinkingEnabled ||
                leftModel.DefaultReasoningEffort !=
                    rightModel.DefaultReasoningEffort)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPersistedSecretValid(
        StoredProviderProfile profile,
        ProviderPresetDto preset)
    {
        if (profile.ApiKey is not null &&
            (string.IsNullOrWhiteSpace(profile.ApiKey) ||
             profile.ApiKey.Length > ProviderRules.MaxApiKeyLength ||
             profile.ApiKey.Contains('\r') ||
             profile.ApiKey.Contains('\n')))
        {
            return false;
        }

        bool keyRequired = profile.IsEnabled &&
            (preset.RequiresApiKey || profile.AuthScheme != ProviderAuthScheme.None);

        return !keyRequired || !string.IsNullOrWhiteSpace(profile.ApiKey);
    }

    private static bool IsPersistedVerificationValid(
        StoredProviderVerificationSet? verification,
        IReadOnlyList<StoredProviderModel> models)
    {
        if (verification is null)
        {
            return true;
        }

        if (!IsValidFingerprint(verification.ConfigurationFingerprint) ||
            verification.Models is null ||
            verification.Models.Count == 0 ||
            verification.Models.Count > models.Count)
        {
            return false;
        }

        int previousModelIndex = -1;

        foreach (StoredProviderModelVerification? modelVerification in
                 verification.Models)
        {
            if (modelVerification is null ||
                !Enum.IsDefined(modelVerification.Outcome) ||
                modelVerification.Outcome ==
                    ProviderVerificationOutcome.Unverified ||
                modelVerification.CheckedAtUtc.Offset != TimeSpan.Zero ||
                (modelVerification.LatencyMilliseconds is not null &&
                 modelVerification.LatencyMilliseconds < 0))
            {
                return false;
            }

            int modelIndex = -1;

            for (int index = 0; index < models.Count; index++)
            {
                if (ModelIdComparer.Equals(
                        models[index].ModelId,
                        modelVerification.ModelId))
                {
                    modelIndex = index;
                    break;
                }
            }

            if (modelIndex <= previousModelIndex)
            {
                return false;
            }

            previousModelIndex = modelIndex;
        }

        return true;
    }

    private static bool DictionaryEqual(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, string> pair in left)
        {
            if (!right.TryGetValue(pair.Key, out string? value) ||
                !string.Equals(value, pair.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static ProviderConnectionProbeSettings CreateProbeSettings(
        StoredProviderProfile profile,
        ProviderPresetDto preset,
        string modelId)
    {
        bool requiresApiKey = preset.RequiresApiKey ||
            profile.AuthScheme != ProviderAuthScheme.None;

        return new ProviderConnectionProbeSettings(
            presetId: profile.PresetId,
            protocol: profile.Protocol,
            baseUrl: profile.BaseUrl,
            authScheme: profile.AuthScheme,
            apiKeyHeaderName: profile.ApiKeyHeaderName,
            apiKey: profile.ApiKey,
            modelId: modelId,
            defaultHeaders: new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(
                    preset.DefaultHeaders,
                    HeaderNameComparer)),
            customHeaders: new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(
                    profile.CustomHeaders,
                    HeaderNameComparer)),
            timeoutSeconds: profile.TimeoutSeconds,
            requiresApiKey: requiresApiKey);
    }

    private static StoredProviderVerificationSet? PreserveMatchingVerification(
        StoredProviderVerificationSet? verification,
        StoredProviderProfile profile,
        ProviderPresetDto preset)
    {
        if (verification is null ||
            !FingerprintEquals(
                verification.ConfigurationFingerprint,
                CreateConfigurationFingerprint(profile, preset)))
        {
            return null;
        }

        return CloneVerificationSet(verification);
    }

    private static string CreateConfigurationFingerprint(
        StoredProviderProfile profile,
        ProviderPresetDto preset)
    {
        if (!TryCreateConfigurationFingerprint(
                profile,
                preset,
                out string? fingerprint))
        {
            throw new InvalidOperationException(
                "供应商验证配置无法生成指纹。");
        }

        return fingerprint;
    }

    internal static bool TryCreateConfigurationFingerprint(
        StoredProviderProfile profile,
        ProviderPresetDto preset,
        [NotNullWhen(true)] out string? fingerprint)
    {
        return TryCreateConfigurationFingerprint(
            profile,
            preset,
            useLegacyV2Format: false,
            out fingerprint);
    }

    internal static bool TryCreateLegacyV2ConfigurationFingerprint(
        StoredProviderProfile profile,
        ProviderPresetDto preset,
        [NotNullWhen(true)] out string? fingerprint)
    {
        return TryCreateConfigurationFingerprint(
            profile,
            preset,
            useLegacyV2Format: true,
            out fingerprint);
    }

    private static bool TryCreateConfigurationFingerprint(
        StoredProviderProfile profile,
        ProviderPresetDto preset,
        bool useLegacyV2Format,
        [NotNullWhen(true)] out string? fingerprint)
    {
        fingerprint = null;

        if (profile.Models is null ||
            profile.CustomHeaders is null ||
            profile.ApiKeyHeaderName is null ||
            preset.DefaultHeaders is null ||
            !ProviderConnectionProbe.TryNormalizeBaseUrl(
                profile.BaseUrl,
                out string? normalizedBaseUrl))
        {
            return false;
        }

        foreach (StoredProviderModel? model in profile.Models)
        {
            if (model is null)
            {
                return false;
            }
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(
            HashAlgorithmName.SHA256);
        AppendFingerprintString(
            hash,
            useLegacyV2Format
                ? "provider-verification-v1"
                : "provider-verification-v2");
        AppendFingerprintString(hash, profile.PresetId);
        AppendFingerprintInt32(hash, (int)profile.Protocol);
        AppendFingerprintString(hash, normalizedBaseUrl);
        AppendFingerprintInt32(hash, (int)profile.AuthScheme);
        AppendFingerprintString(
            hash,
            profile.ApiKeyHeaderName.ToLowerInvariant());
        AppendFingerprintString(hash, profile.ApiKey, sensitive: true);
        AppendFingerprintString(hash, profile.DefaultModelId);
        AppendFingerprintHeaders(hash, preset.DefaultHeaders);
        AppendFingerprintHeaders(hash, profile.CustomHeaders);

        if (!useLegacyV2Format)
        {
            AppendFingerprintInt32(hash, profile.TimeoutSeconds);
            AppendFingerprintInt32(hash, profile.Models.Count);

            for (int index = 0; index < profile.Models.Count; index++)
            {
                AppendFingerprintInt32(hash, index);
                AppendFingerprintString(
                    hash,
                    profile.Models[index].ModelId);
            }
        }

        byte[] digest = hash.GetHashAndReset();

        try
        {
            fingerprint = Convert.ToHexString(digest);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    private static void AppendFingerprintHeaders(
        IncrementalHash hash,
        IReadOnlyDictionary<string, string> headers)
    {
        List<KeyValuePair<string, string>> ordered = new(headers);
        ordered.Sort(static (left, right) =>
        {
            int nameComparison = StringComparer.OrdinalIgnoreCase.Compare(
                left.Key,
                right.Key);

            return nameComparison != 0
                ? nameComparison
                : StringComparer.Ordinal.Compare(left.Key, right.Key);
        });

        AppendFingerprintInt32(hash, ordered.Count);

        foreach (KeyValuePair<string, string> header in ordered)
        {
            AppendFingerprintString(
                hash,
                header.Key.ToLowerInvariant());
            AppendFingerprintString(
                hash,
                header.Value,
                sensitive: true);
        }
    }

    private static void AppendFingerprintString(
        IncrementalHash hash,
        string? value,
        bool sensitive = false)
    {
        if (value is null)
        {
            AppendFingerprintInt32(hash, -1);
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(value);

        try
        {
            AppendFingerprintInt32(hash, bytes.Length);
            hash.AppendData(bytes);
        }
        finally
        {
            if (sensitive)
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
    }

    private static void AppendFingerprintInt32(
        IncrementalHash hash,
        int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        hash.AppendData(bytes);
    }

    internal static bool FingerprintEquals(
        string? left,
        string? right)
    {
        if (!IsValidFingerprint(left) || !IsValidFingerprint(right))
        {
            return false;
        }

        byte[] leftBytes = Convert.FromHexString(left);
        byte[] rightBytes = Convert.FromHexString(right);

        try
        {
            return CryptographicOperations.FixedTimeEquals(
                leftBytes,
                rightBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(leftBytes);
            CryptographicOperations.ZeroMemory(rightBytes);
        }
    }

    private static bool IsValidFingerprint(
        [NotNullWhen(true)] string? fingerprint)
    {
        if (fingerprint is null || fingerprint.Length != 64)
        {
            return false;
        }

        foreach (char character in fingerprint)
        {
            if (!((character >= '0' && character <= '9') ||
                  (character >= 'A' && character <= 'F') ||
                  (character >= 'a' && character <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static StoredProviderVerificationSet?
        GetMatchingVerificationSet(
            StoredProviderProfile profile,
            ProviderPresetDto preset)
    {
        StoredProviderVerificationSet? verification =
            profile.Verification;

        if (verification is null ||
            !FingerprintEquals(
                verification.ConfigurationFingerprint,
                CreateConfigurationFingerprint(profile, preset)))
        {
            return null;
        }

        return verification;
    }

    private static ProviderVerificationSummaryDto
        CreateVerificationSummaryDto(
            StoredProviderProfile profile,
            StoredProviderVerificationSet? verification)
    {
        int totalModelCount = profile.Models.Count;
        int attemptedModelCount = 0;
        int succeededModelCount = 0;
        DateTimeOffset? lastCheckedAtUtc = null;

        if (verification is not null)
        {
            foreach (StoredProviderModelVerification modelVerification in
                     verification.Models)
            {
                if (modelVerification.Outcome ==
                        ProviderVerificationOutcome.Unverified ||
                    FindModelIndex(
                        profile.Models,
                        modelVerification.ModelId) < 0)
                {
                    continue;
                }

                attemptedModelCount++;

                if (modelVerification.Outcome ==
                    ProviderVerificationOutcome.Succeeded)
                {
                    succeededModelCount++;
                }

                if (lastCheckedAtUtc is null ||
                    modelVerification.CheckedAtUtc >
                        lastCheckedAtUtc.Value)
                {
                    lastCheckedAtUtc = modelVerification.CheckedAtUtc;
                }
            }
        }

        ProviderVerificationAggregateOutcome outcome =
            attemptedModelCount == 0
                ? ProviderVerificationAggregateOutcome.Unverified
                : attemptedModelCount < totalModelCount
                    ? ProviderVerificationAggregateOutcome.Incomplete
                    : succeededModelCount == totalModelCount
                        ? ProviderVerificationAggregateOutcome.AllSucceeded
                        : succeededModelCount == 0
                            ? ProviderVerificationAggregateOutcome.AllFailed
                            : ProviderVerificationAggregateOutcome
                                .PartiallySucceeded;

        return new ProviderVerificationSummaryDto(
            Outcome: outcome,
            TotalModelCount: totalModelCount,
            AttemptedModelCount: attemptedModelCount,
            SucceededModelCount: succeededModelCount,
            LastCheckedAtUtc: lastCheckedAtUtc,
            IsWorkbenchSupported:
                profile.Protocol == ProviderProtocol.OpenAICompatible);
    }

    private static ProviderModelVerificationDto
        CreateModelVerificationDto(
            string modelId,
            StoredProviderVerificationSet? verification)
    {
        StoredProviderModelVerification? modelVerification =
            FindModelVerification(verification, modelId);

        return modelVerification is null
            ? new ProviderModelVerificationDto(
                ProviderVerificationOutcome.Unverified,
                CheckedAtUtc: null,
                LatencyMilliseconds: null)
            : new ProviderModelVerificationDto(
                modelVerification.Outcome,
                modelVerification.CheckedAtUtc,
                modelVerification.LatencyMilliseconds);
    }

    private static StoredProviderModelVerification? FindModelVerification(
        StoredProviderVerificationSet? verification,
        string modelId)
    {
        if (verification is null)
        {
            return null;
        }

        foreach (StoredProviderModelVerification candidate in
                 verification.Models)
        {
            if (ModelIdComparer.Equals(candidate.ModelId, modelId))
            {
                return candidate;
            }
        }

        return null;
    }

    private static int FindModelIndex(
        IReadOnlyList<StoredProviderModel> models,
        string modelId)
    {
        for (int index = 0; index < models.Count; index++)
        {
            if (ModelIdComparer.Equals(models[index].ModelId, modelId))
            {
                return index;
            }
        }

        return -1;
    }

    private static StoredProviderVerificationSet CloneVerificationSet(
        StoredProviderVerificationSet source)
    {
        return new StoredProviderVerificationSet
        {
            ConfigurationFingerprint = source.ConfigurationFingerprint,
            Models = CloneModelVerifications(source.Models)
        };
    }

    private static List<StoredProviderModelVerification>
        CloneModelVerifications(
            IReadOnlyList<StoredProviderModelVerification> source)
    {
        List<StoredProviderModelVerification> clone =
            new(source.Count);

        foreach (StoredProviderModelVerification modelVerification in source)
        {
            clone.Add(new StoredProviderModelVerification
            {
                ModelId = modelVerification.ModelId,
                Outcome = modelVerification.Outcome,
                CheckedAtUtc = modelVerification.CheckedAtUtc,
                LatencyMilliseconds =
                    modelVerification.LatencyMilliseconds
            });
        }

        return clone;
    }

    private static ProviderSettingsSnapshotDto CreateSnapshot(
        ProviderSettingsDocument document)
    {
        ProviderProfileDto[] profiles =
            new ProviderProfileDto[document.Profiles.Count];

        for (int index = 0; index < document.Profiles.Count; index++)
        {
            profiles[index] = ToDto(
                document.Profiles[index],
                document.DefaultProviderId);
        }

        return new ProviderSettingsSnapshotDto(
            Profiles: Array.AsReadOnly(profiles),
            DefaultProviderId: document.DefaultProviderId,
            UpdatedAtUtc: document.UpdatedAtUtc);
    }

    private static ProviderProfileDto ToDto(
        StoredProviderProfile profile,
        Guid? defaultProviderId)
    {
        ProviderPresetDto preset = FindPreset(profile.PresetId)!;

        StoredProviderVerificationSet? verification =
            GetMatchingVerificationSet(profile, preset);
        return new ProviderProfileDto(
            Id: profile.Id,
            PresetId: profile.PresetId,
            DisplayName: profile.DisplayName,
            Protocol: profile.Protocol,
            BaseUrl: profile.BaseUrl,
            AuthScheme: profile.AuthScheme,
            ApiKeyHeaderName: profile.ApiKeyHeaderName,
            Models: CreateModelDtos(profile.Models, verification),
            DefaultModelId: profile.DefaultModelId,
            CustomHeaders: new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(
                    profile.CustomHeaders,
                    HeaderNameComparer)),
            TimeoutSeconds: profile.TimeoutSeconds,
            RetryCount: profile.RetryCount,
            IsEnabled: profile.IsEnabled,
            IsDefault: defaultProviderId == profile.Id,
            HasApiKey: !string.IsNullOrWhiteSpace(profile.ApiKey),
            CreatedAtUtc: profile.CreatedAtUtc,
            UpdatedAtUtc: profile.UpdatedAtUtc,
            Verification: CreateVerificationSummaryDto(
                profile,
                verification));
    }

    private static ProviderSettingsDocument CloneDocument(
        ProviderSettingsDocument source)
    {
        ProviderSettingsDocument clone = new()
        {
            SchemaVersion = source.SchemaVersion,
            DefaultProviderId = source.DefaultProviderId,
            UpdatedAtUtc = source.UpdatedAtUtc,
            Profiles = new List<StoredProviderProfile>(source.Profiles.Count)
        };

        foreach (StoredProviderProfile profile in source.Profiles)
        {
            clone.Profiles.Add(CloneProfile(profile));
        }

        return clone;
    }

    private static StoredProviderProfile CloneProfile(
        StoredProviderProfile source)
    {
        return new StoredProviderProfile
        {
            Id = source.Id,
            PresetId = source.PresetId,
            DisplayName = source.DisplayName,
            Protocol = source.Protocol,
            BaseUrl = source.BaseUrl,
            AuthScheme = source.AuthScheme,
            ApiKeyHeaderName = source.ApiKeyHeaderName,
            ApiKey = source.ApiKey,
            Models = CloneModels(source.Models),
            DefaultModelId = source.DefaultModelId,
            CustomHeaders = new Dictionary<string, string>(
                source.CustomHeaders,
                HeaderNameComparer),
            TimeoutSeconds = source.TimeoutSeconds,
            RetryCount = source.RetryCount,
            IsEnabled = source.IsEnabled,
            Verification = source.Verification is null
                ? null
                : CloneVerificationSet(source.Verification),
            CreatedAtUtc = source.CreatedAtUtc,
            UpdatedAtUtc = source.UpdatedAtUtc
        };
    }

    private static List<StoredProviderModel> CreateStoredModels(
        IReadOnlyList<NormalizedProviderModel> models)
    {
        List<StoredProviderModel> stored =
            new(models.Count);

        foreach (NormalizedProviderModel model in models)
        {
            stored.Add(new StoredProviderModel
            {
                ModelId = model.ModelId,
                DisplayName = model.DisplayName,
                ContextWindowTokens = model.ContextWindowTokens,
                MaxOutputTokens = model.MaxOutputTokens,
                ReasoningCapability = model.ReasoningCapability,
                DefaultThinkingEnabled = model.DefaultThinkingEnabled,
                DefaultReasoningEffort = model.DefaultReasoningEffort
            });
        }

        return stored;
    }

    private static IReadOnlyList<ProviderModelDto> CreateModelDtos(
        IReadOnlyList<StoredProviderModel> models,
        StoredProviderVerificationSet? verification)
    {
        ProviderModelDto[] result = new ProviderModelDto[models.Count];

        for (int index = 0; index < models.Count; index++)
        {
            StoredProviderModel model = models[index];
            result[index] = new ProviderModelDto(
                ModelId: model.ModelId,
                DisplayName: model.DisplayName,
                ContextWindowTokens: model.ContextWindowTokens,
                MaxOutputTokens: model.MaxOutputTokens,
                ReasoningCapability: model.ReasoningCapability,
                DefaultThinkingEnabled: model.DefaultThinkingEnabled,
                DefaultReasoningEffort: model.DefaultReasoningEffort,
                Verification: CreateModelVerificationDto(
                    model.ModelId,
                    verification));
        }

        return Array.AsReadOnly(result);
    }

    private static List<StoredProviderModel> CloneModels(
        IReadOnlyList<StoredProviderModel> models)
    {
        List<StoredProviderModel> clone =
            new(models.Count);

        foreach (StoredProviderModel model in models)
        {
            clone.Add(new StoredProviderModel
            {
                ModelId = model.ModelId,
                DisplayName = model.DisplayName,
                ContextWindowTokens = model.ContextWindowTokens,
                MaxOutputTokens = model.MaxOutputTokens,
                ReasoningCapability = model.ReasoningCapability,
                DefaultThinkingEnabled = model.DefaultThinkingEnabled,
                DefaultReasoningEffort = model.DefaultReasoningEffort
            });
        }

        return clone;
    }

    private long GetConfigurationVersion(Guid providerId)
    {
        return _configurationVersions.TryGetValue(
            providerId,
            out long version)
                ? version
                : 0;
    }

    private void AdvanceConfigurationVersion(Guid providerId)
    {
        _configurationVersions[providerId] =
            unchecked(GetConfigurationVersion(providerId) + 1);
    }

    private static bool HasEnabledProfile(ProviderSettingsDocument document)
    {
        foreach (StoredProviderProfile profile in document.Profiles)
        {
            if (profile.IsEnabled)
            {
                return true;
            }
        }

        return false;
    }

    private static int FindProfileIndex(
        ProviderSettingsDocument document,
        Guid? providerId)
    {
        if (providerId is null)
        {
            return -1;
        }

        return FindProfileIndex(document, providerId.Value);
    }

    private static int FindProfileIndex(
        ProviderSettingsDocument document,
        Guid providerId)
    {
        for (int index = 0; index < document.Profiles.Count; index++)
        {
            if (document.Profiles[index].Id == providerId)
            {
                return index;
            }
        }

        return -1;
    }

    private static ProviderPresetDto? FindPreset(string presetId)
    {
        foreach (ProviderPresetDto preset in BuiltInProviderCatalog.GetPresets())
        {
            if (string.Equals(preset.Id, presetId, StringComparison.Ordinal))
            {
                return preset;
            }
        }

        return null;
    }

    private static ProviderError CreateStorageError(ProviderStorageError? storageError)
    {
        if (storageError?.Kind == ProviderStorageFailureKind.Corrupted)
        {
            return Error(
                ProviderErrorCode.StorageCorrupted,
                fieldName: null,
                storageError.Message);
        }

        return Error(
            ProviderErrorCode.StorageUnavailable,
            fieldName: null,
            storageError?.Message ?? "供应商设置存储不可用。");
    }

    private static ProviderError Error(
        ProviderErrorCode code,
        string? fieldName,
        string message)
    {
        return new ProviderError(code, fieldName, message);
    }

    private static ProviderResult<T> Success<T>(T value)
        where T : class
    {
        return new ProviderResult<T>(
            IsSuccess: true,
            Value: value,
            Error: null);
    }

    private static ProviderResult<T> Failure<T>(ProviderError error)
        where T : class
    {
        return new ProviderResult<T>(
            IsSuccess: false,
            Value: null,
            Error: error);
    }

    private sealed record ProviderVerificationPlan(
        Guid ProviderId,
        long ConfigurationVersion,
        string ConfigurationFingerprint,
        StoredProviderProfile SavedProfile,
        IReadOnlyList<ProviderVerificationModelPlan> Models);

    private sealed record ProviderVerificationModelPlan(
        string ModelId,
        ProviderConnectionProbeSettings Settings);

    private sealed record NormalizedProviderModel(
        string ModelId,
        string? DisplayName,
        int? ContextWindowTokens,
        int? MaxOutputTokens,
        ModelReasoningCapability ReasoningCapability,
        bool DefaultThinkingEnabled,
        ReasoningEffort DefaultReasoningEffort);

    private sealed record NormalizedProviderInput(
        string PresetId,
        string DisplayName,
        ProviderProtocol Protocol,
        string BaseUrl,
        ProviderAuthScheme AuthScheme,
        string ApiKeyHeaderName,
        string? ApiKey,
        IReadOnlyList<NormalizedProviderModel> Models,
        string DefaultModelId,
        IReadOnlyDictionary<string, string> CustomHeaders,
        int TimeoutSeconds,
        int RetryCount,
        bool IsEnabled,
        bool MakeDefault);
}
