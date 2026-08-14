using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Projects;
using AIPromptManager.Projects.Storage;
using AIPromptManager.Providers.Storage;

namespace AIPromptManager.Storage;

internal sealed record ApplicationStorageMigrationRequest(
    string SourceProjectRootPath,
    string? SourceProviderSettingsPath,
    string TargetDataRootPath,
    string MigrationId,
    bool AdoptExistingTarget);

internal sealed record ApplicationStorageMigrationResult(
    bool IsSuccess,
    StorageLocationErrorCode? ErrorCode,
    string? Notice);

internal static class ApplicationStorageMigration
{
    internal const string ProjectDirectoryName = "Project";
    internal const string ProvidersDirectoryName = "Providers";
    internal const string ProviderSettingsFileName =
        "provider-settings.v1.dat";
    internal const string StorageManifestFileName =
        "storage-manifest.v1.json";

    private const int ManifestSchemaVersion = 1;
    private const string BackupSuffix = ".bak";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static async Task<ApplicationStorageMigrationResult>
        ExecuteOrRecoverAsync(
            ApplicationStorageMigrationRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeRequest(
                request,
                out string sourceProjectRoot,
                out string? sourceProviderPath,
                out string targetRoot))
        {
            return Failure(
                StorageLocationErrorCode.InvalidPath,
                "迁移路径或迁移标识无效。");
        }

        if (!WindowsStoragePath.TryResolveExistingDirectory(
                sourceProjectRoot,
                out StorageDirectoryIdentity? sourceProjectIdentity) ||
            sourceProjectIdentity is null)
        {
            return Failure(
                StorageLocationErrorCode.SourceUnavailable,
                "当前项目存储目录不可用，或其路径包含重解析点。");
        }

        string? providerDirectory = sourceProviderPath is null
            ? null
            : Path.GetDirectoryName(sourceProviderPath);
        string? providerPhysicalRoot = null;

        if (providerDirectory is not null &&
            !WindowsStoragePath.TryResolveDirectoryPath(
                providerDirectory,
                out providerPhysicalRoot))
        {
            return Failure(
                StorageLocationErrorCode.SourceUnavailable,
                "当前供应商配置目录不可用，或其路径包含重解析点。");
        }

        string? targetParent = Path.GetDirectoryName(targetRoot);

