using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIPromptManager.Storage;

internal sealed record StorageDirectoryIdentity(
    string FullPath,
    string PhysicalPath,
    ulong VolumeSerialNumber,
    ulong FileIdLow,
    ulong FileIdHigh)
{
    internal bool RefersToSameDirectory(
        StorageDirectoryIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return VolumeSerialNumber == other.VolumeSerialNumber &&
            FileIdLow == other.FileIdLow &&
            FileIdHigh == other.FileIdHigh;
    }
}

internal static class WindowsStoragePath
{
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint VolumeNameNt = 0x00000002;
    private const int FileIdInfoClass = 18;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    internal static bool TryResolveExistingDirectory(
        string path,
        out StorageDirectoryIdentity? identity)
    {
        identity = null;

        if (!TryNormalizeInputPath(path, out string fullPath) ||
            !TryGetEntryState(
                fullPath,
                out StoragePathEntryState entryState) ||
            entryState != StoragePathEntryState.Directory ||
            !HasSafeExistingAncestors(fullPath))
        {
            return false;
        }

        try
        {
            using SafeFileHandle handle = CreateFileW(
                fullPath,
                FileReadAttributes,
                FileShareRead | FileShareWrite | FileShareDelete,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);

            if (handle.IsInvalid ||
                !TryGetFinalNtPath(handle, out string physicalPath))
            {
                return false;
            }

            ulong volumeSerialNumber;
            ulong fileIdLow;
            ulong fileIdHigh;

            if (GetFileInformationByHandleEx(
                    handle,
                    FileIdInfoClass,
                    out FileIdInfo fileIdInfo,
                    (uint)Marshal.SizeOf<FileIdInfo>()))
            {
                volumeSerialNumber = fileIdInfo.VolumeSerialNumber;
                fileIdLow = fileIdInfo.FileId.Low;
                fileIdHigh = fileIdInfo.FileId.High;
            }
            else if (GetFileInformationByHandle(
                         handle,
                         out ByHandleFileInformation fileInformation))
            {
                volumeSerialNumber = fileInformation.VolumeSerialNumber;
                fileIdLow =
                    ((ulong)fileInformation.FileIndexHigh << 32) |
                    fileInformation.FileIndexLow;
                fileIdHigh = 0;
            }
            else
            {
                return false;
            }

            identity = new StorageDirectoryIdentity(
                fullPath,
                NormalizePhysicalPath(physicalPath),
                volumeSerialNumber,
                fileIdLow,
                fileIdHigh);
            return true;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            return false;
        }
    }

