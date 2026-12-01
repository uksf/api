using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class ArmaModLinks
{
    public const string LinksFolder = "modlinks";

    public static string FormatMods(IReadOnlyCollection<GameServerMod> mods, Func<string> serverDirectory, bool windows)
    {
        if (mods.Count == 0)
        {
            return string.Empty;
        }

        var directory = windows ? string.Empty : serverDirectory();
        return
            $"{string.Join(";", mods.Select(x => x.PathRelativeToServerExecutable is { } relative ? Prepared(x.Path, relative, windows) : LaunchPath(directory, x.Path, windows)))};";
    }

    public static string FormatServerMods(IReadOnlyCollection<GameServerMod> mods, bool windows)
    {
        return mods.Count == 0 ? string.Empty : $"{string.Join(";", mods.Select(x => Prepared(x.Path, x.Name, windows)))};";
    }

    private static string Prepared(string modPath, string launchPath, bool windows)
    {
        if (!windows && !string.IsNullOrEmpty(modPath))
        {
            AddonFileCase.LowercaseMod(modPath);
        }

        return launchPath;
    }

    public static string LaunchPath(string serverDirectory, string modPath, bool windows)
    {
        if (windows)
        {
            return modPath;
        }

        var mod = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modPath));
        AddonFileCase.LowercaseMod(mod);
        var relative = Path.GetRelativePath(serverDirectory, mod);
        if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
        {
            return relative;
        }

        var parent = Path.GetDirectoryName(mod)!;
        var linkName = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(parent)))[..12];
        EnsureLink(Path.Combine(serverDirectory, LinksFolder, linkName), parent);
        return $"{LinksFolder}/{linkName}/{Path.GetFileName(mod)}";
    }

    private static void EnsureLink(string link, string target)
    {
        var existing = new DirectoryInfo(link);
        if (existing.LinkTarget == target)
        {
            return;
        }

        if (existing.LinkTarget is not null)
        {
            existing.Delete();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateSymbolicLink(link, target);
    }
}
