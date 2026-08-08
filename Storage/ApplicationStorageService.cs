using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Projects;
using AIPromptManager.Projects.Storage;
using AIPromptManager.Providers.Storage;

namespace AIPromptManager.Storage;

internal sealed class ApplicationStorageService :
    IApplicationStorageService,
    IDisposable
{
    private const int BootstrapSchemaVersion = 1;
    private const string ApplicationDirectoryName = "AIPromptManager";
    private const string BootstrapFileName =
        "storage-bootstrap.v1.json";
    private const string BackupSuffix = ".bak";
    private const string CrossProcessLockSuffix = ".lock";
    private const string InstanceLockFileName =
        "application.instance.lock";
    private const int CrossProcessLockWaitMilliseconds = 15000;

    private static readonly JsonSerializerOptions BootstrapJsonOptions =
        CreateBootstrapJsonOptions();

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _bootstrapPath;
    private readonly ProjectStorageInfo _defaultProjectStorage;
    private readonly string? _defaultProviderSettingsPath;

    private FileStream? _applicationInstanceLease;
    private bool _isDisposed;
    private ApplicationStorageBootstrapDocument? _bootstrap;
    private ProjectStorageInfo _currentProjectStorage;
    private string? _currentProviderSettingsPath;
    private ApplicationStorageSnapshot _snapshot;

    private ApplicationStorageService(
        string bootstrapPath,
        ProjectStorageInfo defaultProjectStorage,
        string? defaultProviderSettingsPath,
        FileStream? applicationInstanceLease = null)
    {
        _bootstrapPath = bootstrapPath;
        _defaultProjectStorage = defaultProjectStorage;
        _defaultProviderSettingsPath = NormalizeOptionalPath(
            defaultProviderSettingsPath);
        _applicationInstanceLease = applicationInstanceLease;
        _currentProjectStorage = defaultProjectStorage;
        _currentProviderSettingsPath = _defaultProviderSettingsPath;
        _snapshot = CreateSnapshot(
            activeDataRootPath: null,
            currentProjectStorage: defaultProjectStorage,
            currentProviderSettingsPath: _defaultProviderSettingsPath,
            pendingDataRootPath: null,
            state: IsLegacyStorageAvailable(
                defaultProjectStorage,
                _defaultProviderSettingsPath)
                ? ApplicationStorageState.Ready
                : ApplicationStorageState.Unavailable,
            isCustomLocation: false,
            restartRequired: false,
            notice: defaultProjectStorage.Notice);
    }

    internal static async Task<ApplicationStorageService> InitializeAsync(
        CancellationToken cancellationToken = default)
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            ApplicationStorageService unavailable =
                CreateUnleasedUnavailableService(
                    bootstrapPath: string.Empty,
                    "无法确定应用数据切换信息的本地存储目录。");
            return unavailable;
        }

        string bootstrapPath;

        try
        {
            bootstrapPath = NormalizePath(
                Path.Combine(
                    localAppData,
                    ApplicationDirectoryName,
                    BootstrapFileName));
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return CreateUnleasedUnavailableService(
                bootstrapPath: string.Empty,
                "应用数据切换信息路径无效。");
        }

        FileStream? instanceLease =
            TryAcquireApplicationInstanceLease(
                bootstrapPath,
                out string? instanceLeaseNotice);

        if (instanceLease is null)
        {
            return CreateUnleasedUnavailableService(
                bootstrapPath,
                instanceLeaseNotice);
        }

        ProjectStorageInfo defaultProjectStorage;
        string? defaultProviderSettingsPath;

        try
        {
            defaultProjectStorage =
                ProjectStorageRootResolver.Resolve();
            defaultProviderSettingsPath =
                DpapiProviderSettingsStore.CreateDefault().Path;
        }
        catch (Exception exception) when (
            IsStorageException(exception))
        {
            ApplicationStorageService unavailable = new(
                bootstrapPath,
                new ProjectStorageInfo(
                    RootPath: string.Empty,
                    ProjectStorageLocationKind.Unavailable,
                    IsAvailable: false,
                    Notice:
                        "无法解析默认项目或供应商配置存储位置。"),
                defaultProviderSettingsPath: null,
                instanceLease);
            unavailable.SetUnavailableWithoutFallback(
                "无法解析默认项目或供应商配置存储位置。");
            return unavailable;
        }

        return await InitializeAsyncCore(
            bootstrapPath,
            defaultProjectStorage,
            defaultProviderSettingsPath,
            instanceLease,
            cancellationToken).ConfigureAwait(false);
    }

    internal static Task<ApplicationStorageService> InitializeAsync(
        string bootstrapPath,
        ProjectStorageInfo defaultProjectStorage,
        string? defaultProviderSettingsPath,
        CancellationToken cancellationToken)
    {
        return InitializeAsyncCore(
            bootstrapPath,
            defaultProjectStorage,
            defaultProviderSettingsPath,
            preAcquiredInstanceLease: null,
            cancellationToken);
    }

    private static async Task<ApplicationStorageService>
        InitializeAsyncCore(
            string bootstrapPath,
            ProjectStorageInfo defaultProjectStorage,
            string? defaultProviderSettingsPath,
            FileStream? preAcquiredInstanceLease,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(defaultProjectStorage);

        string normalizedBootstrapPath;

        try
        {
            if (string.IsNullOrWhiteSpace(bootstrapPath) ||
                !Path.IsPathFullyQualified(bootstrapPath))
            {
                throw new ArgumentException(
                    "Bootstrap path must be fully qualified.",
                    nameof(bootstrapPath));
            }

            normalizedBootstrapPath = NormalizePath(bootstrapPath);
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            preAcquiredInstanceLease?.Dispose();
            ApplicationStorageService unavailable = new(
                bootstrapPath: string.Empty,
                defaultProjectStorage,
                defaultProviderSettingsPath);
            unavailable.SetUnavailableWithoutFallback(
                "应用数据切换信息路径无效。");
            return unavailable;
        }

        ApplicationStorageService service = new(
            normalizedBootstrapPath,
            defaultProjectStorage,
            defaultProviderSettingsPath,
            preAcquiredInstanceLease);

        try
        {
            await service.InitializeCoreAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            service.Dispose();
            throw;
        }
        catch (Exception)
        {
            service.SetUnavailableWithoutFallback(
                "初始化应用数据存储时发生未预期错误。");
        }

        return service;
    }

    private static ApplicationStorageService
        CreateUnleasedUnavailableService(
            string bootstrapPath,
            string? notice)
    {
        string message = string.IsNullOrWhiteSpace(notice)
            ? "应用数据存储不可用。"
            : notice;
        ApplicationStorageService unavailable = new(
            bootstrapPath,
            new ProjectStorageInfo(
                RootPath: string.Empty,
                ProjectStorageLocationKind.Unavailable,
                IsAvailable: false,
                Notice: message),
            defaultProviderSettingsPath: null);
        unavailable.SetUnavailableWithoutFallback(message);
        return unavailable;
    }

    internal bool OwnsApplicationInstanceLease =>
        _applicationInstanceLease is not null;

    internal ProjectJsonStore CreateProjectStore()
    {
        return ProjectJsonStore.Create(_currentProjectStorage);
    }

    internal DpapiProviderSettingsStore CreateProviderSettingsStore()
    {
        return DpapiProviderSettingsStore.Create(
            _currentProviderSettingsPath);
    }

    public async Task<ApplicationStorageSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return _snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StorageLocationResult<ApplicationStorageSnapshot>>
        StageLocationChangeAsync(
            ChangeStorageLocationCommand command,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_bootstrap is null ||
                !_currentProjectStorage.IsAvailable ||
                string.IsNullOrWhiteSpace(
                    _currentProviderSettingsPath))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SourceUnavailable);
            }

            await using FileStream? mutationLease =
                await AcquireCrossProcessLeaseAsync(
                    cancellationToken).ConfigureAwait(false);

            if (mutationLease is null)
            {
                return ResultFailure(
                    StorageLocationErrorCode.BootstrapWriteFailed);
            }

            BootstrapLoadResult authoritativeLoad =
                await LoadBootstrapAsync(
                    cancellationToken).ConfigureAwait(false);

            if (!authoritativeLoad.IsSuccess ||
                authoritativeLoad.Document is null ||
                !TryValidateBootstrap(
                    authoritativeLoad.Document,
                    out _) ||
                !BootstrapDocumentsEqual(
                    _bootstrap,
                    authoritativeLoad.Document))
            {
                return ResultFailure(
                    StorageLocationErrorCode.BootstrapWriteFailed);
            }

            _bootstrap = authoritativeLoad.Document;

            string selectedParent;
            string targetRoot;

            try
            {
                if (string.IsNullOrWhiteSpace(
                        command.SelectedParentPath) ||
                    !Path.IsPathFullyQualified(
                        command.SelectedParentPath))
                {
                    return ResultFailure(
                        StorageLocationErrorCode.InvalidPath);
                }

                selectedParent = NormalizePath(
                    command.SelectedParentPath);
                targetRoot = NormalizePath(
                    Path.Combine(
                        selectedParent,
                        ApplicationDirectoryName));
            }
            catch (Exception exception) when (IsPathException(exception))
            {
                return ResultFailure(
                    StorageLocationErrorCode.InvalidPath);
            }

            string? activeRoot = NormalizeOptionalPath(
                _bootstrap.ActiveDataRootPath);
            string? pendingRoot = NormalizeOptionalPath(
                _bootstrap.PendingDataRootPath);

            if ((activeRoot is not null &&
                 PathsEqual(activeRoot, targetRoot)) ||
                (pendingRoot is not null &&
                 PathsEqual(pendingRoot, targetRoot)))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SameLocation);
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    selectedParent,
                    out StorageDirectoryIdentity? parentBeforeProbe) ||
                parentBeforeProbe is null ||
                !WindowsStoragePath.TryGetProspectiveChildPath(
                    parentBeforeProbe,
                    ApplicationDirectoryName,
                    out string verifiedTargetRoot,
                    out string targetPhysicalRoot) ||
                !PathsEqual(targetRoot, verifiedTargetRoot))
            {
                return ResultFailure(
                    StorageLocationErrorCode.TargetUnavailable);
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    _currentProjectStorage.RootPath,
                    out StorageDirectoryIdentity? projectBeforeProbe) ||
                projectBeforeProbe is null)
            {
                return ResultFailure(
                    StorageLocationErrorCode.SourceUnavailable);
            }

            string? providerDirectory = Path.GetDirectoryName(
                _currentProviderSettingsPath);

            if (string.IsNullOrWhiteSpace(providerDirectory) ||
                !WindowsStoragePath.TryResolveDirectoryPath(
                    providerDirectory,
                    out string providerPhysicalRoot))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SourceUnavailable);
            }

            StorageDirectoryIdentity? activeBeforeProbe = null;

            if (activeRoot is not null &&
                (!WindowsStoragePath.TryResolveExistingDirectory(
                    activeRoot,
                    out activeBeforeProbe) ||
                 activeBeforeProbe is null))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SourceUnavailable);
            }

            if (WindowsStoragePath.PathsOverlap(
                    projectBeforeProbe.PhysicalPath,
                    targetPhysicalRoot) ||
                WindowsStoragePath.PathsOverlap(
                    providerPhysicalRoot,
                    targetPhysicalRoot) ||
                (activeBeforeProbe is not null &&
                 WindowsStoragePath.PathsOverlap(
                     activeBeforeProbe.PhysicalPath,
                     targetPhysicalRoot)))
            {
                return ResultFailure(
                    StorageLocationErrorCode.InvalidPath);
            }

            if (pendingRoot is not null &&
                WindowsStoragePath.TryResolveDirectoryPath(
                    pendingRoot,
                    out string pendingPhysicalRoot) &&
                WindowsStoragePath.PhysicalPathsEqual(
                    pendingPhysicalRoot,
                    targetPhysicalRoot))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SameLocation);
            }

            if (!WindowsStoragePath.TryGetEntryExists(
                    targetRoot,
                    out bool targetExists))
            {
                return ResultFailure(
                    StorageLocationErrorCode.TargetUnavailable);
            }

            try
            {
                if (!ProjectStorageRootResolver.TryProbe(
                        selectedParent))
                {
                    return ResultFailure(
                        StorageLocationErrorCode.TargetUnavailable);
                }
            }
            catch (Exception exception) when (IsStorageException(exception))
            {
                return ResultFailure(
                    StorageLocationErrorCode.TargetUnavailable);
            }

            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    selectedParent,
                    out StorageDirectoryIdentity? parentAfterProbe) ||
                parentAfterProbe is null ||
                !parentBeforeProbe.RefersToSameDirectory(
                    parentAfterProbe) ||
                !WindowsStoragePath.TryGetProspectiveChildPath(
                    parentAfterProbe,
                    ApplicationDirectoryName,
                    out verifiedTargetRoot,
                    out string verifiedTargetPhysicalRoot) ||
                !PathsEqual(targetRoot, verifiedTargetRoot) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    targetPhysicalRoot,
                    verifiedTargetPhysicalRoot) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    _currentProjectStorage.RootPath,
                    out StorageDirectoryIdentity? projectAfterProbe) ||
                projectAfterProbe is null ||
                !projectBeforeProbe.RefersToSameDirectory(
                    projectAfterProbe) ||
                !WindowsStoragePath.TryResolveDirectoryPath(
                    providerDirectory,
                    out string providerPhysicalAfterProbe) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    providerPhysicalRoot,
                    providerPhysicalAfterProbe))
            {
                return ResultFailure(
                    StorageLocationErrorCode.TargetUnavailable);
            }

            if (activeBeforeProbe is not null &&
                (!WindowsStoragePath.TryResolveExistingDirectory(
                    activeRoot!,
                    out StorageDirectoryIdentity? activeAfterProbe) ||
                 activeAfterProbe is null ||
                 !activeBeforeProbe.RefersToSameDirectory(
                     activeAfterProbe)))
            {
                return ResultFailure(
                    StorageLocationErrorCode.SourceUnavailable);
            }

            if (WindowsStoragePath.PathsOverlap(
                    projectAfterProbe.PhysicalPath,
                    verifiedTargetPhysicalRoot) ||
                WindowsStoragePath.PathsOverlap(
                    providerPhysicalAfterProbe,
                    verifiedTargetPhysicalRoot) ||
                (activeBeforeProbe is not null &&
                 WindowsStoragePath.PathsOverlap(
                     activeBeforeProbe.PhysicalPath,
                     verifiedTargetPhysicalRoot)))
            {
                return ResultFailure(
                    StorageLocationErrorCode.InvalidPath);
            }

            if (!WindowsStoragePath.TryGetEntryExists(
                    targetRoot,
                    out targetExists))
            {
                return ResultFailure(
                    StorageLocationErrorCode.TargetUnavailable);
            }

            bool adoptExistingTarget = false;

            if (targetExists)
            {
                ApplicationStorageMigrationResult existingTargetValidation =
                    await ApplicationStorageMigration.ValidateExistingTargetAsync(
                        targetRoot,
                        verifiedTargetPhysicalRoot,
                        cancellationToken).ConfigureAwait(false);

                if (!existingTargetValidation.IsSuccess)
                {
                    return ResultFailure(
                        existingTargetValidation.ErrorCode ??
                        StorageLocationErrorCode.TargetConflict);
                }

                adoptExistingTarget = true;
            }

            cancellationToken.ThrowIfCancellationRequested();

            string migrationId = Guid.NewGuid().ToString("N");
            string? previousPendingRoot =
                _bootstrap.PendingDataRootPath;
            string? previousMigrationId =
                _bootstrap.MigrationId;
            ApplicationStorageBootstrapDocument staged =
                new()
                {
                    SchemaVersion = BootstrapSchemaVersion,
                    ActiveDataRootPath =
                        _bootstrap.ActiveDataRootPath,
                    PendingDataRootPath = targetRoot,
                    PendingDataRootReuseExisting = adoptExistingTarget,
                    MigrationId = migrationId,
                    LastErrorCode = null
                };

            if (!await TryWriteBootstrapAsync(
                    staged,
                    cancellationToken).ConfigureAwait(false))
            {
                return ResultFailure(
                    StorageLocationErrorCode.BootstrapWriteFailed);
            }

            _bootstrap = staged;
            _snapshot = CreateSnapshot(
                activeDataRootPath:
                    staged.ActiveDataRootPath,
                currentProjectStorage:
                    _currentProjectStorage,
                currentProviderSettingsPath:
                    _currentProviderSettingsPath,
                pendingDataRootPath:
                    staged.PendingDataRootPath,
                state:
                    ApplicationStorageState.PendingRestart,
                isCustomLocation:
                    !string.IsNullOrWhiteSpace(
                        staged.ActiveDataRootPath),
                restartRequired: true,
                notice:
                    adoptExistingTarget
                        ? "已识别现有应用数据目录。应用将在下次启动时继承其中的数据；旧目录不会自动删除。"
                        : "已记录新的存储位置。应用将在下次启动时复制并校验现有数据；旧目录不会自动删除。");

            if (!string.IsNullOrWhiteSpace(previousPendingRoot) &&
                !string.IsNullOrWhiteSpace(previousMigrationId) &&
                !PathsEqual(previousPendingRoot, targetRoot))
            {
                ApplicationStorageMigration.CleanupOwnedArtifacts(
                    previousPendingRoot,
                    previousMigrationId);
            }

            return new StorageLocationResult<ApplicationStorageSnapshot>(
                IsSuccess: true,
                Value: _snapshot,
                Error: null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task InitializeCoreAsync(
        CancellationToken cancellationToken)
    {
        if (_applicationInstanceLease is null)
        {
            _applicationInstanceLease =
                TryAcquireApplicationInstanceLease(
                    _bootstrapPath,
                    out string? instanceLeaseNotice);

            if (_applicationInstanceLease is null)
            {
                SetUnavailableWithoutFallback(instanceLeaseNotice);
                return;
            }
        }

        await using FileStream? initializationLease =
            await AcquireCrossProcessLeaseAsync(
                cancellationToken).ConfigureAwait(false);

        if (initializationLease is null)
        {
            SetUnavailableWithoutFallback(
                "无法取得应用数据切换信息的独占访问权。");
            return;
        }

        BootstrapLoadResult loadResult = await LoadBootstrapAsync(
            cancellationToken).ConfigureAwait(false);

        if (!loadResult.IsSuccess)
        {
            SetUnavailableWithoutFallback(loadResult.Notice);
            return;
        }

        _bootstrap = loadResult.Document!;

        if (!TryValidateBootstrap(_bootstrap, out string? validationNotice))
        {
            _bootstrap = null;
            SetUnavailableWithoutFallback(validationNotice);
            return;
        }

        ConfigureCurrentStorageFromActiveRoot(
            _bootstrap.ActiveDataRootPath);

        if (_snapshot.State == ApplicationStorageState.Unavailable)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(
                _bootstrap.PendingDataRootPath))
        {
            return;
        }

        await ExecutePendingMigrationAsync(
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecutePendingMigrationAsync(
        CancellationToken cancellationToken)
    {
        ApplicationStorageBootstrapDocument current = _bootstrap!;
        string pendingRoot = NormalizePath(
            current.PendingDataRootPath!);
        string migrationId = current.MigrationId!;

        ApplicationStorageMigrationResult migration =
            await ApplicationStorageMigration.ExecuteOrRecoverAsync(
                new ApplicationStorageMigrationRequest(
                    _currentProjectStorage.RootPath,
                    _currentProviderSettingsPath,
                    pendingRoot,
                    migrationId,
                    current.PendingDataRootReuseExisting),
                cancellationToken).ConfigureAwait(false);

        if (!migration.IsSuccess)
        {
            StorageLocationErrorCode errorCode =
                migration.ErrorCode ??
                StorageLocationErrorCode.MigrationValidationFailed;
            ApplicationStorageBootstrapDocument failed =
                current with
                {
                    LastErrorCode = errorCode
                };

            bool failureRecorded =
                await TryWriteBootstrapAsync(
                    failed,
                    cancellationToken).ConfigureAwait(false);
            ApplicationStorageBootstrapDocument effective = failed;

            if (!failureRecorded)
            {
                BootstrapLoadResult authoritativeLoad =
                    await LoadBootstrapAsync(
                        cancellationToken).ConfigureAwait(false);

                if (!authoritativeLoad.IsSuccess ||
                    authoritativeLoad.Document is null ||
                    !TryValidateBootstrap(
                        authoritativeLoad.Document,
                        out _) ||
                    !BootstrapDocumentsReferToSameMigration(
                        current,
                        authoritativeLoad.Document))
                {
                    _bootstrap = null;
                    SetUnavailableWithoutFallback(
                        "存储迁移未完成，且无法安全确认待迁移状态；应用不会猜测或回退存储位置。");
                    return;
                }

                effective = authoritativeLoad.Document;
            }

            _bootstrap = effective;
            _snapshot = CreateSnapshot(
                activeDataRootPath:
                    effective.ActiveDataRootPath,
                currentProjectStorage:
                    _currentProjectStorage,
                currentProviderSettingsPath:
                    _currentProviderSettingsPath,
                pendingDataRootPath:
                    effective.PendingDataRootPath,
                state:
                    ApplicationStorageState.MigrationFailed,
                isCustomLocation:
                    !string.IsNullOrWhiteSpace(
                        effective.ActiveDataRootPath),
                restartRequired: true,
                notice:
                    migration.Notice ??
                    "存储迁移未完成。当前进程继续使用原位置，下次启动会重试。");
            return;
        }

        ApplicationStorageBootstrapDocument committed =
            new()
            {
                SchemaVersion = BootstrapSchemaVersion,
                ActiveDataRootPath = pendingRoot,
                PendingDataRootPath = null,
                PendingDataRootReuseExisting = false,
                MigrationId = null,
                LastErrorCode = null
            };

        if (!await TryWriteBootstrapAsync(
                committed,
                cancellationToken).ConfigureAwait(false))
        {
            ApplicationStorageMigration.CleanupOwnedArtifacts(
                pendingRoot,
                migrationId);
            _snapshot = CreateSnapshot(
                activeDataRootPath:
                    current.ActiveDataRootPath,
                currentProjectStorage:
                    _currentProjectStorage,
                currentProviderSettingsPath:
                    _currentProviderSettingsPath,
                pendingDataRootPath:
                    current.PendingDataRootPath,
                state:
                    ApplicationStorageState.MigrationFailed,
                isCustomLocation:
                    !string.IsNullOrWhiteSpace(
                        current.ActiveDataRootPath),
                restartRequired: true,
                notice:
                    "数据副本已通过校验，但无法提交存储切换信息；当前进程继续使用原位置，下次启动会重试。");
            return;
        }

        _bootstrap = committed;
        ConfigureCurrentStorageFromActiveRoot(
            committed.ActiveDataRootPath);
    }

    private void ConfigureCurrentStorageFromActiveRoot(
        string? activeDataRootPath)
    {
        if (string.IsNullOrWhiteSpace(activeDataRootPath))
        {
            _currentProjectStorage = _defaultProjectStorage;
            _currentProviderSettingsPath =
                _defaultProviderSettingsPath;
            bool legacyAvailable = IsLegacyStorageAvailable(
                _currentProjectStorage,
                _currentProviderSettingsPath);
            _snapshot = CreateSnapshot(
                activeDataRootPath: null,
                currentProjectStorage:
                    _currentProjectStorage,
                currentProviderSettingsPath:
                    _currentProviderSettingsPath,
                pendingDataRootPath:
                    _bootstrap?.PendingDataRootPath,
                state: legacyAvailable
                    ? ApplicationStorageState.Ready
                    : ApplicationStorageState.Unavailable,
                isCustomLocation: false,
                restartRequired: false,
                notice: legacyAvailable
                    ? _currentProjectStorage.Notice
                    : "默认项目目录或供应商配置路径不可用。");
            return;
        }

        string activeRoot;

        try
        {
            activeRoot = NormalizePath(activeDataRootPath);
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            SetUnavailableForCustomRoot(
                activeDataRootPath,
                "自定义应用数据目录路径无效。");
            return;
        }

        string projectRoot = Path.Combine(
            activeRoot,
            ApplicationStorageMigration.ProjectDirectoryName);
        string providersRoot = Path.Combine(
            activeRoot,
            ApplicationStorageMigration.ProvidersDirectoryName);
        string providerPath = Path.Combine(
            providersRoot,
            ApplicationStorageMigration.ProviderSettingsFileName);
        bool available = TryValidateAndProbeCustomRoot(
            activeRoot,
            projectRoot,
            providersRoot);

        _currentProjectStorage = new ProjectStorageInfo(
            projectRoot,
            available
                ? ProjectStorageLocationKind.Custom
                : ProjectStorageLocationKind.Unavailable,
            IsAvailable: available,
            Notice: available
                ? null
                : "自定义项目存储目录当前不可用。");
        _currentProviderSettingsPath = providerPath;
        _snapshot = CreateSnapshot(
            activeDataRootPath: activeRoot,
            currentProjectStorage: _currentProjectStorage,
            currentProviderSettingsPath:
                _currentProviderSettingsPath,
            pendingDataRootPath:
                _bootstrap?.PendingDataRootPath,
            state: available
                ? ApplicationStorageState.Ready
                : ApplicationStorageState.Unavailable,
            isCustomLocation: true,
            restartRequired: false,
            notice: available
                ? "项目与供应商配置正在使用自定义统一目录。"
                : "自定义应用数据目录当前不可访问或不可写；应用不会回退到默认目录。");
    }

    private static bool TryValidateAndProbeCustomRoot(
        string activeRoot,
        string projectRoot,
        string providersRoot)
    {
        try
        {
            if (!WindowsStoragePath.TryResolveExistingDirectory(
                    activeRoot,
                    out StorageDirectoryIdentity? activeBefore) ||
                activeBefore is null ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    projectRoot,
                    out StorageDirectoryIdentity? projectBefore) ||
                projectBefore is null ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    providersRoot,
                    out StorageDirectoryIdentity? providersBefore) ||
                providersBefore is null ||
                !WindowsStoragePath.TryGetProspectiveChildPath(
                    activeBefore,
                    ApplicationStorageMigration.ProjectDirectoryName,
                    out string expectedProjectRoot,
                    out string expectedProjectPhysical) ||
                !WindowsStoragePath.TryGetProspectiveChildPath(
                    activeBefore,
                    ApplicationStorageMigration.ProvidersDirectoryName,
                    out string expectedProvidersRoot,
                    out string expectedProvidersPhysical) ||
                !PathsEqual(projectRoot, expectedProjectRoot) ||
                !PathsEqual(providersRoot, expectedProvidersRoot) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    projectBefore.PhysicalPath,
                    expectedProjectPhysical) ||
                !WindowsStoragePath.PhysicalPathsEqual(
                    providersBefore.PhysicalPath,
                    expectedProvidersPhysical) ||
                !ProjectStorageRootResolver.TryProbe(projectRoot) ||
                !ProjectStorageRootResolver.TryProbe(providersRoot) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    activeRoot,
                    out StorageDirectoryIdentity? activeAfter) ||
                activeAfter is null ||
                !activeBefore.RefersToSameDirectory(activeAfter) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    projectRoot,
                    out StorageDirectoryIdentity? projectAfter) ||
                projectAfter is null ||
                !projectBefore.RefersToSameDirectory(projectAfter) ||
                !WindowsStoragePath.TryResolveExistingDirectory(
                    providersRoot,
                    out StorageDirectoryIdentity? providersAfter) ||
                providersAfter is null ||
                !providersBefore.RefersToSameDirectory(providersAfter))
            {
                return false;
            }

            return true;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return false;
        }
    }

    private void SetUnavailableForCustomRoot(
        string activeDataRootPath,
        string notice)
    {
        string activeRoot = activeDataRootPath;
        string projectRoot;

        try
        {
            activeRoot = NormalizePath(activeDataRootPath);
            projectRoot = Path.Combine(
                activeRoot,
                ApplicationStorageMigration.ProjectDirectoryName);
        }
        catch (Exception)
        {
            projectRoot = string.Empty;
        }

        _currentProjectStorage = new ProjectStorageInfo(
            projectRoot,
            ProjectStorageLocationKind.Unavailable,
            IsAvailable: false,
            Notice: notice);
        _currentProviderSettingsPath =
            string.IsNullOrWhiteSpace(activeRoot)
                ? null
                : Path.Combine(
                    activeRoot,
                    ApplicationStorageMigration.ProvidersDirectoryName,
                    ApplicationStorageMigration.ProviderSettingsFileName);
        _snapshot = CreateSnapshot(
            activeDataRootPath: activeRoot,
            currentProjectStorage: _currentProjectStorage,
            currentProviderSettingsPath:
                _currentProviderSettingsPath,
            pendingDataRootPath:
                _bootstrap?.PendingDataRootPath,
            state: ApplicationStorageState.Unavailable,
            isCustomLocation: true,
            restartRequired: false,
            notice);
    }

    private void SetUnavailableWithoutFallback(string? notice)
    {
        string message = string.IsNullOrWhiteSpace(notice)
            ? "应用数据存储状态不可用。"
            : notice;

        _currentProjectStorage = new ProjectStorageInfo(
            RootPath: string.Empty,
            ProjectStorageLocationKind.Unavailable,
            IsAvailable: false,
            Notice: message);
        _currentProviderSettingsPath = null;
        _snapshot = CreateSnapshot(
            activeDataRootPath: null,
            currentProjectStorage: _currentProjectStorage,
            currentProviderSettingsPath: null,
            pendingDataRootPath: null,
            state: ApplicationStorageState.Unavailable,
            isCustomLocation: false,
            restartRequired: false,
            notice: message);
    }

    private async Task<BootstrapLoadResult> LoadBootstrapAsync(
        CancellationToken cancellationToken)
    {
        BootstrapFileAttempt primary = await TryReadBootstrapFileAsync(
            _bootstrapPath,
            cancellationToken).ConfigureAwait(false);

        if (primary.Status == BootstrapFileStatus.Success)
        {
            return BootstrapLoadResult.Success(primary.Document!);
        }

        if (primary.Status == BootstrapFileStatus.Unavailable)
        {
            return BootstrapLoadResult.Failure(
                "无法读取应用数据切换信息主文件。");
        }

        BootstrapFileAttempt backup = await TryReadBootstrapFileAsync(
            _bootstrapPath + BackupSuffix,
            cancellationToken).ConfigureAwait(false);

        if (backup.Status == BootstrapFileStatus.Success)
        {
            if (!string.IsNullOrWhiteSpace(
                    backup.Document!.PendingDataRootPath))
            {
                return BootstrapLoadResult.Failure(
                    "应用数据切换信息主文件不可用，而备份仍处于待迁移状态；无法安全判断切换是否已经提交。");
            }

            return BootstrapLoadResult.Success(backup.Document);
        }

        if (primary.Status == BootstrapFileStatus.Missing &&
            backup.Status == BootstrapFileStatus.Missing)
        {
            return BootstrapLoadResult.Success(
                ApplicationStorageBootstrapDocument.CreateDefault());
        }

        if (backup.Status == BootstrapFileStatus.Unavailable)
        {
            return BootstrapLoadResult.Failure(
                "无法读取应用数据切换信息主文件或备份。");
        }

        return BootstrapLoadResult.Failure(
            "应用数据切换信息主文件与备份均已损坏或版本不受支持；应用不会猜测存储位置。");
    }

    private static async Task<BootstrapFileAttempt>
        TryReadBootstrapFileAsync(
            string path,
            CancellationToken cancellationToken)
    {
        try
        {
            byte[] json = await File.ReadAllBytesAsync(
                path,
                cancellationToken).ConfigureAwait(false);
            ApplicationStorageBootstrapDocument? document =
                JsonSerializer.Deserialize<
                    ApplicationStorageBootstrapDocument>(
                        json,
                        BootstrapJsonOptions);

            if (document is null ||
                document.SchemaVersion != BootstrapSchemaVersion)
            {
                return BootstrapFileAttempt.Corrupted();
            }

            return BootstrapFileAttempt.Success(document);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            return BootstrapFileAttempt.Missing();
        }
        catch (DirectoryNotFoundException)
        {
            return BootstrapFileAttempt.Missing();
        }
        catch (JsonException)
        {
            return BootstrapFileAttempt.Corrupted();
        }
        catch (NotSupportedException)
        {
            return BootstrapFileAttempt.Corrupted();
        }
        catch (IOException)
        {
            return BootstrapFileAttempt.Unavailable();
        }
        catch (UnauthorizedAccessException)
        {
            return BootstrapFileAttempt.Unavailable();
        }
        catch (ArgumentException)
        {
            return BootstrapFileAttempt.Unavailable();
        }
    }

    private static FileStream?
        TryAcquireApplicationInstanceLease(
            string bootstrapPath,
            out string? notice)
    {
        notice = null;
        string? directoryPath = Path.GetDirectoryName(bootstrapPath);

        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            notice =
                "无法确定应用单实例数据租约的固定控制目录。";
            return null;
        }

        try
        {
            Directory.CreateDirectory(directoryPath);
            return new FileStream(
                Path.Combine(directoryPath, InstanceLockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
        }
        catch (IOException exception) when (
            IsSharingViolation(exception))
        {
            notice =
                "应用已在另一个窗口中运行；当前实例不会访问项目或供应商数据。";
            return null;
        }
        catch (Exception exception) when (
            IsStorageException(exception))
        {
            notice =
                "无法取得应用数据的进程生命周期独占租约；当前实例不会访问任何存储目录。";
            return null;
        }
    }

    private async Task<FileStream?> AcquireCrossProcessLeaseAsync(
        CancellationToken cancellationToken)
    {
        string? directoryPath = Path.GetDirectoryName(_bootstrapPath);

        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(directoryPath);
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return null;
        }

        string lockPath = _bootstrapPath + CrossProcessLockSuffix;
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(
            CrossProcessLockWaitMilliseconds);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException)
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    return null;
                }

                await Task.Delay(
                    millisecondsDelay: 75,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsStorageException(exception))
            {
                return null;
            }
        }
    }

    private static bool BootstrapDocumentsReferToSameMigration(
        ApplicationStorageBootstrapDocument first,
        ApplicationStorageBootstrapDocument second)
    {
        return first.SchemaVersion == second.SchemaVersion &&
            OptionalPathsEqual(
                first.ActiveDataRootPath,
                second.ActiveDataRootPath) &&
            OptionalPathsEqual(
                first.PendingDataRootPath,
                second.PendingDataRootPath) &&
            string.Equals(
                first.MigrationId,
                second.MigrationId,
                StringComparison.Ordinal) &&
            first.PendingDataRootReuseExisting ==
                second.PendingDataRootReuseExisting;
    }


    private static bool BootstrapDocumentsEqual(
        ApplicationStorageBootstrapDocument first,
        ApplicationStorageBootstrapDocument second)
    {
        return first.SchemaVersion == second.SchemaVersion &&
            OptionalPathsEqual(
                first.ActiveDataRootPath,
                second.ActiveDataRootPath) &&
            OptionalPathsEqual(
                first.PendingDataRootPath,
                second.PendingDataRootPath) &&
            string.Equals(
                first.MigrationId,
                second.MigrationId,
                StringComparison.Ordinal) &&
            first.PendingDataRootReuseExisting ==
                second.PendingDataRootReuseExisting &&
            first.LastErrorCode == second.LastErrorCode;
    }

    private static bool OptionalPathsEqual(
        string? first,
        string? second)
    {
        if (string.IsNullOrWhiteSpace(first) ||
            string.IsNullOrWhiteSpace(second))
        {
            return string.IsNullOrWhiteSpace(first) &&
                string.IsNullOrWhiteSpace(second);
        }

        return string.Equals(
            NormalizePath(first),
            NormalizePath(second),
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> TryWriteBootstrapAsync(
        ApplicationStorageBootstrapDocument document,
        CancellationToken cancellationToken)
    {
        string? directoryPath = Path.GetDirectoryName(_bootstrapPath);

        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        string? temporaryPath = null;

        try
        {
            Directory.CreateDirectory(directoryPath);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                document,
                BootstrapJsonOptions);
            temporaryPath = Path.Combine(
                directoryPath,
                $"{BootstrapFileName}.{Guid.NewGuid():N}.tmp");

            await using (FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(
                    json,
                    cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_bootstrapPath))
            {
                File.Replace(
                    temporaryPath,
                    _bootstrapPath,
                    _bootstrapPath + BackupSuffix,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, _bootstrapPath);
            }

            temporaryPath = null;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteFile(temporaryPath);
            }
        }
    }

    private static bool TryValidateBootstrap(
        ApplicationStorageBootstrapDocument document,
        out string? notice)
    {
        notice = null;

        if (document.SchemaVersion != BootstrapSchemaVersion)
        {
            notice = "应用数据切换信息版本不受支持。";
            return false;
        }

        string? activeRoot;
        string? pendingRoot;

        try
        {
            activeRoot = ValidateOptionalQualifiedPath(
                document.ActiveDataRootPath);
            pendingRoot = ValidateOptionalQualifiedPath(
                document.PendingDataRootPath);
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            notice = "应用数据切换信息中包含无效路径。";
            return false;
        }

        bool hasPending = pendingRoot is not null;
        if (!hasPending && document.PendingDataRootReuseExisting)
        {
            notice = "应用数据切换信息中的继承标记不完整。";
            return false;
        }

        bool hasMigrationId =
            !string.IsNullOrWhiteSpace(document.MigrationId);

        if (hasPending != hasMigrationId ||
            (hasMigrationId &&
             !Guid.TryParseExact(document.MigrationId, "N", out _)))
        {
            notice = "应用数据切换信息中的待迁移状态不完整。";
            return false;
        }

        if (activeRoot is not null &&
            pendingRoot is not null &&
            ApplicationStorageMigration.PathsOverlap(
                activeRoot,
                pendingRoot))
        {
            notice = "当前目录与待迁移目录不能相同或互相包含。";
            return false;
        }

        document.ActiveDataRootPath = activeRoot;
        document.PendingDataRootPath = pendingRoot;
        return true;
    }

    private static string? ValidateOptionalQualifiedPath(
        string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException(
                "Storage paths must be fully qualified.",
                nameof(path));
        }

        return NormalizePath(path);
    }

    private StorageLocationResult<ApplicationStorageSnapshot>
        ResultFailure(StorageLocationErrorCode code)
    {
        return new StorageLocationResult<ApplicationStorageSnapshot>(
            IsSuccess: false,
            Value: _snapshot,
            Error: new StorageLocationError(code));
    }

    private static ApplicationStorageSnapshot CreateSnapshot(
        string? activeDataRootPath,
        ProjectStorageInfo currentProjectStorage,
        string? currentProviderSettingsPath,
        string? pendingDataRootPath,
        ApplicationStorageState state,
        bool isCustomLocation,
        bool restartRequired,
        string? notice)
    {
        return new ApplicationStorageSnapshot(
            ActiveDataRootPath:
                activeDataRootPath ?? string.Empty,
            ProjectRootPath:
                currentProjectStorage.RootPath,
            ProviderSettingsPath:
                currentProviderSettingsPath ?? string.Empty,
            PendingDataRootPath:
                pendingDataRootPath,
            State: state,
            IsCustomLocation: isCustomLocation,
            RestartRequired: restartRequired,
            Notice: notice);
    }

    private static bool IsLegacyStorageAvailable(
        ProjectStorageInfo projectStorage,
        string? providerSettingsPath)
    {
        return projectStorage.IsAvailable &&
            !string.IsNullOrWhiteSpace(providerSettingsPath);
    }

    private static bool PathsEqual(string first, string second)
    {
        return string.Equals(
            NormalizePath(first),
            NormalizePath(second),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return NormalizePath(path);
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return null;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) &
                FileAttributes.ReparsePoint) != 0;
    }

    private static bool IsPathException(Exception exception)
    {
        return exception is ArgumentException or
            NotSupportedException or
            PathTooLongException;
    }

    private static bool IsSharingViolation(IOException exception)
    {
        int nativeCode = exception.HResult & 0xFFFF;
        return nativeCode is 32 or 33;
    }

    private static bool IsStorageException(Exception exception)
    {
        return exception is IOException or
            UnauthorizedAccessException or
            NotSupportedException or
            ArgumentException;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _applicationInstanceLease?.Dispose();
        _applicationInstanceLease = null;
        _gate.Dispose();
    }

    private static JsonSerializerOptions CreateBootstrapJsonOptions()
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed record ApplicationStorageBootstrapDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("activeDataRootPath")]
        public string? ActiveDataRootPath { get; set; }

        [JsonPropertyName("pendingDataRootPath")]
        public string? PendingDataRootPath { get; set; }

        [JsonPropertyName("pendingDataRootReuseExisting")]
        public bool PendingDataRootReuseExisting { get; set; }

        [JsonPropertyName("migrationId")]
        public string? MigrationId { get; set; }

        [JsonPropertyName("lastErrorCode")]
        public StorageLocationErrorCode? LastErrorCode { get; set; }

        public static ApplicationStorageBootstrapDocument CreateDefault()
        {
            return new ApplicationStorageBootstrapDocument
            {
                SchemaVersion = BootstrapSchemaVersion
            };
        }
    }

    private enum BootstrapFileStatus
    {
        Success,
        Missing,
        Unavailable,
        Corrupted
    }

    private sealed record BootstrapFileAttempt(
        BootstrapFileStatus Status,
        ApplicationStorageBootstrapDocument? Document)
    {
        public static BootstrapFileAttempt Success(
            ApplicationStorageBootstrapDocument document)
        {
            return new BootstrapFileAttempt(
                BootstrapFileStatus.Success,
                document);
        }

        public static BootstrapFileAttempt Missing()
        {
            return new BootstrapFileAttempt(
                BootstrapFileStatus.Missing,
                null);
        }

        public static BootstrapFileAttempt Unavailable()
        {
            return new BootstrapFileAttempt(
                BootstrapFileStatus.Unavailable,
                null);
        }

        public static BootstrapFileAttempt Corrupted()
        {
            return new BootstrapFileAttempt(
                BootstrapFileStatus.Corrupted,
                null);
        }
    }

    private sealed record BootstrapLoadResult(
        bool IsSuccess,
        ApplicationStorageBootstrapDocument? Document,
        string? Notice)
    {
        public static BootstrapLoadResult Success(
            ApplicationStorageBootstrapDocument document)
        {
            return new BootstrapLoadResult(
                IsSuccess: true,
                Document: document,
                Notice: null);
        }

        public static BootstrapLoadResult Failure(string notice)
        {
            return new BootstrapLoadResult(
                IsSuccess: false,
                Document: null,
                Notice: notice);
        }
    }
}






