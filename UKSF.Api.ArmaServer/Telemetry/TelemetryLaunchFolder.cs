namespace UKSF.Api.ArmaServer.Telemetry;

internal enum FolderAccess
{
    Present,
    Missing,
    Unreadable
}

internal static class TelemetryLaunchFolder
{
    private static EnumerationOptions Seen() => new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    public static IEnumerable<string> Children(string folder) => Directory.EnumerateFileSystemEntries(folder, "*", Seen());

    public static bool Linked(string spool, string folder)
    {
        var current = Path.GetFullPath(folder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(spool));
        while (true)
        {
            if (Same(current, root)) return false;
            if (Reparse(current)) return true;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || Same(parent, current)) return false;
            current = parent;
        }
    }

    public static bool Reparse(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
            return File.ResolveLinkTarget(path, false) is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static FolderAccess AccessOf(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            _ = Directory.EnumerateFileSystemEntries(path).FirstOrDefault();
            return FolderAccess.Present;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            return FolderAccess.Missing;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return FolderAccess.Unreadable;
        }
    }

    public static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public static bool Same(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }
}