    internal static bool TryResolveDirectoryPath(
        string path,
        out string physicalPath)
    {
        physicalPath = string.Empty;

        if (!TryNormalizeInputPath(path, out string fullPath))
        {
            return false;
        }

        Stack<string> missingComponents = new();
        string current = fullPath;

        while (true)
        {
            if (!TryGetEntryState(
                    current,
                    out StoragePathEntryState entryState))
            {
                return false;
            }

            if (entryState == StoragePathEntryState.Directory)
            {
                break;
            }

            if (entryState != StoragePathEntryState.Missing)
            {
                return false;
            }

            string component = Path.GetFileName(current);
            string? parent = Path.GetDirectoryName(current);

            if (string.IsNullOrWhiteSpace(component) ||
                string.IsNullOrWhiteSpace(parent) ||
                string.Equals(
                    current,
                    parent,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            missingComponents.Push(component);
            current = NormalizeInputPath(parent);
        }

        if (!TryResolveExistingDirectory(
                current,
                out StorageDirectoryIdentity? existing) ||
            existing is null)
        {
            return false;
        }

        string resolved = existing.PhysicalPath;

        while (missingComponents.Count > 0)
        {
            resolved = CombinePhysicalPath(
                resolved,
                missingComponents.Pop());
        }

        physicalPath = NormalizePhysicalPath(resolved);
        return true;
    }

    internal static bool TryGetProspectiveChildPath(
        StorageDirectoryIdentity parent,
        string childName,
        out string fullPath,
        out string physicalPath)
    {
        ArgumentNullException.ThrowIfNull(parent);
        fullPath = string.Empty;
        physicalPath = string.Empty;

        if (string.IsNullOrWhiteSpace(childName) ||
            childName is "." or ".." ||
            Path.IsPathRooted(childName) ||
            childName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            childName.EndsWith(' ') ||
            childName.EndsWith('.') ||
            childName.IndexOfAny(
                new[]
                {
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar
                }) >= 0 ||
            !string.Equals(
                Path.GetFileName(childName),
                childName,
                StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            fullPath = NormalizeInputPath(
                Path.Combine(parent.FullPath, childName));
            physicalPath = NormalizePhysicalPath(
                CombinePhysicalPath(parent.PhysicalPath, childName));
            return true;
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return false;
        }
    }

    internal static bool TryCreateDirectoryExclusively(
        string path,
        out bool alreadyExists)
    {
        alreadyExists = false;

        if (!TryNormalizeInputPath(path, out string fullPath))
        {
            return false;
        }

        if (CreateDirectoryW(fullPath, IntPtr.Zero))
        {
            return true;
        }

        int error = Marshal.GetLastWin32Error();
        alreadyExists =
            error is ErrorFileExists or ErrorAlreadyExists;
        return false;
    }

    internal static bool TryGetEntryExists(
        string path,
        out bool exists)
    {
        exists = false;

        if (!TryNormalizeInputPath(path, out string fullPath) ||
            !TryGetEntryState(
                fullPath,
                out StoragePathEntryState entryState))
        {
            return false;
        }

        exists = entryState != StoragePathEntryState.Missing;
        return true;
    }

    internal static bool PathsOverlap(
        string firstPhysicalPath,
        string secondPhysicalPath)
    {
        string first = NormalizePhysicalPath(firstPhysicalPath);
        string second = NormalizePhysicalPath(secondPhysicalPath);

        if (string.Equals(
                first,
                second,
                StringComparison.OrdinalIgnoreCase))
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

    internal static bool PhysicalPathsEqual(
        string firstPhysicalPath,
        string secondPhysicalPath)
    {
        return string.Equals(
            NormalizePhysicalPath(firstPhysicalPath),
            NormalizePhysicalPath(secondPhysicalPath),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasSafeExistingAncestors(string fullPath)
    {
        string? rootPath = Path.GetPathRoot(fullPath);

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        string root = NormalizeInputPath(rootPath);
        string current = fullPath;

        while (true)
        {
            FileAttributes attributes = File.GetAttributes(current);

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            if (string.Equals(
                    current,
                    root,
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string? parent = Path.GetDirectoryName(current);

            if (string.IsNullOrWhiteSpace(parent))
            {
                return false;
            }

            string normalizedParent = NormalizeInputPath(parent);

            if (string.Equals(
                    normalizedParent,
                    current,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            current = normalizedParent;
        }
    }

    private static bool TryGetFinalNtPath(
        SafeFileHandle handle,
        out string finalPath)
    {
        finalPath = string.Empty;
        StringBuilder buffer = new(capacity: 512);
        uint length = GetFinalPathNameByHandleW(
            handle,
            buffer,
            (uint)buffer.Capacity,
            VolumeNameNt);

        if (length == 0)
        {
            return false;
        }

        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(
                handle,
                buffer,
                (uint)buffer.Capacity,
                VolumeNameNt);

            if (length == 0 || length >= buffer.Capacity)
            {
                return false;
            }
        }

        finalPath = buffer.ToString();
        return !string.IsNullOrWhiteSpace(finalPath);
    }

    private static bool TryGetEntryState(
        string path,
        out StoragePathEntryState state)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                state = StoragePathEntryState.ReparsePoint;
            }
            else if ((attributes & FileAttributes.Directory) != 0)
            {
                state = StoragePathEntryState.Directory;
            }
            else
            {
                state = StoragePathEntryState.File;
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            state = StoragePathEntryState.Missing;
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            state = StoragePathEntryState.Missing;
            return true;
        }
        catch (Exception exception) when (IsStorageException(exception))
        {
            state = StoragePathEntryState.Unavailable;
            return false;
        }
    }

    private static bool TryNormalizeInputPath(
        string path,
        out string fullPath)
    {
        fullPath = string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(path) ||
                !Path.IsPathFullyQualified(path))
            {
                return false;
            }

            fullPath = NormalizeInputPath(path);
            return true;
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return false;
        }
    }

    private static string NormalizeInputPath(string path)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
    }

    private static string NormalizePhysicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "Physical path cannot be empty.",
                nameof(path));
        }

        return Path.TrimEndingDirectorySeparator(path);
    }

    private static string CombinePhysicalPath(
        string parent,
        string child)
    {
        return EnsureTrailingSeparator(parent) + child;
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return Path.EndsInDirectorySeparator(path)
            ? path
            : path + Path.DirectorySeparatorChar;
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
            UnauthorizedAccessException or
            NotSupportedException or
            ArgumentException;
    }

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle file,
        StringBuilder filePath,
        uint filePathSize,
        uint flags);

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(
        string path,
        IntPtr securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileIdInfo fileInformation,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out ByHandleFileInformation fileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        internal ulong VolumeSerialNumber;
        internal FileId128 FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId128
    {
        internal ulong Low;
        internal ulong High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        internal uint FileAttributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME
            CreationTime;
        internal System.Runtime.InteropServices.ComTypes.FILETIME
            LastAccessTime;
        internal System.Runtime.InteropServices.ComTypes.FILETIME
            LastWriteTime;
        internal uint VolumeSerialNumber;
        internal uint FileSizeHigh;
        internal uint FileSizeLow;
        internal uint NumberOfLinks;
        internal uint FileIndexHigh;
        internal uint FileIndexLow;
    }

    private enum StoragePathEntryState
    {
        Missing,
        Directory,
        File,
        ReparsePoint,
        Unavailable
    }
}


