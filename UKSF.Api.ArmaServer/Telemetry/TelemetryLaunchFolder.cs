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

    public static string Remove(TelemetryService service, string spool, string folder)
    {
        try
        {
            var root = Path.GetFullPath(spool);
            var target = Path.GetFullPath(folder);
            if (!TelemetryPaths.LexicalUnder(root, target)) return "outside the spool";
            if (Linked(root, target)) return "behind a link";
            if (TelemetryPaths.Overlap(service.Archive, target)) return "overlapping the archive";
            var unusable = service.Launches.FirstUnusable();
            if (unusable is not null) return "launch state incomplete at " + unusable;
            var spools = service.KnownSpools();
            if (spools is null) return "launch state incomplete";
            if (spools.Any(other => TelemetryPaths.Within(target, other))) return "holding another spool";
            var access = AccessOf(target);
            if (access == FolderAccess.Missing) return null;
            if (access == FolderAccess.Unreadable) return "unreadable";
            Directory.Delete(target, true);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return exception.Message;
        }
    }

    public static bool Same(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }
}
