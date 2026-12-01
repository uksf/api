namespace UKSF.Api.ArmaServer.Services;

public static class AddonFileCase
{
    public static StringComparer RepoPathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string ModRelativePath(string relativePath)
    {
        var parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!parts[0].Equals("addons", StringComparison.OrdinalIgnoreCase))
        {
            return relativePath;
        }

        parts[0] = "addons";
        if (parts.Length == 2)
        {
            parts[1] = parts[1].ToLowerInvariant();
        }

        return Path.Join(parts);
    }

    private static readonly Lock RenameLock = new();

    public static List<string> LowercaseAddons(string repoPath)
    {
        return new DirectoryInfo(repoPath).EnumerateDirectories("@*").SelectMany(x => LowercaseMod(x.FullName)).ToList();
    }

    public static List<string> LowercaseMod(string modPath)
    {
        lock (RenameLock)
        {
            var modFolder = new DirectoryInfo(modPath);
            List<string> renamed = [];
            var addonsFolder = modFolder.Exists
                ? modFolder.EnumerateDirectories().SingleOrDefault(x => x.Name.Equals("addons", StringComparison.OrdinalIgnoreCase))
                : null;
            if (addonsFolder == null)
            {
                return renamed;
            }

            var addonsPath = Path.Join(modFolder.FullName, "addons");
            if (addonsFolder.Name != "addons" && MoveCaseOnly(addonsFolder.FullName, addonsPath, Directory.Move))
            {
                renamed.Add(Path.Join(modFolder.Name, "addons"));
            }

            if (!Directory.Exists(addonsPath))
            {
                return renamed;
            }

            foreach (var file in new DirectoryInfo(addonsPath).EnumerateFiles().ToList())
            {
                var lowerName = file.Name.ToLowerInvariant();
                if (lowerName == file.Name)
                {
                    continue;
                }

                var target = Path.Join(addonsPath, lowerName);
                if (File.Exists(target) && File.Exists(file.FullName) && !OperatingSystem.IsWindows())
                {
                    throw new IOException($"Cannot lowercase '{file.FullName}': '{target}' already exists");
                }

                if (MoveCaseOnly(file.FullName, target, (from, to) => File.Move(from, to)))
                {
                    renamed.Add(Path.Join(modFolder.Name, "addons", lowerName));
                }
            }

            return renamed;
        }
    }

    private static bool MoveCaseOnly(string from, string to, Action<string, string> move)
    {
        var temporary = $"{to}.{Guid.NewGuid():N}.tmp";
        try
        {
            move(from, temporary);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        move(temporary, to);
        return true;
    }
}
