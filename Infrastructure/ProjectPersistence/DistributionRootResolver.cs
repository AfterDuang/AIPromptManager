using System;
using System.IO;

namespace AIPromptManager.Projects.Storage;

internal static class DistributionRootResolver
{
    private const string ApplicationExecutableFileName = "AIPromptManager.exe";
    private const string RuntimeDirectoryName = "runtime";

    public static string ResolveUnpackagedRoot()
    {
        return ResolveUnpackagedRoot(
            Environment.ProcessPath,
            AppContext.BaseDirectory);
    }

    internal static string ResolveUnpackagedRoot(
        string? processPath,
        string fallbackBaseDirectory)
    {
        if (!TryGetExecutablePath(
                processPath,
                out string executablePath,
                out string executableDirectory))
        {
            return fallbackBaseDirectory;
        }

        if (!string.Equals(
                Path.GetFileName(executablePath),
                ApplicationExecutableFileName,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                Path.GetFileName(executableDirectory),
                RuntimeDirectoryName,
                StringComparison.OrdinalIgnoreCase))
        {
            return executableDirectory;
        }

        string? distributionRoot = Path.GetDirectoryName(executableDirectory);
        if (string.IsNullOrEmpty(distributionRoot))
        {
            return executableDirectory;
        }

        string launcherPath = Path.Combine(
            distributionRoot,
            ApplicationExecutableFileName);

        return File.Exists(launcherPath)
            ? distributionRoot
            : executableDirectory;
    }

    private static bool TryGetExecutablePath(
        string? processPath,
        out string executablePath,
        out string executableDirectory)
    {
        executablePath = string.Empty;
        executableDirectory = string.Empty;

        if (string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        try
        {
            if (!Path.IsPathFullyQualified(processPath))
            {
                return false;
            }

            string fullProcessPath = Path.GetFullPath(processPath);
            string? processDirectory = Path.GetDirectoryName(fullProcessPath);
            if (string.IsNullOrEmpty(processDirectory) ||
                string.IsNullOrEmpty(Path.GetFileName(fullProcessPath)))
            {
                return false;
            }

            executablePath = fullProcessPath;
            executableDirectory = processDirectory;
            return true;
        }
        catch (Exception exception) when (IsPathException(exception))
        {
            return false;
        }
    }

    private static bool IsPathException(Exception exception)
    {
        return exception is IOException or
            NotSupportedException or
            ArgumentException;
    }
}
