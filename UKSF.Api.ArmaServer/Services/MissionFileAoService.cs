using System.Collections.Concurrent;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Services;

public record MissionFileAoResponse(string FileName, MissionAo Ao);

public interface IMissionFileAoCache
{
    ConcurrentDictionary<string, (DateTime Modified, long Length, MissionAo Ao)> Entries { get; }
    void Clear();
}

public class MissionFileAoCache : IMissionFileAoCache
{
    public ConcurrentDictionary<string, (DateTime Modified, long Length, MissionAo Ao)> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Clear() => Entries.Clear();
}

public interface IMissionFileAoService
{
    MissionAo ForFile(string fileName);
    MissionAo ForRunningServer(GameServerStatus status);
}

public class MissionFileAoService(IMissionFileAoCache cache, IMissionsService missionsService, ITerrainsContext terrainsContext, IUksfLogger logger)
    : IMissionFileAoService
{
    public MissionAo ForFile(string fileName)
    {
        var path = missionsService.FindMissionFilePath(fileName);
        if (path is null)
        {
            return Compute(fileName, null).Ao;
        }

        var file = new FileInfo(path);
        if (cache.Entries.TryGetValue(path, out var cached) && cached.Modified == file.LastWriteTimeUtc && cached.Length == file.Length)
        {
            return cached.Ao;
        }

        var (ao, failures) = Compute(fileName, path);
        if (failures.Count == 0)
        {
            cache.Entries[path] = (file.LastWriteTimeUtc, file.Length, ao);
        }
        else
        {
            logger.LogWarning($"AO sources failed for mission file '{fileName}': {string.Join("; ", failures)}");
        }

        return ao;
    }

    public MissionAo ForRunningServer(GameServerStatus status)
    {
        if (status is null || !(status.Running || status.Launching) || string.IsNullOrWhiteSpace(status.Mission))
        {
            return null;
        }

        var fileName = string.IsNullOrWhiteSpace(status.Map) ? $"{status.Mission}.pbo" : $"{status.Mission}.{status.Map}.pbo";
        try
        {
            return ForFile(fileName);
        }
        catch (Exception exception)
        {
            logger.LogWarning($"AO lookup failed for running mission '{fileName}': {exception.Message}");
            return null;
        }
    }

    private (MissionAo Ao, List<string> Failures) Compute(string fileName, string path)
    {
        List<string> failures = [];
        var terrain = MissionAoInputs.TerrainFromMissionFile(fileName);
        MissionAoInput input = new(
            terrain,
            MissionAoInputs.Attempt("terrain", () => terrain is null ? null : terrainsContext.FindFirst(x => x.Name == terrain), failures),
            MissionAoInputs.Attempt("mission file", () => path is null ? null : MissionAoInputs.ReadSqm(path), failures),
            ""
        );
        return (MissionAoExtractor.Extract(input, DateTime.UtcNow, failures), failures);
    }
}