        if (string.IsNullOrWhiteSpace(targetParent) ||
            !WindowsStoragePath.TryResolveExistingDirectory(
                targetParent,
                out StorageDirectoryIdentity? targetParentIdentity) ||
            targetParentIdentity is null ||
            !WindowsStoragePath.TryGetProspectiveChildPath(
                targetParentIdentity,
                Path.GetFileName(targetRoot),
                out string verifiedTargetRoot,
                out string targetPhysicalRoot) ||
            !string.Equals(
                NormalizePath(verifiedTargetRoot),
                targetRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            return Failure(
                StorageLocationErrorCode.TargetUnavailable,
                "目标父目录不可用，或其路径包含重解析点。");
        }

        if (WindowsStoragePath.PathsOverlap(
                sourceProjectIdentity.PhysicalPath,
                targetPhysicalRoot) ||
            (providerPhysicalRoot is not null &&
             WindowsStoragePath.PathsOverlap(
                 providerPhysicalRoot,
                 targetPhysicalRoot)))
        {
            return Failure(
                StorageLocationErrorCode.InvalidPath,
                "源目录与目标目录不能相同或互相包含。");
        }

        string stagingRoot = GetStagingRoot(
            targetRoot,
            request.MigrationId);

        if (!WindowsStoragePath.TryGetProspectiveChildPath(
                targetParentIdentity,
                Path.GetFileName(stagingRoot),
                out string verifiedStagingRoot,
                out string stagingPhysicalRoot) ||
            !string.Equals(
                NormalizePath(verifiedStagingRoot),
                stagingRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            return Failure(
                StorageLocationErrorCode.TargetUnavailable,
                "无法安全确定迁移临时目录。");
        }

        if (!WindowsStoragePath.TryGetEntryExists(
                targetRoot,
                out bool targetExists) ||
            !WindowsStoragePath.TryGetEntryExists(
                stagingRoot,
                out bool stagingExists))
        {
            return Failure(
                StorageLocationErrorCode.TargetUnavailable,
                "无法安全检查目标目录状态。");
        }

        try
        {
            if (targetExists)
            {
                if (request.AdoptExistingTarget)
                {
                    ApplicationStorageMigrationResult adoption =
                        await ValidateExistingTargetAsync(
                            targetRoot,
                            targetPhysicalRoot,
                            cancellationToken).ConfigureAwait(false);

                    if (adoption.IsSuccess)
                    {
                        TryDeleteOwnedStagingRoot(
                            targetRoot,
                            request.MigrationId);
                    }

                    return adoption;
                }

                if (!IsOwnedRoot(
                        targetRoot,
                        request.MigrationId,
                        targetRoot,
                        targetPhysicalRoot,
                        out StorageDirectoryIdentity? completedIdentity) ||
                    completedIdentity is null ||
                    !WindowsStoragePath.PhysicalPathsEqual(
                        completedIdentity.PhysicalPath,
                        targetPhysicalRoot))
                {
                    return Failure(
                        StorageLocationErrorCode.TargetConflict,
                        "目标目录已经存在，应用不会合并或覆盖其中的数据。");
                }

                ApplicationStorageMigrationResult recovery =
                    await ValidateCompletedTargetAsync(
                        sourceProjectRoot,
                        sourceProviderPath,
                        targetRoot,
                        targetPhysicalRoot,
                        cancellationToken).ConfigureAwait(false);

                if (recovery.IsSuccess)
                {
                    TryDeleteOwnedStagingRoot(
                        targetRoot,
                        request.MigrationId);
                }

                return recovery;
            }

            if (request.AdoptExistingTarget)
            {
                return Failure(
                    StorageLocationErrorCode.TargetUnavailable,
                    "待继承的应用数据目录已不存在，应用不会猜测或创建空目录。");
            }

            if (stagingExists &&
                !TryDeleteOwnedStagingRoot(
                    targetRoot,
                    request.MigrationId))
            {
                return Failure(
                    StorageLocationErrorCode.TargetConflict,
                    "目标位置存在无法安全确认或清理的迁移临时目录。");
            }

            if (!WindowsStoragePath.TryGetEntryExists(
                    stagingRoot,
                    out stagingExists) ||
                stagingExists)
            {
                return Failure(
                    StorageLocationErrorCode.TargetUnavailable,
                    "迁移临时目录仍被占用。");
            }

            Dictionary<string, FileFingerprint> sourceFingerprint;

            try
            {
                sourceFingerprint = await BuildSourceFingerprintAsync(
                    sourceProjectRoot,
                    sourceProviderPath,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (IsStorageException(exception))
            {
                return Failure(
                    StorageLocationErrorCode.SourceUnavailable,
                    "无法读取当前存储位置中的全部数据。");
            }

            if (!WindowsStoragePath.TryCreateDirectoryExclusively(
                    stagingRoot,
                    out bool stagingAlreadyExists))
            {
                return Failure(
                    stagingAlreadyExists
                        ? StorageLocationErrorCode.TargetConflict
                        : StorageLocationErrorCode.TargetUnavailable,
                    stagingAlreadyExists
                        ? "迁移临时目录被其他对象占用。"
                        : "无法创建迁移临时目录。");
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    stagingRoot,
                    out StorageDirectoryIdentity? stagingIdentity) ||
                stagingIdentity is null ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    stagingIdentity.PhysicalPath,
                    stagingPhysicalRoot) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    targetParent,
                    out StorageDirectoryIdentity? parentAfterCreate) ||
                parentAfterCreate is null ||
                !targetParentIdentity.RefersToSameDirectory(
                    parentAfterCreate))
            {
                return Failure(
                    StorageLocationErrorCode.TargetUnavailable,
                    "创建迁移临时目录后目标父目录发生变化。");
            }

            try
            {
                await WriteManifestAsync(
                    stagingRoot,
                    request.MigrationId,
                    targetRoot,
                    targetPhysicalRoot,
                    stagingIdentity,
                    cancellationToken).ConfigureAwait(false);

                string targetProjectRoot = Path.Combine(
                    stagingRoot,
                    ProjectDirectoryName);
                string targetProvidersRoot = Path.Combine(
                    stagingRoot,
                    ProvidersDirectoryName);

                Directory.CreateDirectory(targetProjectRoot);
                Directory.CreateDirectory(targetProvidersRoot);

                await CopyDirectoryContentsAsync(
                    sourceProjectRoot,
                    targetProjectRoot,
                    cancellationToken).ConfigureAwait(false);

                if (sourceProviderPath is not null)
                {
                    await CopyOptionalFileAsync(
                        sourceProviderPath,
                        Path.Combine(
                            targetProvidersRoot,
                            ProviderSettingsFileName),
                        cancellationToken).ConfigureAwait(false);
                    await CopyOptionalFileAsync(
                        sourceProviderPath + BackupSuffix,
                        Path.Combine(
                            targetProvidersRoot,
                            ProviderSettingsFileName + BackupSuffix),
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (IsStorageException(exception))
            {
                TryDeleteOwnedStagingRoot(
                    targetRoot,
                    request.MigrationId);
                return Failure(
                    StorageLocationErrorCode.MigrationCopyFailed,
                    "无法完整复制应用数据。");
            }

            ApplicationStorageMigrationResult stagingValidation =
                await ValidateTargetAsync(
                    stagingRoot,
                    stagingPhysicalRoot,
                    sourceFingerprint,
                    cancellationToken).ConfigureAwait(false);

            if (!stagingValidation.IsSuccess)
            {
                TryDeleteOwnedStagingRoot(
                    targetRoot,
                    request.MigrationId);
                return stagingValidation;
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    targetParent,
                    out StorageDirectoryIdentity? parentBeforeMove) ||
                parentBeforeMove is null ||
                !targetParentIdentity.RefersToSameDirectory(
                    parentBeforeMove) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    sourceProjectRoot,
                    out StorageDirectoryIdentity? sourceBeforeMove) ||
                sourceBeforeMove is null ||
                !sourceProjectIdentity.RefersToSameDirectory(
                    sourceBeforeMove) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    stagingRoot,
                    out StorageDirectoryIdentity? stagingBeforeMove) ||
                stagingBeforeMove is null ||
                !stagingIdentity.RefersToSameDirectory(
                    stagingBeforeMove) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    stagingBeforeMove.PhysicalPath,
                    stagingPhysicalRoot) ||
                (providerDirectory is not null &&
                 (!WindowsStoragePath.TryResolveDirectoryPath(
                     providerDirectory,
                     out string providerPhysicalBeforeMove) ||
                  !WindowsStoragePath.PhysicalPathsEqual(
                      providerPhysicalRoot!,
                      providerPhysicalBeforeMove))) ||
                !WindowsStoragePath.TryGetEntryExists(
                    targetRoot,
                    out targetExists) ||
                targetExists)
            {
                TryDeleteOwnedStagingRoot(
                    targetRoot,
                    request.MigrationId);
                return Failure(
                    StorageLocationErrorCode.TargetUnavailable,
                    "启用新存储目录前源或目标位置发生变化。");
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                Directory.Move(stagingRoot, targetRoot);
            }
            catch (Exception exception) when (IsStorageException(exception))
            {
                TryDeleteOwnedStagingRoot(
                    targetRoot,
                    request.MigrationId);
                return Failure(
                    StorageLocationErrorCode.TargetUnavailable,
                    "无法原子启用新的存储目录。");
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    targetRoot,
                    out StorageDirectoryIdentity? completedTargetIdentity) ||
                completedTargetIdentity is null ||
                !stagingIdentity.RefersToSameDirectory(
                    completedTargetIdentity) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    completedTargetIdentity.PhysicalPath,
                    targetPhysicalRoot))
            {
                return Failure(
                    StorageLocationErrorCode.MigrationValidationFailed,
                    "迁移目录启用后物理身份校验失败。");
            }

            return await ValidateCompletedTargetAsync(
                sourceProjectRoot,
                sourceProviderPath,
                targetRoot,
                targetPhysicalRoot,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return Failure(
                StorageLocationErrorCode.TargetUnavailable,
                "迁移目标当前不可用。");
        }
    }

    internal static void CleanupOwnedArtifacts(
        string targetDataRootPath,
        string migrationId)
    {
        if (string.IsNullOrWhiteSpace(targetDataRootPath) ||
            !Guid.TryParseExact(migrationId, "N", out _))
        {
            return;
        }

        string targetRoot;

        try
        {
            targetRoot = NormalizePath(targetDataRootPath);
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return;
        }

        // A directory that has already been renamed to the final target
        // may have become active. Automatic cleanup is therefore limited
        // to the exact staging sibling derived inside the delete helper.
        TryDeleteOwnedStagingRoot(targetRoot, migrationId);
    }

    internal static bool PathsOverlap(string firstPath, string secondPath)
    {
        string first = NormalizePath(firstPath);
        string second = NormalizePath(secondPath);

        if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string firstWithSeparator = EnsureTrailingSeparator(first);
        string secondWithSeparator = EnsureTrailingSeparator(second);

        return firstWithSeparator.StartsWith(
                   secondWithSeparator,
                   StringComparison.OrdinalIgnoreCase) ||
               secondWithSeparator.StartsWith(
                   firstWithSeparator,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryNormalizeRequest(
        ApplicationStorageMigrationRequest request,
        out string sourceProjectRoot,
        out string? sourceProviderPath,
        out string targetRoot)
    {
        sourceProjectRoot = string.Empty;
        sourceProviderPath = null;
        targetRoot = string.Empty;

        if (!Guid.TryParseExact(request.MigrationId, "N", out _))
        {
            return false;
        }

        try
        {
            sourceProjectRoot = NormalizePath(
                request.SourceProjectRootPath);
            sourceProviderPath = string.IsNullOrWhiteSpace(
                request.SourceProviderSettingsPath)
                ? null
                : NormalizePath(request.SourceProviderSettingsPath);
            targetRoot = NormalizePath(request.TargetDataRootPath);
            return true;
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return false;
        }
    }

    private static async Task<ApplicationStorageMigrationResult>
        ValidateCompletedTargetAsync(
            string sourceProjectRoot,
            string? sourceProviderPath,
            string targetRoot,
            string expectedTargetPhysicalRoot,
            CancellationToken cancellationToken)
    {
        Dictionary<string, FileFingerprint> sourceFingerprint;

        try
        {
            sourceFingerprint = await BuildSourceFingerprintAsync(
                sourceProjectRoot,
                sourceProviderPath,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return Failure(
                StorageLocationErrorCode.SourceUnavailable,
                "无法读取当前存储位置中的全部数据。");
        }

        return await ValidateTargetAsync(
            targetRoot,
            expectedTargetPhysicalRoot,
            sourceFingerprint,
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<ApplicationStorageMigrationResult>
        ValidateExistingTargetAsync(
            string targetRoot,
            string expectedTargetPhysicalRoot,
            CancellationToken cancellationToken)
    {
        try
        {
            if (!IsCompatibleRoot(
                    targetRoot,
                    targetRoot,
                    expectedTargetPhysicalRoot,
                    out StorageDirectoryIdentity? targetIdentity) ||
                targetIdentity is null)
            {
                return Failure(
                    StorageLocationErrorCode.TargetConflict,
                    "目标目录不是可识别的 AIPromptManager 数据目录，应用不会合并或覆盖其中的数据。");
            }

            await ValidateExistingTargetContentsAsync(
                    targetRoot,
                    cancellationToken).ConfigureAwait(false);

            if (!IsCompatibleRoot(
                    targetRoot,
                    targetRoot,
                    expectedTargetPhysicalRoot,
                    out StorageDirectoryIdentity? finalTargetIdentity) ||
                finalTargetIdentity is null)
            {
                return Failure(
                    StorageLocationErrorCode.TargetConflict,
                    "目标目录在校验期间发生变化，应用不会合并或覆盖其中的数据。");
            }

            return new ApplicationStorageMigrationResult(
                IsSuccess: true,
                ErrorCode: null,
                Notice: "已识别现有应用数据目录，应用将在重启后继承其中的数据。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException)
        {
            return Failure(
                StorageLocationErrorCode.TargetConflict,
                "目标目录中的项目数据无法通过只读校验，应用不会合并或覆盖其中的数据。");
        }
        catch (InvalidDataException)
        {
            return Failure(
                StorageLocationErrorCode.TargetConflict,
                "目标目录的结构或清单无效，应用不会合并或覆盖其中的数据。");
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return Failure(
                StorageLocationErrorCode.TargetConflict,
                "目标目录中的供应商配置无法安全读取，应用不会合并或覆盖其中的数据。");
        }
    }

    private static async Task ValidateExistingTargetContentsAsync(
        string targetRoot,
        CancellationToken cancellationToken)
    {
        _ = await BuildTargetFingerprintAsync(
                targetRoot,
                cancellationToken).ConfigureAwait(false);

        string targetProjectRoot = Path.Combine(
            targetRoot,
            ProjectDirectoryName);
        ProjectJsonStore projectStore = ProjectJsonStore.Create(
            new ProjectStorageInfo(
                targetProjectRoot,
                ProjectStorageLocationKind.Custom,
                IsAvailable: true,
                Notice: null));

        await projectStore.ValidateReadOnlyAsync(cancellationToken)
            .ConfigureAwait(false);

        string providerPath = Path.Combine(
            targetRoot,
            ProvidersDirectoryName,
            ProviderSettingsFileName);
        ProviderStorageLoadResult providerValidation =
            await DpapiProviderSettingsStore.Create(providerPath)
                .ValidateReadOnlyAsync(cancellationToken)
                .ConfigureAwait(false);

        if (!providerValidation.IsSuccess)
        {
            throw new InvalidDataException(
                "The provider settings could not be read.");
        }
    }
    private static async Task<ApplicationStorageMigrationResult>
        ValidateTargetAsync(
            string targetRoot,
            string expectedTargetPhysicalRoot,
            IReadOnlyDictionary<string, FileFingerprint> sourceFingerprint,
            CancellationToken cancellationToken)
    {
        try
        {
            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    targetRoot,
                    out StorageDirectoryIdentity? targetIdentity) ||
                targetIdentity is null ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    targetIdentity.PhysicalPath,
                    expectedTargetPhysicalRoot))
            {
                return Failure(
                    StorageLocationErrorCode.MigrationValidationFailed,
                    "复制后的目录物理身份与预期位置不一致。");
            }

            Dictionary<string, FileFingerprint> targetFingerprint =
                await BuildTargetFingerprintAsync(
                    targetRoot,
                    cancellationToken).ConfigureAwait(false);

            if (!FingerprintsEqual(sourceFingerprint, targetFingerprint))
            {
                return Failure(
                    StorageLocationErrorCode.MigrationValidationFailed,
                    "复制后的文件与源数据不一致。");
            }

            string targetProjectRoot = Path.Combine(
                targetRoot,
                ProjectDirectoryName);
            ProjectJsonStore projectStore = ProjectJsonStore.Create(
                new ProjectStorageInfo(
                    targetProjectRoot,
                    ProjectStorageLocationKind.Custom,
                    IsAvailable: true,
                    Notice: null));

            await projectStore.ValidateReadOnlyAsync(cancellationToken)
                .ConfigureAwait(false);

            string providerPath = Path.Combine(
                targetRoot,
                ProvidersDirectoryName,
                ProviderSettingsFileName);
            ProviderStorageLoadResult providerValidation =
                await DpapiProviderSettingsStore.Create(providerPath)
                    .ValidateReadOnlyAsync(cancellationToken)
                    .ConfigureAwait(false);

            if (!providerValidation.IsSuccess)
            {
                return Failure(
                    StorageLocationErrorCode.MigrationValidationFailed,
                    "复制后的供应商配置无法由当前 Windows 用户解密或解析。");
            }

            return new ApplicationStorageMigrationResult(
                IsSuccess: true,
                ErrorCode: null,
                Notice: null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException)
        {
            return Failure(
                StorageLocationErrorCode.MigrationValidationFailed,
                "复制后的项目数据无法通过只读校验。");
        }
        catch (InvalidDataException)
        {
            return Failure(
                StorageLocationErrorCode.MigrationValidationFailed,
                "新的存储目录包含非预期数据。");
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return Failure(
                StorageLocationErrorCode.MigrationValidationFailed,
                "无法完成复制后校验。");
        }
    }

    private static async Task<Dictionary<string, FileFingerprint>>
        BuildSourceFingerprintAsync(
            string sourceProjectRoot,
            string? sourceProviderPath,
            CancellationToken cancellationToken)
    {
        Dictionary<string, FileFingerprint> result =
            new(StringComparer.OrdinalIgnoreCase);

        await AddDirectoryFingerprintsAsync(
            sourceProjectRoot,
            ProjectDirectoryName,
            result,
            cancellationToken).ConfigureAwait(false);

        if (sourceProviderPath is not null)
        {
            await AddOptionalFileFingerprintAsync(
                sourceProviderPath,
                $"{ProvidersDirectoryName}/{ProviderSettingsFileName}",
                result,
                cancellationToken).ConfigureAwait(false);
            await AddOptionalFileFingerprintAsync(
                sourceProviderPath + BackupSuffix,
                $"{ProvidersDirectoryName}/{ProviderSettingsFileName}{BackupSuffix}",
                result,
                cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<Dictionary<string, FileFingerprint>>
        BuildTargetFingerprintAsync(
            string targetRoot,
            CancellationToken cancellationToken)
    {
        EnsureNoUnexpectedTargetEntries(targetRoot);

        Dictionary<string, FileFingerprint> result =
            new(StringComparer.OrdinalIgnoreCase);
        string projectRoot = Path.Combine(
            targetRoot,
            ProjectDirectoryName);
        string providersRoot = Path.Combine(
            targetRoot,
            ProvidersDirectoryName);

        if (!Directory.Exists(projectRoot) ||
            !Directory.Exists(providersRoot))
        {
            throw new InvalidDataException(
                "The storage directory structure is incomplete.");
        }

        await AddDirectoryFingerprintsAsync(
            projectRoot,
            ProjectDirectoryName,
            result,
            cancellationToken).ConfigureAwait(false);
        await AddOptionalFileFingerprintAsync(
            Path.Combine(providersRoot, ProviderSettingsFileName),
            $"{ProvidersDirectoryName}/{ProviderSettingsFileName}",
            result,
            cancellationToken).ConfigureAwait(false);
        await AddOptionalFileFingerprintAsync(
            Path.Combine(
                providersRoot,
                ProviderSettingsFileName + BackupSuffix),
            $"{ProvidersDirectoryName}/{ProviderSettingsFileName}{BackupSuffix}",
            result,
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    private static void EnsureNoUnexpectedTargetEntries(
        string targetRoot)
    {
        if (IsReparsePoint(targetRoot))
        {
            throw new InvalidDataException(
                "The target storage root is a reparse point.");
        }

        foreach (string directory in
                 Directory.EnumerateDirectories(targetRoot))
        {
            if (IsReparsePoint(directory))
            {
                throw new InvalidDataException(
                    "The target storage contains a reparse point.");
            }

            string name = Path.GetFileName(directory);

            if (!string.Equals(
                    name,
                    ProjectDirectoryName,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                    name,
                    ProvidersDirectoryName,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The target storage contains an unexpected directory.");
            }
        }

        foreach (string file in Directory.EnumerateFiles(targetRoot))
        {
            if (IsReparsePoint(file) ||
                !string.Equals(
                    Path.GetFileName(file),
                    StorageManifestFileName,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The target storage contains an unexpected file.");
            }
        }

        string providersRoot = Path.Combine(
            targetRoot,
            ProvidersDirectoryName);

        if (!Directory.Exists(providersRoot))
        {
            return;
        }

        if (Directory.EnumerateDirectories(providersRoot).Any())
        {
            throw new InvalidDataException(
                "The provider storage contains an unexpected directory.");
        }

        foreach (string file in Directory.EnumerateFiles(providersRoot))
        {
            if (IsReparsePoint(file))
            {
                throw new InvalidDataException(
                    "The provider storage contains a reparse point.");
            }

            string name = Path.GetFileName(file);

            if (!string.Equals(
                    name,
                    ProviderSettingsFileName,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                    name,
                    ProviderSettingsFileName + BackupSuffix,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The provider storage contains an unexpected file.");
            }
        }
    }

    private static async Task AddDirectoryFingerprintsAsync(
        string rootPath,
        string keyPrefix,
        IDictionary<string, FileFingerprint> destination,
        CancellationToken cancellationToken)
    {
        Stack<string> pending = new();
        pending.Push(rootPath);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current = pending.Pop();

            if (IsReparsePoint(current))
            {
                throw new InvalidDataException(
                    "A storage directory is a reparse point.");
            }

            foreach (string directory in
                     Directory.EnumerateDirectories(current))
            {
                if (IsReparsePoint(directory))
                {
                    throw new InvalidDataException(
                        "A storage directory is a reparse point.");
                }

                pending.Push(directory);
            }

            foreach (string file in Directory.EnumerateFiles(current))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsReparsePoint(file))
                {
                    throw new InvalidDataException(
                        "A storage file is a reparse point.");
                }

                string relative = Path.GetRelativePath(rootPath, file)
                    .Replace('\\', '/');
                destination.Add(
                    $"{keyPrefix}/{relative}",
                    await ComputeFingerprintAsync(
                        file,
                        cancellationToken).ConfigureAwait(false));
            }
        }
    }

    private static async Task AddOptionalFileFingerprintAsync(
        string path,
        string key,
        IDictionary<string, FileFingerprint> destination,
        CancellationToken cancellationToken)
    {
        if (!FileExistsForRead(path))
        {
            return;
        }

        if (IsReparsePoint(path))
        {
            throw new InvalidDataException(
                "A storage file is a reparse point.");
        }

        destination.Add(
            key,
            await ComputeFingerprintAsync(path, cancellationToken)
                .ConfigureAwait(false));
    }

    private static bool FileExistsForRead(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw new IOException(
                    "A provider settings path is a directory.");
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static async Task<FileFingerprint> ComputeFingerprintAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken).ConfigureAwait(false);
        return new FileFingerprint(
            stream.Length,
            Convert.ToHexString(hash));
    }

    private static bool FingerprintsEqual(
        IReadOnlyDictionary<string, FileFingerprint> first,
        IReadOnlyDictionary<string, FileFingerprint> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        return first.All(pair =>
            second.TryGetValue(
                pair.Key,
                out FileFingerprint? other) &&
            pair.Value == other);
    }

    private static async Task CopyDirectoryContentsAsync(
        string sourceRoot,
        string destinationRoot,
        CancellationToken cancellationToken)
    {
        Stack<(string Source, string Destination)> pending = new();
        pending.Push((sourceRoot, destinationRoot));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string source, string destination) = pending.Pop();

            if (IsReparsePoint(source))
            {
                throw new IOException(
                    "Storage reparse points are not migrated.");
            }

            Directory.CreateDirectory(destination);

            foreach (string sourceDirectory in
                     Directory.EnumerateDirectories(source))
            {
                if (IsReparsePoint(sourceDirectory))
                {
                    throw new IOException(
                        "Storage reparse points are not migrated.");
                }

                pending.Push((
                    sourceDirectory,
                    Path.Combine(
                        destination,
                        Path.GetFileName(sourceDirectory))));
            }

            foreach (string sourceFile in
                     Directory.EnumerateFiles(source))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsReparsePoint(sourceFile))
                {
                    throw new IOException(
                        "Storage reparse points are not migrated.");
                }

                await CopyFileAsync(
                    sourceFile,
                    Path.Combine(
                        destination,
                        Path.GetFileName(sourceFile)),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task CopyOptionalFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        if (!FileExistsForRead(sourcePath))
        {
            return;
        }

        if (IsReparsePoint(sourcePath))
        {
            throw new IOException(
                "Storage reparse points are not migrated.");
        }

        await CopyFileAsync(
            sourcePath,
            destinationPath,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using FileStream source = new(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using FileStream destination = new(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.WriteThrough);

        await source.CopyToAsync(
            destination,
            81920,
            cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        destination.Flush(flushToDisk: true);
    }

    private static async Task WriteManifestAsync(
        string rootPath,
        string migrationId,
        string targetRoot,
        string targetPhysicalRoot,
        StorageDirectoryIdentity rootIdentity,
        CancellationToken cancellationToken)
    {
        ApplicationStorageManifest manifest = new(
            ManifestSchemaVersion,
            migrationId,
            targetRoot,
            targetPhysicalRoot,
            rootIdentity.VolumeSerialNumber,
            rootIdentity.FileIdLow,
            rootIdentity.FileIdHigh);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(
            manifest,
            ManifestJsonOptions);
        string path = Path.Combine(
            rootPath,
            StorageManifestFileName);

        await using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(json, cancellationToken)
            .ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stream.Flush(flushToDisk: true);
    }

    private static bool IsOwnedRoot(
        string rootPath,
        string migrationId,
        string expectedTargetRoot,
        string expectedTargetPhysicalRoot,
        out StorageDirectoryIdentity? rootIdentity)
    {
        if (!IsCompatibleRoot(
                rootPath,
                expectedTargetRoot,
                expectedTargetPhysicalRoot,
                out rootIdentity) ||
            rootIdentity is null)
        {
            return false;
        }

        try
        {
            string manifestPath = Path.Combine(
                rootPath,
                StorageManifestFileName);
            ApplicationStorageManifest? manifest =
                JsonSerializer.Deserialize<ApplicationStorageManifest>(
                    File.ReadAllBytes(manifestPath),
                    ManifestJsonOptions);
            return manifest is not null &&
                string.Equals(
                    manifest.MigrationId,
                    migrationId,
                    StringComparison.Ordinal);
        }
        catch (Exception exception) when (
            IsStorageException(exception) ||
            exception is JsonException)
        {
            rootIdentity = null;
            return false;
        }
    }

    private static bool IsCompatibleRoot(
        string rootPath,
        string expectedTargetRoot,
        string expectedTargetPhysicalRoot,
        out StorageDirectoryIdentity? rootIdentity)
    {
        rootIdentity = null;

        try
        {
            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    rootPath,
                    out StorageDirectoryIdentity? actualIdentity) ||
                actualIdentity is null)
            {
                return false;
            }

            string manifestPath = Path.Combine(
                rootPath,
                StorageManifestFileName);
            FileAttributes manifestAttributes =
                File.GetAttributes(manifestPath);

            if ((manifestAttributes & FileAttributes.Directory) != 0 ||
                (manifestAttributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            ApplicationStorageManifest? manifest =
                JsonSerializer.Deserialize<ApplicationStorageManifest>(
                    File.ReadAllBytes(manifestPath),
                    ManifestJsonOptions);

            if (manifest is null ||
                manifest.SchemaVersion != ManifestSchemaVersion ||
                !Guid.TryParseExact(manifest.MigrationId, "N", out _) ||
                !string.Equals(
                    NormalizePath(manifest.TargetDataRootPath),
                    NormalizePath(expectedTargetRoot),
                    StringComparison.OrdinalIgnoreCase) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    manifest.TargetPhysicalPath,
                    expectedTargetPhysicalRoot) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    actualIdentity.PhysicalPath,
                    expectedTargetPhysicalRoot) ||
                manifest.RootVolumeSerialNumber !=
                    actualIdentity.VolumeSerialNumber ||
                manifest.RootFileIdLow != actualIdentity.FileIdLow ||
                manifest.RootFileIdHigh != actualIdentity.FileIdHigh)
            {
                return false;
            }

            rootIdentity = actualIdentity;
            return true;
        }
        catch (Exception exception) when (
            IsStorageException(exception) ||
            exception is JsonException)
        {
            return false;
        }
    }
    private static bool TryDeleteOwnedStagingRoot(
        string targetRootPath,
        string migrationId)
    {
        try
        {
            string targetRoot = NormalizePath(targetRootPath);
            string? targetParent = Path.GetDirectoryName(targetRoot);

            if (string.IsNullOrWhiteSpace(targetParent) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    targetParent,
                    out StorageDirectoryIdentity? parentBefore) ||
                parentBefore is null ||
                !WindowsStoragePath.TryGetProspectiveChildPath(
                    parentBefore,
                    Path.GetFileName(targetRoot),
                    out string verifiedTargetRoot,
                    out string targetPhysicalRoot) ||
                !string.Equals(
                    NormalizePath(verifiedTargetRoot),
                    targetRoot,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string stagingRoot = GetStagingRoot(
                targetRoot,
                migrationId);

            if (!WindowsStoragePath.TryGetProspectiveChildPath(
                    parentBefore,
                    Path.GetFileName(stagingRoot),
                    out string verifiedStagingRoot,
                    out string stagingPhysicalRoot) ||
                !string.Equals(
                    NormalizePath(verifiedStagingRoot),
                    stagingRoot,
                    StringComparison.OrdinalIgnoreCase) ||
                WindowsStoragePath.PathsOverlap(
                    targetPhysicalRoot,
                    stagingPhysicalRoot) ||
                !WindowsStoragePath.TryGetEntryExists(
                    stagingRoot,
                    out bool stagingExists))
            {
                return false;
            }

            if (!stagingExists)
            {
                return true;
            }

            if (!IsOwnedRoot(
                    stagingRoot,
                    migrationId,
                    targetRoot,
                    targetPhysicalRoot,
                    out StorageDirectoryIdentity? stagingBefore) ||
                stagingBefore is null ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    stagingBefore.PhysicalPath,
                    stagingPhysicalRoot) ||
                ContainsReparsePoint(stagingRoot) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    targetParent,
                    out StorageDirectoryIdentity? parentAfter) ||
                parentAfter is null ||
                !parentBefore.RefersToSameDirectory(parentAfter) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    stagingRoot,
                    out StorageDirectoryIdentity? stagingAfter) ||
                stagingAfter is null ||
                !stagingBefore.RefersToSameDirectory(stagingAfter) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    stagingAfter.PhysicalPath,
                    stagingPhysicalRoot))
            {
                return false;
            }

            Directory.Delete(stagingRoot, recursive: true);
            return true;
        }
        catch (Exception exception) when (
            IsStorageException(exception) ||
            exception is JsonException)
        {
            return false;
        }
    }

    private static bool ContainsReparsePoint(string rootPath)
    {
        Stack<string> pending = new();
        pending.Push(rootPath);

        while (pending.Count > 0)
        {
            string current = pending.Pop();

            if (IsReparsePoint(current))
            {
                return true;
            }

            foreach (string entry in
                     Directory.EnumerateFileSystemEntries(current))
            {
                if (IsReparsePoint(entry))
                {
                    return true;
                }

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
            }
        }

        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) &
                FileAttributes.ReparsePoint) != 0;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "Path cannot be empty.",
                nameof(path));
        }

        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return Path.EndsInDirectorySeparator(path)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    private static string GetStagingRoot(
        string targetRoot,
        string migrationId)
    {
        return $"{targetRoot}.migration-{migrationId}";
    }

    private static bool IsPathException(Exception exception)
    {
        return exception is ArgumentException or
            NotSupportedException or
            PathTooLongException;
    }

    private static bool IsStorageException(Exception exception)
    {
        return exception is IOException or
            InvalidDataException or
            UnauthorizedAccessException or
            NotSupportedException or
            ArgumentException or
            CryptographicException;
    }

    private static ApplicationStorageMigrationResult Failure(
        StorageLocationErrorCode code,
        string notice)
    {
        return new ApplicationStorageMigrationResult(
            IsSuccess: false,
            ErrorCode: code,
            Notice: notice);
    }

    private sealed record FileFingerprint(
        long Length,
        string Sha256);

    private sealed record ApplicationStorageManifest(
        [property: JsonPropertyName("schemaVersion")]
        int SchemaVersion,
        [property: JsonPropertyName("migrationId")]
        string MigrationId,
        [property: JsonPropertyName("targetDataRootPath")]
        string TargetDataRootPath,
        [property: JsonPropertyName("targetPhysicalPath")]
        string TargetPhysicalPath,
        [property: JsonPropertyName("rootVolumeSerialNumber")]
        ulong RootVolumeSerialNumber,
        [property: JsonPropertyName("rootFileIdLow")]
        ulong RootFileIdLow,
        [property: JsonPropertyName("rootFileIdHigh")]
        ulong RootFileIdHigh);
}




