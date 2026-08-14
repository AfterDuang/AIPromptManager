using System;
using System.IO;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.Storage;

namespace AIPromptManager.Projects.Storage;

internal static class ProjectStorageRootResolver
{
    private const string ProjectDirectoryName = "Project";
    private const string ProjectFileName = "project.json";
    private const string BackupFileName = "project.json.bak";

    public static ProjectStorageInfo Resolve()
    {
        if (IsPackaged())
        {
            string packagedRoot = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                ProjectDirectoryName);

            try
            {
                Directory.CreateDirectory(packagedRoot);
                return Available(
                    packagedRoot,
                    ProjectStorageLocationKind.PackageLocalState,
                    notice: null);
            }
            catch (Exception exception) when (IsStorageException(exception))
            {
                return Unavailable(
                    packagedRoot,
                    "无法访问应用的本地项目存储目录。");
            }
        }

        string installAdjacentRoot = Path.Combine(
            DistributionRootResolver.ResolveUnpackagedRoot(),
            ProjectDirectoryName);

        if (TryProbe(installAdjacentRoot))
        {
            return Available(
                installAdjacentRoot,
                ProjectStorageLocationKind.InstallAdjacent,
                notice: null);
        }

        if (HasRecognizedProjectData(installAdjacentRoot))
        {
            return Unavailable(
                installAdjacentRoot,
                "应用目录旁已有项目数据，但目录当前不可写。为避免显示一个空目录，应用没有自动切换存储位置。");
        }

        string localAppDataRoot = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "AIPromptManager",
            ProjectDirectoryName);

        if (TryProbe(localAppDataRoot))
        {
            return Available(
                localAppDataRoot,
                ProjectStorageLocationKind.UserLocalAppData,
                "安装目录不可写，项目将保存到当前用户的本地应用数据目录。");
        }

        return Unavailable(
            localAppDataRoot,
            "安装目录和当前用户的本地应用数据目录均不可写。");
    }

    private static bool IsPackaged()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(Package.Current.Id.FullName);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static bool HasRecognizedProjectData(string rootPath)
    {
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(rootPath))
            {
                if (!Guid.TryParseExact(
                        Path.GetFileName(directory),
                        "N",
                        out _))
                {
                    continue;
                }

                if (PathExistsOrIsInaccessible(
                        Path.Combine(directory, ProjectFileName)) ||
                    PathExistsOrIsInaccessible(
                        Path.Combine(directory, BackupFileName)))
                {
                    return true;
                }
            }

            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return true;
        }
    }

    private static bool PathExistsOrIsInaccessible(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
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
        catch (Exception exception) when (IsStorageException(exception))
        {
            return true;
        }
    }

    internal static bool TryProbe(string rootPath)
    {
        string token = Guid.NewGuid().ToString("N");
        string probeDirectory = Path.Combine(rootPath, $".probe-{token}");
        string firstWritePath = Path.Combine(
            probeDirectory,
            $".project-{token}-first.tmp");
        string primaryPath = Path.Combine(probeDirectory, ProjectFileName);
        string secondWritePath = Path.Combine(
            probeDirectory,
            $".project-{token}-second.tmp");
        string backupPath = Path.Combine(probeDirectory, BackupFileName);

        try
        {
            Directory.CreateDirectory(rootPath);
            Directory.CreateDirectory(probeDirectory);

            WriteProbeFile(firstWritePath, 0x1);
            File.Move(firstWritePath, primaryPath);

            WriteProbeFile(secondWritePath, 0x2);
            File.Replace(
                secondWritePath,
                primaryPath,
                backupPath,
                ignoreMetadataErrors: true);

            Directory.Delete(probeDirectory, recursive: true);
            return true;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return false;
        }
        finally
        {
            TryDeleteProbeDirectory(probeDirectory);
        }
    }

    private static void WriteProbeFile(string path, byte value)
    {
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.WriteThrough);

        stream.WriteByte(value);
        stream.Flush(flushToDisk: true);
    }

    private static void TryDeleteProbeDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
        }
    }

    private static ProjectStorageInfo Available(
        string rootPath,
        ProjectStorageLocationKind kind,
        string? notice)
    {
        return new ProjectStorageInfo(
            rootPath,
            kind,
            IsAvailable: true,
            notice);
    }

    private static ProjectStorageInfo Unavailable(
        string rootPath,
        string notice)
    {
        return new ProjectStorageInfo(
            rootPath,
            ProjectStorageLocationKind.Unavailable,
            IsAvailable: false,
            notice);
    }

    internal static bool IsStorageException(Exception exception)
    {
        return exception is IOException or
            UnauthorizedAccessException or
            NotSupportedException or
            ArgumentException;
    }
}
