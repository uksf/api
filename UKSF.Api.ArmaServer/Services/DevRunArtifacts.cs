using System.IO;

namespace UKSF.Api.ArmaServer.Services;

public static class DevRunArtifacts
{
    public const int RetainedProfileRuns = 20;
    private const string Prefix = "DevRun_";
    private const int RunKeyLength = 15;
    private static readonly string[] KeptLogExtensions = [".rpt", ".mdmp", ".bidmp"];

    public static IReadOnlyList<string> CleanUp(string profilesRoot, string configsRoot, string missionsRoot)
    {
        try
        {
            return CleanUpRoots(profilesRoot, configsRoot, missionsRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [$"{profilesRoot}: {ex.Message}"];
        }
    }

    private static List<string> CleanUpRoots(string profilesRoot, string configsRoot, string missionsRoot)
    {
        var runs = Matching(profilesRoot, root => root.GetDirectories(Prefix + "*"))
                   .Cast<DirectoryInfo>()
                   .GroupBy(x => x.Name[..Math.Min(RunKeyLength, x.Name.Length)])
                   .OrderByDescending(run => run.Max(x => x.CreationTimeUtc))
                   .ToList();
        var staleProfiles = runs.Skip(RetainedProfileRuns).SelectMany(run => run);
        var retainedNonLogs = runs.Take(RetainedProfileRuns).SelectMany(run => run).SelectMany(NonLogEntries);

        return DeleteAll(
            Matching(missionsRoot, root => root.GetDirectories(Prefix + "*"))
                .Concat(Matching(configsRoot, root => root.GetFiles(Prefix + "*.cfg")))
                .Concat(staleProfiles)
                .Concat(retainedNonLogs)
        );
    }

    private static IEnumerable<FileSystemInfo> NonLogEntries(DirectoryInfo profile) =>
        profile.GetFileSystemInfos().Where(entry => entry is DirectoryInfo || !KeptLogExtensions.Contains(entry.Extension, StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<FileSystemInfo> Matching(string root, Func<DirectoryInfo, FileSystemInfo[]> select)
    {
        return string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) ? [] : select(new DirectoryInfo(root));
    }

    private static List<string> DeleteAll(IEnumerable<FileSystemInfo> entries)
    {
        var failures = new List<string>();
        foreach (var entry in entries.ToList())
        {
            try
            {
                if (entry is DirectoryInfo directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{entry.FullName}: {ex.Message}");
            }
        }

        return failures;
    }
}
