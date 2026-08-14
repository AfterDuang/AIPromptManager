using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Storage;

public enum ApplicationStorageState
{
    Ready,
    PendingRestart,
    MigrationFailed,
    Unavailable
}

public sealed record ApplicationStorageSnapshot(
    string ActiveDataRootPath,
    string ProjectRootPath,
    string ProviderSettingsPath,
    string? PendingDataRootPath,
    ApplicationStorageState State,
    bool IsCustomLocation,
    bool RestartRequired,
    string? Notice);

public sealed record ChangeStorageLocationCommand(
    string? SelectedParentPath);

public enum StorageLocationErrorCode
{
    InvalidPath,
    SameLocation,
    TargetConflict,
    TargetUnavailable,
    SourceUnavailable,
    MigrationCopyFailed,
    MigrationValidationFailed,
    BootstrapWriteFailed
}

public sealed record StorageLocationError(
    StorageLocationErrorCode Code);

public sealed record StorageLocationResult<T>(
    bool IsSuccess,
    T? Value,
    StorageLocationError? Error)
    where T : class;

public interface IApplicationStorageService
{
    Task<ApplicationStorageSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default);

    Task<StorageLocationResult<ApplicationStorageSnapshot>>
        StageLocationChangeAsync(
            ChangeStorageLocationCommand command,
            CancellationToken cancellationToken = default);
}
