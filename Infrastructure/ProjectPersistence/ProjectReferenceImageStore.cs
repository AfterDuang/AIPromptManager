using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal sealed record ReferenceImageImportResult(
    bool IsSuccess,
    IReadOnlyList<ReferenceImageAttachmentDto> Images,
    ReferenceImageImportSummary Summary,
    ProjectWorkspaceError? Error)
{
    public static ReferenceImageImportResult Success(
        IReadOnlyList<ReferenceImageAttachmentDto> images,
        ReferenceImageImportSummary summary) =>
        new(true, images, summary, null);

    public static ReferenceImageImportResult Failure(
        int sourceCount,
        ProjectWorkspaceErrorCode code,
        string message) =>
        new(
            false,
            Array.Empty<ReferenceImageAttachmentDto>(),
            new ReferenceImageImportSummary(sourceCount, 0, 0),
            new ProjectWorkspaceError(code, null, message));
}

internal sealed class ProjectReferenceImageStore
{
    private readonly ProjectJsonStore _store;

    internal ProjectReferenceImageStore(ProjectJsonStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    internal async Task<ReferenceImageImportResult> ImportAsync(
        Guid projectId,
        Guid referenceAssetId,
        IReadOnlyList<ReferenceImageAttachmentDto> existingImages,
        IReadOnlyList<IReferenceImageImportSource> sources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(existingImages);
        ArgumentNullException.ThrowIfNull(sources);

        List<StagedSourceImage> staged = [];
        List<ReferenceImageAttachmentDto> committed = [];
        int duplicateCount = 0;
        string projectDirectory;
        string destinationDirectory;

        try
        {
            projectDirectory = _store.GetProjectDirectoryPath(projectId);
            destinationDirectory = Path.Combine(
                _store.GetReferencesDirectoryPath(projectId),
                referenceAssetId.ToString("N"));
            Directory.CreateDirectory(destinationDirectory);

            HashSet<string> knownHashes =
                await ReadExistingHashesAsync(
                    existingImages,
                    cancellationToken).ConfigureAwait(false);

            foreach (IReferenceImageImportSource source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StagedSourceImage stagedImage = await StageSourceAsync(
                    source,
                    referenceAssetId,
                    projectDirectory,
                    destinationDirectory,
                    cancellationToken).ConfigureAwait(false);

                if (!knownHashes.Add(stagedImage.Sha256))
                {
                    duplicateCount++;
                    TryDelete(stagedImage.TemporaryPath);
                    continue;
                }

                staged.Add(stagedImage);
            }

            if (existingImages.Count + staged.Count >
                ReferenceImageRules.MaxImagesPerAsset)
            {
                DeleteStagedBestEffort(staged);
                return ReferenceImageImportResult.Failure(
                    sources.Count,
                    ProjectWorkspaceErrorCode.ReferenceImageLimitExceeded,
                    "每张参考图设定最多保留 8 张参考图。");
            }

            foreach (StagedSourceImage image in staged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(image.TemporaryPath, image.FinalPath);
                committed.Add(new ReferenceImageAttachmentDto(
                    image.ImageId,
                    image.FileName,
                    image.FinalPath,
                    image.SizeBytes));
            }

            ReferenceImageImportSummary summary = new(
                sources.Count,
                committed.Count,
                duplicateCount);
            return ReferenceImageImportResult.Success(
                Array.AsReadOnly(committed.ToArray()),
                summary);
        }
        catch (OperationCanceledException)
        {
            DeleteStagedBestEffort(staged);
            DeleteReferenceImagesBestEffort(
                projectId,
                referenceAssetId,
                committed);
            throw;
        }
        catch (ReferenceImageImportException exception)
        {
            DeleteStagedBestEffort(staged);
            DeleteReferenceImagesBestEffort(
                projectId,
                referenceAssetId,
                committed);
            return ReferenceImageImportResult.Failure(
                sources.Count,
                exception.Code,
                exception.Message);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            DeleteStagedBestEffort(staged);
            DeleteReferenceImagesBestEffort(
                projectId,
                referenceAssetId,
                committed);
            return ReferenceImageImportResult.Failure(
                sources.Count,
                ProjectWorkspaceErrorCode.StorageUnavailable,
                "无法把参考图安全复制到项目目录。");
        }
    }

    internal void DeleteReferenceImagesBestEffort(
        Guid projectId,
        Guid referenceAssetId,
        IEnumerable<ReferenceImageAttachmentDto> images)
    {
        foreach (ReferenceImageAttachmentDto image in images)
        {
            try
            {
                string relativePath =
                    ProjectJsonStore.CreateReferenceImageRelativePath(
                        referenceAssetId,
                        image.Id,
                        Path.GetExtension(image.LocalPath));
                string path = Path.Combine(
                    _store.GetProjectDirectoryPath(projectId),
                    relativePath);
                File.Delete(path);
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ProjectStorageException)
            {
            }
        }
    }

    internal void DeleteReferencesDirectoryBestEffort(Guid projectId)
    {
        try
        {
            string projectDirectory = Path.GetFullPath(
                _store.GetProjectDirectoryPath(projectId));
            string referencesDirectory = Path.GetFullPath(
                _store.GetReferencesDirectoryPath(projectId));
            string expected = Path.Combine(
                projectDirectory,
                "references");

            if (!string.Equals(
                    referencesDirectory,
                    expected,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Directory.Delete(referencesDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private static async Task<HashSet<string>> ReadExistingHashesAsync(
        IReadOnlyList<ReferenceImageAttachmentDto> existingImages,
        CancellationToken cancellationToken)
    {
        HashSet<string> hashes = new(StringComparer.Ordinal);

        foreach (ReferenceImageAttachmentDto image in existingImages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await using FileStream source = new(
                    image.LocalPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                if (source.Length != image.SizeBytes)
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                        "已有参考图原文件缺失或已发生变化，无法执行去重。");
                }

                using IncrementalHash hash =
                    IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[64 * 1024];
                long totalBytes = 0;

                while (true)
                {
                    int read = await source.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken).ConfigureAwait(false);

                    if (read == 0)
                    {
                        break;
                    }

                    totalBytes += read;
                    hash.AppendData(buffer, 0, read);
                }

                if (totalBytes != image.SizeBytes)
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                        "已有参考图原文件在读取期间发生变化，无法执行去重。");
                }

                hashes.Add(Convert.ToHexString(hash.GetHashAndReset()));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ReferenceImageImportException)
            {
                throw;
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ObjectDisposedException)
            {
                throw new ReferenceImageImportException(
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "已有参考图原文件缺失或无法读取，无法执行去重。",
                    exception);
            }
        }

        return hashes;
    }

    private static async Task<StagedSourceImage> StageSourceAsync(
        IReferenceImageImportSource source,
        Guid referenceAssetId,
        string projectDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        if (source is null)
        {
            throw new ReferenceImageImportException(
                ProjectWorkspaceErrorCode.InvalidReferenceImage,
                "请选择至少一张有效的参考图。");
        }

        string fileName;
        string extension;

        try
        {
            fileName = source.FileName;
            extension = Path.GetExtension(fileName).ToLowerInvariant();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ReferenceImageImportException(
                ProjectWorkspaceErrorCode.InvalidReferenceImage,
                "参考图文件名无效。",
                exception);
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains('\0') ||
            !string.Equals(
                fileName,
                Path.GetFileName(fileName),
                StringComparison.Ordinal) ||
            extension is not (".png" or ".jpg" or ".jpeg"))
        {
            throw new ReferenceImageImportException(
                ProjectWorkspaceErrorCode.InvalidReferenceImage,
                "参考图只支持 PNG、JPG 或 JPEG 文件。");
        }

        Guid imageId = Guid.NewGuid();
        string relativePath =
            ProjectJsonStore.CreateReferenceImageRelativePath(
                referenceAssetId,
                imageId,
                extension);
        string finalPath = Path.Combine(
            projectDirectory,
            relativePath);
        string temporaryPath = Path.Combine(
            destinationDirectory,
            $".{imageId:N}-{Guid.NewGuid():N}.partial");
        bool staged = false;
        long stagedSizeBytes = 0;
        string? stagedSha256 = null;

        try
        {
            Stream sourceStream;

            try
            {
                sourceStream = await source.OpenReadAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new ReferenceImageImportException(
                    ProjectWorkspaceErrorCode.InvalidReferenceImage,
                    "无法打开所选参考图。",
                    exception);
            }

            if (sourceStream is null)
            {
                throw new ReferenceImageImportException(
                    ProjectWorkspaceErrorCode.InvalidReferenceImage,
                    "参考图源未返回可读流。");
            }

            await using (sourceStream.ConfigureAwait(false))
            {
                try
                {
                    if (!sourceStream.CanRead)
                    {
                        throw new ReferenceImageImportException(
                            ProjectWorkspaceErrorCode.InvalidReferenceImage,
                            "参考图源不可读取。");
                    }
                }
                catch (ReferenceImageImportException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.InvalidReferenceImage,
                        "参考图源不可读取。",
                        exception);
                }

                await using FileStream destination = new(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan |
                        FileOptions.WriteThrough);
                using IncrementalHash hash =
                    IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[64 * 1024];
                byte[] signature = new byte[8];
                int signatureLength = 0;
                long totalBytes = 0;

                while (true)
                {
                    int read;

                    try
                    {
                        read = await sourceStream.ReadAsync(
                            buffer.AsMemory(),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        throw new ReferenceImageImportException(
                            ProjectWorkspaceErrorCode.InvalidReferenceImage,
                            "参考图在读取过程中发生错误。",
                            exception);
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    if (totalBytes > ReferenceImageRules.MaxImageBytes - read)
                    {
                        throw new ReferenceImageImportException(
                            ProjectWorkspaceErrorCode.InvalidReferenceImage,
                            "单张参考图必须大于 0 字节且不超过 15 MB。");
                    }

                    int signatureBytes = Math.Min(
                        read,
                        signature.Length - signatureLength);
                    if (signatureBytes > 0)
                    {
                        buffer.AsSpan(0, signatureBytes).CopyTo(
                            signature.AsSpan(signatureLength));
                        signatureLength += signatureBytes;
                    }

                    hash.AppendData(buffer, 0, read);

                    try
                    {
                        await destination.WriteAsync(
                            buffer.AsMemory(0, read),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                        when (ProjectStorageRootResolver.IsStorageException(
                            exception) || exception is ObjectDisposedException)
                    {
                        throw new ReferenceImageImportException(
                            ProjectWorkspaceErrorCode.StorageUnavailable,
                            "无法暂存参考图。",
                            exception);
                    }

                    totalBytes += read;
                }

                if (totalBytes == 0)
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.InvalidReferenceImage,
                        "单张参考图必须大于 0 字节且不超过 15 MB。");
                }

                if (!HasExpectedSignature(
                        extension,
                        signature.AsSpan(0, signatureLength)))
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.InvalidReferenceImage,
                        "参考图扩展名与实际文件格式不一致。");
                }

                try
                {
                    await destination.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                    destination.Flush(flushToDisk: true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                    when (ProjectStorageRootResolver.IsStorageException(
                        exception) || exception is ObjectDisposedException)
                {
                    throw new ReferenceImageImportException(
                        ProjectWorkspaceErrorCode.StorageUnavailable,
                        "无法刷新参考图暂存文件。",
                        exception);
                }

                stagedSizeBytes = totalBytes;
                stagedSha256 = Convert.ToHexString(
                    hash.GetHashAndReset());
            }

            staged = true;
            return new StagedSourceImage(
                imageId,
                fileName,
                temporaryPath,
                finalPath,
                stagedSizeBytes,
                stagedSha256 ?? throw new ReferenceImageImportException(
                    ProjectWorkspaceErrorCode.InvalidReferenceImage,
                    "参考图摘要计算失败。"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ReferenceImageImportException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw new ReferenceImageImportException(
                ProjectWorkspaceErrorCode.StorageUnavailable,
                "无法暂存参考图。",
                exception);
        }
        catch (Exception exception)
        {
            throw new ReferenceImageImportException(
                ProjectWorkspaceErrorCode.InvalidReferenceImage,
                "参考图源无法完成读取。",
                exception);
        }
        finally
        {
            if (!staged)
            {
                TryDelete(temporaryPath);
            }
        }
    }

    private static bool HasExpectedSignature(
        string extension,
        ReadOnlySpan<byte> content)
    {
        if (extension == ".png")
        {
            ReadOnlySpan<byte> pngSignature =
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            return content.Length >= pngSignature.Length &&
                content[..pngSignature.Length].SequenceEqual(pngSignature);
        }

        return content.Length >= 3 &&
            content[0] == 0xFF &&
            content[1] == 0xD8 &&
            content[2] == 0xFF;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private static void DeleteStagedBestEffort(
        IEnumerable<StagedSourceImage> staged)
    {
        foreach (StagedSourceImage image in staged)
        {
            TryDelete(image.TemporaryPath);
        }
    }

    private sealed record StagedSourceImage(
        Guid ImageId,
        string FileName,
        string TemporaryPath,
        string FinalPath,
        long SizeBytes,
        string Sha256);

    private sealed class ReferenceImageImportException : Exception
    {
        public ReferenceImageImportException(
            ProjectWorkspaceErrorCode code,
            string message,
            Exception? innerException = null)
            : base(message, innerException)
        {
            Code = code;
        }

        public ProjectWorkspaceErrorCode Code { get; }
    }
}
