using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Projects;
using AIPromptManager.Projects.Storage;

namespace AIPromptManager.Workspaces;

public sealed class ReferenceImageDragExportService :
    IReferenceImageDragExportService
{
    private const string ProductDirectoryName = "AIPromptManager";
    private const string DragExportDirectoryName =
        "ReferenceImageDragExport";
    private const string MarkerFileName =
        ".aipromptmanager-reference-image-drag-lease.v1";
    private const string MarkerMagic =
        "AIPromptManager.ReferenceImageDragExportLease.v1";
    private static readonly TimeSpan CompletedRetention =
        TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SweepAge = TimeSpan.FromHours(24);

    private readonly ProjectJsonStore _store;
    private readonly string _tempRoot;
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly ConcurrentDictionary<Guid, LeaseRegistration> _leases =
        new();

    public ReferenceImageDragExportService()
        : this(ProjectJsonStore.Default, CreateDefaultTempRoot())
    {
    }

    public ReferenceImageDragExportService(
        PersistentProjectService projectService)
        : this(
            projectService?.Store ??
                throw new ArgumentNullException(nameof(projectService)),
            CreateDefaultTempRoot())
    {
    }

    internal ReferenceImageDragExportService(
        ProjectJsonStore store,
        string tempRoot)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _tempRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(tempRoot)
                ? throw new ArgumentException(
                    "临时目录不能为空。",
                    nameof(tempRoot))
                : tempRoot);

        SweepExpiredOwnedLeasesBestEffort(CancellationToken.None);
    }

    public async Task<ReferenceImageDragExportResult> PrepareAsync(
        PrepareReferenceImageDragExportCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ProjectId == Guid.Empty)
        {
            return Failure(
                ProjectWorkspaceErrorCode.InvalidProjectId,
                "项目标识无效。");
        }

        if (command.ReferenceAssetId == Guid.Empty)
        {
            return Failure(
                ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                "要拖出的参考图设定不存在。");
        }

        if (command.ReferenceImageId == Guid.Empty)
        {
            return Failure(
                ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                "要拖出的参考图不存在。");
        }

        SemaphoreSlim gate = _store.GetProjectGate(command.ProjectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                command.ProjectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return Failure(
                    ProjectWorkspaceErrorCode.ProjectNotFound,
                    "项目不存在或已被删除。");
            }

            ProjectWorkspaceDto workspace = _store.ToWorkspace(document);
            ReferenceAssetPromptDto? asset = workspace.ReferenceAssets
                .FirstOrDefault(value =>
                    value.Id == command.ReferenceAssetId);

            if (asset is null)
            {
                return Failure(
                    ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                    "要拖出的参考图设定不存在。");
            }

            ReferenceImageAttachmentDto? image = asset.ReferenceImages
                .FirstOrDefault(value =>
                    value.Id == command.ReferenceImageId);

            if (image is null)
            {
                return Failure(
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "要拖出的参考图不存在。");
            }

            return await CreateLeaseCopyAsync(
                image,
                _store.GetProjectDirectoryPath(command.ProjectId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException exception)
        {
            return Failure(
                exception.ErrorCode switch
                {
                    ProjectErrorCode.UnsupportedStorageVersion =>
                        ProjectWorkspaceErrorCode.UnsupportedStorageVersion,
                    ProjectErrorCode.StorageCorrupted =>
                        ProjectWorkspaceErrorCode.StorageCorrupted,
                    _ => ProjectWorkspaceErrorCode.StorageUnavailable
                },
                "无法安全读取项目参考图。");
        }
        finally
        {
            gate.Release();
        }
    }

    public Task CompleteAsync(
        Guid leaseId,
        ReferenceImageDragExportCompletionOutcome outcome,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (leaseId == Guid.Empty)
        {
            throw new ArgumentException("租约标识不能为空。", nameof(leaseId));
        }

        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        if (!_leases.TryGetValue(leaseId, out LeaseRegistration? lease) ||
            !lease.TryComplete(outcome))
        {
            return Task.CompletedTask;
        }

        if (outcome == ReferenceImageDragExportCompletionOutcome.Completed)
        {
            _ = DeleteCompletedLeaseAfterRetentionAsync(lease);
        }
        else
        {
            _leases.TryRemove(lease.LeaseId, out _);
            TryDeleteLeaseDirectory(
                lease.OwnerId,
                lease.LeaseId,
                lease.LeaseDirectory);
        }

        return Task.CompletedTask;
    }

    public Task SweepExpiredAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SweepExpiredOwnedLeasesBestEffort(cancellationToken);
        return Task.CompletedTask;
    }

    private async Task<ReferenceImageDragExportResult> CreateLeaseCopyAsync(
        ReferenceImageAttachmentDto image,
        string projectDirectory,
        CancellationToken cancellationToken)
    {
        Guid leaseId = Guid.NewGuid();
        string ownerDirectory = Path.Combine(
            _tempRoot,
            _ownerId.ToString("N"));
        string leaseDirectory = Path.Combine(
            ownerDirectory,
            leaseId.ToString("N"));
        string safeFileName;

        try
        {
            EnsureSafeOwnedDirectoryTree(
                ownerDirectory,
                leaseDirectory);
            safeFileName = CreateSafeOutputFileName(image);
            WriteOwnershipMarker(leaseDirectory, _ownerId, leaseId);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
            return Failure(
                ProjectWorkspaceErrorCode.StorageUnavailable,
                "无法创建安全的参考图拖出临时目录。");
        }

        string finalPath = Path.Combine(leaseDirectory, safeFileName);
        string partialPath = finalPath + ".partial";

        try
        {
            EnsureSafeProjectAttachmentPath(
                projectDirectory,
                image.LocalPath);
            FileAttributes sourceAttributes = File.GetAttributes(
                image.LocalPath);
            if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
            {
                return FailureAndDeleteLease(
                    _ownerId,
                    leaseId,
                    leaseDirectory,
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "参考图原文件不是可安全复制的普通文件。");
            }

            await using FileStream source = new(
                image.LocalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (source.Length != image.SizeBytes)
            {
                return FailureAndDeleteLease(
                    _ownerId,
                    leaseId,
                    leaseDirectory,
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "参考图原文件缺失或已发生变化，无法拖出。");
            }

            await using FileStream destination = new(
                partialPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan |
                    FileOptions.WriteThrough);
            byte[] buffer = new byte[64 * 1024];
            long copiedBytes = 0;

            while (true)
            {
                int read = await source.ReadAsync(
                    buffer.AsMemory(),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await destination.WriteAsync(
                    buffer.AsMemory(0, read),
                    cancellationToken).ConfigureAwait(false);
                copiedBytes += read;
            }

            if (copiedBytes != image.SizeBytes)
            {
                destination.Close();
                return FailureAndDeleteLease(
                    _ownerId,
                    leaseId,
                    leaseDirectory,
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "参考图原文件在复制期间发生变化，无法拖出。");
            }

            await destination.FlushAsync(cancellationToken)
                .ConfigureAwait(false);
            destination.Flush(flushToDisk: true);
            destination.Close();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partialPath, finalPath);

            LeaseRegistration registration = new(
                _ownerId,
                leaseId,
                leaseDirectory);
            if (!_leases.TryAdd(leaseId, registration))
            {
                return FailureAndDeleteLease(
                    _ownerId,
                    leaseId,
                    leaseDirectory,
                    ProjectWorkspaceErrorCode.StorageUnavailable,
                    "无法发布参考图拖出临时副本。");
            }

            return new ReferenceImageDragExportResult(
                true,
                new ReferenceImageDragExportLease(
                    leaseId,
                    finalPath,
                    safeFileName),
                null);
        }
        catch (OperationCanceledException)
        {
            TryDeleteLeaseDirectory(
                _ownerId,
                leaseId,
                leaseDirectory);
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is ObjectDisposedException)
        {
            return FailureAndDeleteLease(
                _ownerId,
                leaseId,
                leaseDirectory,
                File.Exists(image.LocalPath)
                    ? ProjectWorkspaceErrorCode.StorageUnavailable
                    : ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                File.Exists(image.LocalPath)
                    ? "无法创建参考图拖出临时副本。"
                    : "参考图原文件缺失或无法读取。");
        }
    }

    private async Task DeleteCompletedLeaseAfterRetentionAsync(
        LeaseRegistration lease)
    {
        await Task.Delay(CompletedRetention).ConfigureAwait(false);
        _leases.TryRemove(lease.LeaseId, out _);
        TryDeleteLeaseDirectory(
            lease.OwnerId,
            lease.LeaseId,
            lease.LeaseDirectory);
    }

    private void SweepExpiredOwnedLeasesBestEffort(
        CancellationToken cancellationToken)
    {
        try
        {
            if (!AreExistingAncestorsSafe(_tempRoot) ||
                !IsSafeExistingDirectory(_tempRoot))
            {
                return;
            }

            DateTimeOffset cutoff = DateTimeOffset.UtcNow - SweepAge;
            foreach (string ownerDirectory in Directory.EnumerateDirectories(
                _tempRoot,
                "*",
                SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!TryParseGuidDirectory(
                        _tempRoot,
                        ownerDirectory,
                        out Guid ownerId) ||
                    !IsSafeExistingDirectory(ownerDirectory))
                {
                    continue;
                }

                foreach (string leaseDirectory in
                    Directory.EnumerateDirectories(
                        ownerDirectory,
                        "*",
                        SearchOption.TopDirectoryOnly))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!TryParseGuidDirectory(
                            ownerDirectory,
                            leaseDirectory,
                            out Guid leaseId) ||
                        !TryValidateOwnedLeaseDirectory(
                            ownerId,
                            leaseId,
                            leaseDirectory,
                            out string markerPath))
                    {
                        continue;
                    }

                    DateTimeOffset markerTimestamp =
                        File.GetLastWriteTimeUtc(markerPath);
                    if (markerTimestamp > cutoff)
                    {
                        continue;
                    }

                    _leases.TryRemove(leaseId, out _);
                    TryDeleteLeaseDirectory(
                        ownerId,
                        leaseId,
                        leaseDirectory);
                }

                TryDeleteEmptyOwnerDirectory(ownerId, ownerDirectory);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
        }
    }

    private void EnsureSafeOwnedDirectoryTree(
        string ownerDirectory,
        string leaseDirectory)
    {
        string expectedRoot = CreateDefaultTempRoot();
        if (!string.Equals(
                _tempRoot,
                expectedRoot,
                StringComparison.OrdinalIgnoreCase) ||
            !IsDirectChild(_tempRoot, ownerDirectory, _ownerId.ToString("N")) ||
            !IsDirectChild(
                ownerDirectory,
                leaseDirectory,
                Path.GetFileName(leaseDirectory)))
        {
            throw new IOException("拖出临时目录越出预期根目录。");
        }

        EnsureNoExistingReparseAncestor(_tempRoot);
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(ownerDirectory);
        Directory.CreateDirectory(leaseDirectory);

        if (!IsSafeExistingDirectory(_tempRoot) ||
            !IsSafeExistingDirectory(ownerDirectory) ||
            !IsSafeExistingDirectory(leaseDirectory))
        {
            throw new IOException("拖出临时目录包含不安全的重解析点。");
        }
    }

    private static void WriteOwnershipMarker(
        string leaseDirectory,
        Guid ownerId,
        Guid leaseId)
    {
        string markerPath = Path.Combine(leaseDirectory, MarkerFileName);
        using FileStream marker = new(
            markerPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.WriteThrough);
        using StreamWriter writer = new(marker);
        writer.WriteLine(MarkerMagic);
        writer.WriteLine(ownerId.ToString("N"));
        writer.WriteLine(leaseId.ToString("N"));
        writer.Flush();
        marker.Flush(flushToDisk: true);
    }

    private void TryDeleteLeaseDirectory(
        Guid ownerId,
        Guid leaseId,
        string leaseDirectory)
    {
        try
        {
            if (!TryValidateOwnedLeaseDirectory(
                    ownerId,
                    leaseId,
                    leaseDirectory,
                    out _))
            {
                return;
            }

            foreach (string entry in Directory.EnumerateFileSystemEntries(
                leaseDirectory,
                "*",
                SearchOption.TopDirectoryOnly))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & (FileAttributes.Directory |
                    FileAttributes.ReparsePoint)) != 0)
                {
                    return;
                }
            }

            foreach (string file in Directory.EnumerateFiles(
                leaseDirectory,
                "*",
                SearchOption.TopDirectoryOnly))
            {
                File.Delete(file);
            }

            Directory.Delete(leaseDirectory, recursive: false);
            TryDeleteEmptyOwnerDirectory(
                ownerId,
                Path.GetDirectoryName(leaseDirectory) ?? string.Empty);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
        }
    }

    private void TryDeleteEmptyOwnerDirectory(
        Guid ownerId,
        string ownerDirectory)
    {
        try
        {
            if (!TryParseGuidDirectory(
                    _tempRoot,
                    ownerDirectory,
                    out Guid parsedOwnerId) ||
                parsedOwnerId != ownerId ||
                !IsSafeExistingDirectory(ownerDirectory) ||
                Directory.EnumerateFileSystemEntries(ownerDirectory).Any())
            {
                return;
            }

            Directory.Delete(ownerDirectory, recursive: false);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
        }
    }

    private bool TryValidateOwnedLeaseDirectory(
        Guid ownerId,
        Guid leaseId,
        string leaseDirectory,
        out string markerPath)
    {
        markerPath = string.Empty;
        string ownerDirectory = Path.Combine(
            _tempRoot,
            ownerId.ToString("N"));

        try
        {
            if (!IsDirectChild(
                    _tempRoot,
                    ownerDirectory,
                    ownerId.ToString("N")) ||
                !IsDirectChild(
                    ownerDirectory,
                    leaseDirectory,
                    leaseId.ToString("N")) ||
                !AreExistingAncestorsSafe(_tempRoot) ||
                !IsSafeExistingDirectory(_tempRoot) ||
                !IsSafeExistingDirectory(ownerDirectory) ||
                !IsSafeExistingDirectory(leaseDirectory))
            {
                return false;
            }

            markerPath = Path.Combine(leaseDirectory, MarkerFileName);
            FileAttributes markerAttributes = File.GetAttributes(markerPath);
            if ((markerAttributes & (FileAttributes.Directory |
                FileAttributes.ReparsePoint)) != 0)
            {
                markerPath = string.Empty;
                return false;
            }

            string[] marker = File.ReadAllLines(markerPath);
            return marker.Length == 3 &&
                string.Equals(marker[0], MarkerMagic, StringComparison.Ordinal) &&
                string.Equals(
                    marker[1],
                    ownerId.ToString("N"),
                    StringComparison.Ordinal) &&
                string.Equals(
                    marker[2],
                    leaseId.ToString("N"),
                    StringComparison.Ordinal);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
            markerPath = string.Empty;
            return false;
        }
    }

    private static bool TryParseGuidDirectory(
        string parentDirectory,
        string candidateDirectory,
        out Guid id)
    {
        id = Guid.Empty;
        string name = Path.GetFileName(candidateDirectory);
        return Guid.TryParseExact(name, "N", out id) &&
            IsDirectChild(parentDirectory, candidateDirectory, name);
    }

    private static bool IsDirectChild(
        string parentDirectory,
        string candidatePath,
        string expectedName)
    {
        string parent = Path.GetFullPath(parentDirectory).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(candidatePath).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string expected = Path.Combine(parent, expectedName);
        return string.Equals(
            candidate,
            expected,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeExistingDirectory(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.Directory) != 0 &&
                (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void EnsureNoExistingReparseAncestor(string path)
    {
        DirectoryInfo? current = new(Path.GetFullPath(path));
        while (current is not null)
        {
            if (current.Exists &&
                (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException(
                    "拖出临时目录祖先包含重解析点。");
            }

            current = current.Parent;
        }
    }

    private static bool AreExistingAncestorsSafe(string path)
    {
        try
        {
            EnsureNoExistingReparseAncestor(path);
            return true;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void EnsureSafeProjectAttachmentPath(
        string projectDirectory,
        string attachmentPath)
    {
        string project = Path.GetFullPath(projectDirectory).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string attachment = Path.GetFullPath(attachmentPath);
        string prefix = project + Path.DirectorySeparatorChar;

        if (!attachment.StartsWith(
                prefix,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("参考图附件越出项目目录。");
        }

        DirectoryInfo? current = new FileInfo(attachment).Directory;
        while (current is not null)
        {
            string currentPath = current.FullName.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (current.Exists &&
                (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("参考图附件目录包含重解析点。");
            }

            if (string.Equals(
                    currentPath,
                    project,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            current = current.Parent;
        }

        throw new IOException("参考图附件无法归属到项目目录。");
    }

    private static string CreateSafeOutputFileName(
        ReferenceImageAttachmentDto image)
    {
        string extension = Path.GetExtension(image.LocalPath)
            .ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg"))
        {
            throw new IOException("参考图附件扩展名无效。");
        }

        string stem = Path.GetFileNameWithoutExtension(image.FileName);
        HashSet<char> invalid = Path.GetInvalidFileNameChars().ToHashSet();
        char[] safeCharacters = stem
            .Select(value => char.IsControl(value) ||
                invalid.Contains(value) ? '-' : value)
            .ToArray();
        string safeStem = new string(safeCharacters)
            .Trim()
            .TrimEnd('.', ' ');
        if (safeStem.Length > 80)
        {
            safeStem = safeStem[..80].TrimEnd('.', ' ');
        }

        if (string.IsNullOrWhiteSpace(safeStem))
        {
            safeStem = "reference-image";
        }

        return $"{safeStem}-{image.Id.ToString("N")[..8]}{extension}";
    }

    private static string CreateDefaultTempRoot()
    {
        return Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            ProductDirectoryName,
            DragExportDirectoryName));
    }

    private ReferenceImageDragExportResult FailureAndDeleteLease(
        Guid ownerId,
        Guid leaseId,
        string leaseDirectory,
        ProjectWorkspaceErrorCode code,
        string message)
    {
        TryDeleteLeaseDirectory(ownerId, leaseId, leaseDirectory);
        return Failure(code, message);
    }

    private static ReferenceImageDragExportResult Failure(
        ProjectWorkspaceErrorCode code,
        string message)
    {
        return new ReferenceImageDragExportResult(
            false,
            null,
            new ProjectWorkspaceError(code, null, message));
    }

    private sealed class LeaseRegistration
    {
        private int _completionState;

        public LeaseRegistration(
            Guid ownerId,
            Guid leaseId,
            string leaseDirectory)
        {
            OwnerId = ownerId;
            LeaseId = leaseId;
            LeaseDirectory = leaseDirectory;
        }

        public Guid OwnerId { get; }

        public Guid LeaseId { get; }

        public string LeaseDirectory { get; }

        public bool TryComplete(
            ReferenceImageDragExportCompletionOutcome outcome)
        {
            int state = outcome ==
                ReferenceImageDragExportCompletionOutcome.Completed ? 1 : 2;
            return Interlocked.CompareExchange(
                ref _completionState,
                state,
                comparand: 0) == 0;
        }
    }
}
