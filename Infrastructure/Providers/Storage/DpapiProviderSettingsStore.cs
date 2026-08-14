using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Providers.Storage;

internal sealed class DpapiProviderSettingsStore : IProviderSettingsStore
{
    private const string StorageDirectoryName = "AIPromptManager";
    private const string StorageFileName = "provider-settings.v1.dat";
    private const string BackupSuffix = ".bak";

    private readonly string? _dataPath;
    private readonly string? _backupPath;
    private bool _preserveBackupOnNextSave;

    private DpapiProviderSettingsStore(string? dataPath)
    {
        _dataPath = dataPath;
        _backupPath = dataPath is null ? null : dataPath + BackupSuffix;
    }

    public string? Path => _dataPath;

    public static DpapiProviderSettingsStore Create(string? dataPath)
    {
        if (dataPath is not null && string.IsNullOrWhiteSpace(dataPath))
        {
            throw new ArgumentException(
                "供应商设置存储路径不能为空白。",
                nameof(dataPath));
        }

        return new DpapiProviderSettingsStore(dataPath);
    }

    public static DpapiProviderSettingsStore CreateDefault()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return Create(dataPath: null);
        }

        return Create(
            System.IO.Path.Combine(
                localAppData,
                StorageDirectoryName,
                StorageFileName));
    }

    public async Task<ProviderStorageLoadResult> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_dataPath is null || _backupPath is null)
        {
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法确定供应商设置存储路径。");
        }

        FileLoadAttempt primary = await TryLoadFileAsync(
            _dataPath,
            cancellationToken).ConfigureAwait(false);

        if (primary.Status == FileLoadStatus.Success)
        {
            _preserveBackupOnNextSave = false;
            return ProviderStorageLoadResult.Success(
                primary.Document!,
                primary.RequiresMigrationSave);
        }

        if (primary.Status == FileLoadStatus.Unavailable)
        {
            _preserveBackupOnNextSave = false;
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法读取供应商设置主文件。");
        }

        if (primary.Status == FileLoadStatus.UnsupportedSchema)
        {
            _preserveBackupOnNextSave = false;
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Corrupted,
                "供应商设置主文件版本不受支持。");
        }

        FileLoadAttempt backup = await TryLoadFileAsync(
            _backupPath,
            cancellationToken).ConfigureAwait(false);

        if (backup.Status == FileLoadStatus.Success)
        {
            _preserveBackupOnNextSave = true;
            return ProviderStorageLoadResult.Success(
                backup.Document!,
                backup.RequiresMigrationSave);
        }

        if (primary.Status == FileLoadStatus.Missing &&
            backup.Status == FileLoadStatus.Missing)
        {
            _preserveBackupOnNextSave = false;
            return ProviderStorageLoadResult.Success(
                ProviderSettingsDocument.CreateEmpty());
        }

        if (backup.Status == FileLoadStatus.Unavailable)
        {
            _preserveBackupOnNextSave = false;
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法读取供应商设置主文件或备份。");
        }

        _preserveBackupOnNextSave = false;
        return ProviderStorageLoadResult.Failure(
            ProviderStorageFailureKind.Corrupted,
            "供应商设置主文件与备份均无法解密或解析。");
    }

    internal async Task<ProviderStorageLoadResult> ValidateReadOnlyAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_dataPath is null || _backupPath is null)
        {
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法确定供应商设置存储路径。");
        }

        FileLoadAttempt primary = await TryLoadFileAsync(
            _dataPath,
            cancellationToken).ConfigureAwait(false);

        if (primary.Status == FileLoadStatus.Success)
        {
            return ProviderStorageLoadResult.Success(
                primary.Document!,
                primary.RequiresMigrationSave);
        }

        if (primary.Status == FileLoadStatus.Unavailable)
        {
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法读取供应商设置主文件。");
        }

        if (primary.Status == FileLoadStatus.UnsupportedSchema)
        {
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Corrupted,
                "供应商设置主文件版本不受支持。");
        }

        FileLoadAttempt backup = await TryLoadFileAsync(
            _backupPath,
            cancellationToken).ConfigureAwait(false);

        if (backup.Status == FileLoadStatus.Success)
        {
            return ProviderStorageLoadResult.Success(
                backup.Document!,
                backup.RequiresMigrationSave);
        }

        if (primary.Status == FileLoadStatus.Missing &&
            backup.Status == FileLoadStatus.Missing)
        {
            return ProviderStorageLoadResult.Success(
                ProviderSettingsDocument.CreateEmpty());
        }

        if (backup.Status == FileLoadStatus.Unavailable)
        {
            return ProviderStorageLoadResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法读取供应商设置主文件或备份。");
        }

        return ProviderStorageLoadResult.Failure(
            ProviderStorageFailureKind.Corrupted,
            "供应商设置主文件与备份均无法解密或解析。");
    }

    public async Task<ProviderStorageSaveResult> SaveAsync(
        ProviderSettingsDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        if (document.SchemaVersion != ProviderSettingsDocument.CurrentSchemaVersion)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Corrupted,
                "仅允许保存当前版本的供应商设置。");
        }

        if (_dataPath is null || _backupPath is null)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法确定供应商设置存储路径。");
        }

        byte[]? plaintext = null;
        byte[]? ciphertext = null;
        string? temporaryPath = null;

        try
        {
            plaintext = JsonSerializer.SerializeToUtf8Bytes(
                document,
                ProviderSettingsJsonContext.Default.ProviderSettingsDocument);

            cancellationToken.ThrowIfCancellationRequested();
            ciphertext = Win32Dpapi.Protect(plaintext);

            string? directoryPath = System.IO.Path.GetDirectoryName(_dataPath);

            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return ProviderStorageSaveResult.Failure(
                    ProviderStorageFailureKind.Unavailable,
                    "供应商设置存储目录无效。");
            }

            Directory.CreateDirectory(directoryPath);

            temporaryPath = System.IO.Path.Combine(
                directoryPath,
                $"{StorageFileName}.{Guid.NewGuid():N}.tmp");

            await WriteEncryptedFileAsync(
                temporaryPath,
                ciphertext,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (File.Exists(_dataPath))
            {
                if (_preserveBackupOnNextSave)
                {
                    File.Replace(
                        temporaryPath,
                        _dataPath,
                        destinationBackupFileName: null,
                        ignoreMetadataErrors: true);
                }
                else
                {
                    File.Replace(
                        temporaryPath,
                        _dataPath,
                        _backupPath,
                        ignoreMetadataErrors: true);
                }
            }
            else
            {
                File.Move(temporaryPath, _dataPath);
            }

            temporaryPath = null;
            _preserveBackupOnNextSave = false;
            return ProviderStorageSaveResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DpapiOperationException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "Windows 无法加密供应商设置。");
        }
        catch (JsonException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法序列化供应商设置。");
        }
        catch (NotSupportedException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法序列化供应商设置。");
        }
        catch (IOException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "无法原子保存供应商设置。");
        }
        catch (UnauthorizedAccessException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "没有权限保存供应商设置。");
        }
        catch (ArgumentException)
        {
            return ProviderStorageSaveResult.Failure(
                ProviderStorageFailureKind.Unavailable,
                "供应商设置存储路径无效。");
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            if (ciphertext is not null)
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }

            if (temporaryPath is not null)
            {
                TryDeleteTemporaryFile(temporaryPath);
            }
        }
    }

    private static async Task<FileLoadAttempt> TryLoadFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        byte[]? plaintext = null;

        try
        {
            byte[] ciphertext = await File.ReadAllBytesAsync(
                path,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            plaintext = Win32Dpapi.Unprotect(ciphertext);
            cancellationToken.ThrowIfCancellationRequested();

            using JsonDocument jsonDocument = JsonDocument.Parse(plaintext);

            if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object ||
                !jsonDocument.RootElement.TryGetProperty(
                    "schemaVersion",
                    out JsonElement schemaElement) ||
                schemaElement.ValueKind != JsonValueKind.Number ||
                !schemaElement.TryGetInt32(out int schemaVersion))
            {
                return FileLoadAttempt.Corrupted();
            }

            if (schemaVersion == ProviderSettingsDocument.CurrentSchemaVersion)
            {
                ProviderSettingsDocument? currentDocument =
                    JsonSerializer.Deserialize(
                        plaintext,
                        ProviderSettingsJsonContext.Default.ProviderSettingsDocument);

                if (currentDocument is null ||
                    currentDocument.SchemaVersion !=
                        ProviderSettingsDocument.CurrentSchemaVersion)
                {
                    return FileLoadAttempt.Corrupted();
                }

                return FileLoadAttempt.Success(
                    currentDocument,
                    requiresMigrationSave: false);
            }

            if (schemaVersion == 2)
            {
                LegacyProviderSettingsDocumentV2? legacyDocument =
                    JsonSerializer.Deserialize(
                        plaintext,
                        ProviderSettingsJsonContext.Default
                            .LegacyProviderSettingsDocumentV2);

                if (legacyDocument is null ||
                    legacyDocument.SchemaVersion != 2 ||
                    !TryMigrateV2Document(
                        legacyDocument,
                        out ProviderSettingsDocument? migratedDocument))
                {
                    return FileLoadAttempt.Corrupted();
                }

                return FileLoadAttempt.Success(
                    migratedDocument!,
                    requiresMigrationSave: true);
            }

            if (schemaVersion == 1)
            {
                LegacyProviderSettingsDocumentV1? legacyDocument =
                    JsonSerializer.Deserialize(
                        plaintext,
                        ProviderSettingsJsonContext.Default
                            .LegacyProviderSettingsDocumentV1);

                if (legacyDocument is null ||
                    legacyDocument.SchemaVersion != 1 ||
                    !TryMigrateV1Document(
                        legacyDocument,
                        out ProviderSettingsDocument? migratedDocument))
                {
                    return FileLoadAttempt.Corrupted();
                }

                return FileLoadAttempt.Success(
                    migratedDocument!,
                    requiresMigrationSave: true);
            }

            return FileLoadAttempt.UnsupportedSchema();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            return FileLoadAttempt.Missing();
        }
        catch (DirectoryNotFoundException)
        {
            return FileLoadAttempt.Missing();
        }
        catch (DpapiOperationException)
        {
            return FileLoadAttempt.Corrupted();
        }
        catch (JsonException)
        {
            return FileLoadAttempt.Corrupted();
        }
        catch (NotSupportedException)
        {
            return FileLoadAttempt.Corrupted();
        }
        catch (IOException)
        {
            return FileLoadAttempt.Unavailable();
        }
        catch (UnauthorizedAccessException)
        {
            return FileLoadAttempt.Unavailable();
        }
        catch (ArgumentException)
        {
            return FileLoadAttempt.Unavailable();
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    private static bool TryMigrateV2Document(
        LegacyProviderSettingsDocumentV2 legacyDocument,
        out ProviderSettingsDocument? migratedDocument)
    {
        migratedDocument = new ProviderSettingsDocument
        {
            SchemaVersion = ProviderSettingsDocument.CurrentSchemaVersion,
            DefaultProviderId = legacyDocument.DefaultProviderId,
            UpdatedAtUtc = legacyDocument.UpdatedAtUtc,
            Profiles = []
        };

        if (legacyDocument.Profiles is null)
        {
            migratedDocument.Profiles = null!;
            return true;
        }

        foreach (LegacyStoredProviderProfileV2? legacyProfile in
                 legacyDocument.Profiles)
        {
            if (legacyProfile is null)
            {
                migratedDocument.Profiles.Add(null!);
                continue;
            }

            List<StoredProviderModel> models;

            if (legacyProfile.Models is null)
            {
                models = null!;
            }
            else
            {
                models = new List<StoredProviderModel>(
                    legacyProfile.Models.Count);

                foreach (LegacyStoredProviderModelV2? legacyModel in
                         legacyProfile.Models)
                {
                    if (legacyModel is null)
                    {
                        models.Add(null!);
                        continue;
                    }

                    models.Add(new StoredProviderModel
                    {
                        ModelId = legacyModel.ModelId,
                        DisplayName = legacyModel.DisplayName,
                        ContextWindowTokens =
                            legacyModel.ContextWindowTokens,
                        MaxOutputTokens = legacyModel.MaxOutputTokens,
                        ReasoningCapability =
                            legacyModel.ReasoningCapability,
                        DefaultThinkingEnabled =
                            legacyModel.DefaultThinkingEnabled,
                        DefaultReasoningEffort =
                            legacyModel.DefaultReasoningEffort
                    });
                }
            }

            Dictionary<string, string> customHeaders;

            if (legacyProfile.CustomHeaders is null)
            {
                customHeaders = null!;
            }
            else
            {
                customHeaders = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

                foreach (KeyValuePair<string, string> pair in
                         legacyProfile.CustomHeaders)
                {
                    if (!customHeaders.TryAdd(pair.Key, pair.Value))
                    {
                        migratedDocument = null;
                        return false;
                    }
                }
            }

            StoredProviderProfile profile = new()
            {
                Id = legacyProfile.Id,
                PresetId = legacyProfile.PresetId,
                DisplayName = legacyProfile.DisplayName,
                Protocol = legacyProfile.Protocol,
                BaseUrl = legacyProfile.BaseUrl,
                AuthScheme = legacyProfile.AuthScheme,
                ApiKeyHeaderName = legacyProfile.ApiKeyHeaderName,
                ApiKey = legacyProfile.ApiKey,
                Models = models,
                DefaultModelId = legacyProfile.DefaultModelId,
                CustomHeaders = customHeaders,
                TimeoutSeconds = legacyProfile.TimeoutSeconds,
                RetryCount = legacyProfile.RetryCount,
                IsEnabled = legacyProfile.IsEnabled,
                CreatedAtUtc = legacyProfile.CreatedAtUtc,
                UpdatedAtUtc = legacyProfile.UpdatedAtUtc
            };

            if (!TryMigrateV2Verification(
                    profile,
                    legacyProfile.Verification,
                    out StoredProviderVerificationSet?
                        migratedVerification))
            {
                migratedDocument = null;
                return false;
            }

            profile.Verification = migratedVerification;
            migratedDocument.Profiles.Add(profile);
        }

        return true;
    }

    private static bool TryMigrateV2Verification(
        StoredProviderProfile profile,
        LegacyStoredProviderVerificationV2? legacyVerification,
        out StoredProviderVerificationSet? migratedVerification)
    {
        migratedVerification = null;

        if (legacyVerification is null)
        {
            return true;
        }

        if (!Enum.IsDefined(legacyVerification.Outcome) ||
            legacyVerification.CheckedAtUtc.Offset != TimeSpan.Zero ||
            (legacyVerification.LatencyMilliseconds is not null &&
             legacyVerification.LatencyMilliseconds < 0))
        {
            return false;
        }

        if (legacyVerification.Outcome ==
            ProviderVerificationOutcome.Unverified)
        {
            return true;
        }

        ProviderPresetDto? preset = FindPreset(profile.PresetId);

        if (preset is null ||
            !ProviderSettingsService
                .TryCreateLegacyV2ConfigurationFingerprint(
                    profile,
                    preset,
                    out string? legacyFingerprint))
        {
            return false;
        }

        if (!ProviderSettingsService.FingerprintEquals(
                legacyVerification.ConfigurationFingerprint,
                legacyFingerprint))
        {
            return true;
        }

        int defaultModelIndex = -1;

        for (int index = 0; index < profile.Models.Count; index++)
        {
            if (string.Equals(
                    profile.Models[index].ModelId,
                    profile.DefaultModelId,
                    StringComparison.Ordinal))
            {
                defaultModelIndex = index;
                break;
            }
        }

        if (defaultModelIndex < 0 ||
            !ProviderSettingsService.TryCreateConfigurationFingerprint(
                profile,
                preset,
                out string? currentFingerprint))
        {
            return false;
        }

        migratedVerification = new StoredProviderVerificationSet
        {
            ConfigurationFingerprint = currentFingerprint,
            Models =
            [
                new StoredProviderModelVerification
                {
                    ModelId = profile.Models[defaultModelIndex].ModelId,
                    Outcome = legacyVerification.Outcome,
                    CheckedAtUtc = legacyVerification.CheckedAtUtc,
                    LatencyMilliseconds =
                        legacyVerification.LatencyMilliseconds
                }
            ]
        };

        return true;
    }

    private static ProviderPresetDto? FindPreset(string? presetId)
    {
        foreach (ProviderPresetDto preset in
                 BuiltInProviderCatalog.GetPresets())
        {
            if (string.Equals(
                    preset.Id,
                    presetId,
                    StringComparison.Ordinal))
            {
                return preset;
            }
        }

        return null;
    }

    private static bool TryMigrateV1Document(
        LegacyProviderSettingsDocumentV1 legacyDocument,
        out ProviderSettingsDocument? migratedDocument)
    {
        migratedDocument = new ProviderSettingsDocument
        {
            SchemaVersion = ProviderSettingsDocument.CurrentSchemaVersion,
            DefaultProviderId = legacyDocument.DefaultProviderId,
            UpdatedAtUtc = legacyDocument.UpdatedAtUtc,
            Profiles = []
        };

        if (legacyDocument.Profiles is null)
        {
            migratedDocument.Profiles = null!;
            return true;
        }

        foreach (LegacyStoredProviderProfileV1? legacyProfile in
                 legacyDocument.Profiles)
        {
            if (legacyProfile is null)
            {
                migratedDocument.Profiles.Add(null!);
                continue;
            }

            List<StoredProviderModel> models;

            if (legacyProfile.ModelIds is null)
            {
                models = null!;
            }
            else
            {
                models = new List<StoredProviderModel>(
                    legacyProfile.ModelIds.Count);

                foreach (string? modelId in legacyProfile.ModelIds)
                {
                    models.Add(new StoredProviderModel
                    {
                        ModelId = modelId!,
                        DisplayName = null,
                        ContextWindowTokens = null,
                        MaxOutputTokens = null,
                        ReasoningCapability =
                            ModelReasoningCapability.Inherit,
                        DefaultThinkingEnabled = false,
                        DefaultReasoningEffort =
                            ReasoningEffort.ProviderDefault
                    });
                }
            }

            Dictionary<string, string> customHeaders;

            if (legacyProfile.CustomHeaders is null)
            {
                customHeaders = null!;
            }
            else
            {
                customHeaders = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

                foreach (KeyValuePair<string, string> pair in
                         legacyProfile.CustomHeaders)
                {
                    if (!customHeaders.TryAdd(pair.Key, pair.Value))
                    {
                        migratedDocument = null;
                        return false;
                    }
                }
            }

            migratedDocument.Profiles.Add(new StoredProviderProfile
            {
                Id = legacyProfile.Id,
                PresetId = legacyProfile.PresetId,
                DisplayName = legacyProfile.DisplayName,
                Protocol = legacyProfile.Protocol,
                BaseUrl = legacyProfile.BaseUrl,
                AuthScheme = legacyProfile.AuthScheme,
                ApiKeyHeaderName = legacyProfile.ApiKeyHeaderName,
                ApiKey = legacyProfile.ApiKey,
                Models = models,
                DefaultModelId = legacyProfile.DefaultModelId,
                CustomHeaders = customHeaders,
                TimeoutSeconds = legacyProfile.TimeoutSeconds,
                RetryCount = legacyProfile.RetryCount,
                IsEnabled = legacyProfile.IsEnabled,
                CreatedAtUtc = legacyProfile.CreatedAtUtc,
                UpdatedAtUtc = legacyProfile.UpdatedAtUtc
            });
        }

        return true;
    }

    private static async Task WriteEncryptedFileAsync(
        string path,
        byte[] ciphertext,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);

        await stream.WriteAsync(ciphertext, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stream.Flush(flushToDisk: true);
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (ArgumentException)
        {
        }
    }

    private enum FileLoadStatus
    {
        Success,
        Missing,
        Unavailable,
        UnsupportedSchema,
        Corrupted
    }

    private sealed record FileLoadAttempt(
        FileLoadStatus Status,
        ProviderSettingsDocument? Document,
        bool RequiresMigrationSave)
    {
        public static FileLoadAttempt Success(
            ProviderSettingsDocument document,
            bool requiresMigrationSave)
        {
            return new FileLoadAttempt(
                FileLoadStatus.Success,
                document,
                requiresMigrationSave);
        }

        public static FileLoadAttempt Missing()
        {
            return new FileLoadAttempt(
                FileLoadStatus.Missing,
                null,
                false);
        }

        public static FileLoadAttempt Unavailable()
        {
            return new FileLoadAttempt(
                FileLoadStatus.Unavailable,
                null,
                false);
        }

        public static FileLoadAttempt UnsupportedSchema()
        {
            return new FileLoadAttempt(
                FileLoadStatus.UnsupportedSchema,
                null,
                false);
        }

        public static FileLoadAttempt Corrupted()
        {
            return new FileLoadAttempt(
                FileLoadStatus.Corrupted,
                null,
                false);
        }
    }
}
