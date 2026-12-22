using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryPaths
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    public static string TempName() => $".{Guid.NewGuid():N}.tmp";

    public static IEnumerable<string> Children(string folder) =>
        Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 });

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

    public static bool Linked(string spool, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = Trim(Path.GetFullPath(spool));
        var current = Trim(Path.GetFullPath(folder));
        while (!current.Equals(root, comparison))
        {
            if (Reparse(current)) return true;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, comparison)) return false;
            current = Trim(parent);
        }

        return false;
    }

    public static bool? Present(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            _ = Directory.EnumerateFileSystemEntries(path).FirstOrDefault();
            return true;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public static bool IsStoreTemp(string name)
    {
        if (name is not { Length: 37 } || name[0] != '.' || !name.EndsWith(".tmp", StringComparison.Ordinal)) return false;
        for (var i = 1; i < 33; i++)
            if (!char.IsAsciiHexDigit(name[i]))
                return false;
        return true;
    }

    public static bool Overlap(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var a = Resolve(first);
        var b = Resolve(second);
        return Contains(a, b, comparison) || Contains(b, a, comparison);
    }

    public static bool Within(string outer, string inner)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Contains(Resolve(outer), Resolve(inner), comparison);
    }

    internal static bool LexicalUnder(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, comparison);
    }

    internal static string Resolve(string path)
    {
        var full = Normalize(Path.GetFullPath(path));
        if (OperatingSystem.IsLinux()) return ResolvePhysical(full);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;
        if (IsVolumeRoot(full, comparison)) return VolumeForm(root);

        var parts = full[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var current = VolumeForm(root);
        var index = 0;
        for (; index < parts.Length; index++)
        {
            var candidate = Path.Combine(current, parts[index]);
            if (!Exists(candidate)) break;
            current = FinalTarget(candidate);
        }

        for (; index < parts.Length; index++) current = Path.Combine(current, parts[index]);
        return current;
    }

    private static string ResolvePhysical(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;
        var parts = full[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var current = root == "/" ? "/" : root.TrimEnd(Path.DirectorySeparatorChar);
        var index = 0;
        for (; index < parts.Length; index++)
        {
            var candidate = current == "/" ? "/" + parts[index] : current + "/" + parts[index];
            if (!Exists(candidate)) break;
            current = Canonical(candidate);
        }

        for (; index < parts.Length; index++) current = current.TrimEnd('/') + "/" + parts[index];
        return current;
    }

    private static string Canonical(string path)
    {
        var buffer = Marshal.AllocHGlobal(4096);
        try
        {
            if (RealPath(path, buffer) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return Marshal.PtrToStringUTF8(buffer) ?? path;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern IntPtr RealPath(string path, IntPtr buffer);

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    private static string FinalTarget(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        string target = null;
        try
        {
            target = info.ResolveLinkTarget(true)?.FullName ?? info.LinkTarget;
        }
        catch (IOException)
        {
            target = info.LinkTarget;
        }

        if (string.IsNullOrEmpty(target)) return Trim(Normalize(Path.GetFullPath(path)));
        if (!Path.IsPathRooted(target)) target = Path.Combine(Path.GetDirectoryName(path) ?? "", target);
        var full = Normalize(Path.GetFullPath(target));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && IsVolumeRoot(full, comparison)) return VolumeForm(root);
        return Trim(full);
    }

    private static bool Contains(string parent, string child, StringComparison comparison)
    {
        parent = Form(parent, comparison);
        child = Form(child, comparison);
        if (parent.Equals(child, comparison)) return true;
        var prefix = IsVolumeRoot(parent, comparison) ? VolumeForm(parent) : parent + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, comparison);
    }

    private static string Form(string path, StringComparison comparison) => IsVolumeRoot(path, comparison) ? VolumeForm(path) : Trim(path);

    private static bool IsVolumeRoot(string path, StringComparison comparison)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return false;
        return path.Equals(root, comparison) || path.Equals(Trim(root), comparison);
    }

    private static string VolumeForm(string root) =>
        root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);

    private static string Normalize(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path[4..];
        return path;
    }
}
