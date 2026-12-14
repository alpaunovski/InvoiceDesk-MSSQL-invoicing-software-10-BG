using System;
using System.IO;
using System.Security;

namespace InvoiceDesk.Helpers;

public static class AppPaths
{
    private static string? _appRoot;

    public static string GetAppRoot()
    {
        if (_appRoot != null)
        {
            return _appRoot;
        }

        var baseDir = AppContext.BaseDirectory;
        var devCandidate = Path.GetFullPath(Path.Combine(baseDir, "..", "..", ".."));

        // Check if running in dev environment (e.g., bin/Debug/net8.0-windows where project file or sln exists 3 levels up)
        if (File.Exists(Path.Combine(devCandidate, "InvoiceDesk.csproj")) ||
            File.Exists(Path.Combine(devCandidate, "InvoiceDesk.sln")) ||
            Directory.Exists(Path.Combine(devCandidate, "InvoiceDesk")))
        {
            _appRoot = devCandidate;
        }
        else
        {
            // Published, standalone executable, or installed application mode.
            _appRoot = baseDir;
        }

        return _appRoot;
    }

    public static string ResolvePath(string relativeOrAbsolutePath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
        {
            return GetAppRoot();
        }

        var expanded = Environment.ExpandEnvironmentVariables(relativeOrAbsolutePath);
        var primaryPath = Path.IsPathRooted(expanded)
            ? expanded
            : Path.GetFullPath(Path.Combine(GetAppRoot(), expanded));

        var targetDirectory = Path.HasExtension(primaryPath)
            ? (Path.GetDirectoryName(primaryPath) ?? primaryPath)
            : primaryPath;

        try
        {
            EnsureDirectoryWritable(targetDirectory);
            return primaryPath;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            var localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InvoiceDesk");
            var fallbackPath = Path.IsPathRooted(expanded)
                ? Path.GetFullPath(Path.Combine(localAppData, Path.GetFileName(expanded)))
                : Path.GetFullPath(Path.Combine(localAppData, expanded));

            var fallbackDirectory = Path.HasExtension(fallbackPath)
                ? (Path.GetDirectoryName(fallbackPath) ?? fallbackPath)
                : fallbackPath;

            EnsureDirectoryWritable(fallbackDirectory);
            return fallbackPath;
        }
    }

    private static void EnsureDirectoryWritable(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        Directory.CreateDirectory(directoryPath);

        var testFile = Path.Combine(directoryPath, $".perm_test_{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(testFile, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        finally
        {
            if (File.Exists(testFile))
            {
                try { File.Delete(testFile); } catch { }
            }
        }
    }
}
