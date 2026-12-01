using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class ArmaModLinks
{
    public const string LinksFolder = "modlinks";

    public static string FormatMods(IReadOnlyCollection<GameServerMod> mods, Func<string> serverDirectory, bool windows, Action<string> warn = null)
    {
        if (mods.Count == 0)
        {
            return string.Empty;
        }

        var directory = windows ? string.Empty : serverDirectory();
        return
            $"{string.Join(";", mods.Select(x => x.PathRelativeToServerExecutable is { } relative ? Prepared(x.Path, relative, windows, warn) : LaunchPath(directory, x.Path, windows, warn)))};";
    }

    public static string FormatServerMods(IReadOnlyCollection<GameServerMod> mods, bool windows, Action<string> warn = null)
    {
        return mods.Count == 0 ? string.Empty : $"{string.Join(";", mods.Select(x => Prepared(x.Path, x.Name, windows, warn)))};";
    }

    private static string Prepared(string modPath, string launchPath, bool windows, Action<string> warn)
    {
        if (!windows && !string.IsNullOrEmpty(modPath))
        {
            Lowercase(modPath, warn);
        }

        return launchPath;
    }

    private static void Lowercase(string modPath, Action<string> warn)
    {
        var renamed = AddonFileCase.LowercaseMod(modPath);
        if (renamed.Count > 0)
        {
            warn?.Invoke(
                $"Lowercased {renamed.Count} add-on names in '{modPath}' at launch. Fix the mod so it ships lowercase names: {string.Join(", ", renamed.Take(10))}"
            );
        }
    }

    public static string LaunchPath(string serverDirectory, string modPath, bool windows, Action<string> warn = null)
    {
        if (windows)
        {
            return modPath;
        }

        var mod = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modPath));
        Lowercase(mod, warn);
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
