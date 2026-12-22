using System.Text;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class DevRunService
{
    internal long LogBytesMax { get; init; } = 8 * 1_048_576;
    private const int LogEntryOverheadBytes = 64;
    private const string NoResultDetail = "Run finished without a stored result.";

    public async Task AppendLogAsync(string runId, string line)
    {
        if (line == DevRunLauncher.MissionRunningLogLine)
        {
            LaunchPendingHeadlessClients(runId);
        }

        var entry = new DevRunLogEntry(DateTime.UtcNow, line.Length > LogLineMaxChars ? line[..4090] + "[...]" : line);
        long entryBytes = Encoding.UTF8.GetByteCount(entry.Line) + LogEntryOverheadBytes;
        var appended = await _context.UpdateIfMatched(
            x => x.RunId == runId && x.LogBytes <= LogBytesMax - entryBytes,
            Builders<DomainDevRun>.Update.Push(x => x.Logs, entry).Inc(x => x.LogBytes, entryBytes)
        );
        if (!appended)
        {
            await _context.UpdateIfMatched(x => x.RunId == runId && !x.LogsTruncated, Builders<DomainDevRun>.Update.Set(x => x.LogsTruncated, true));
        }
    }

    private Task<bool> CompleteWithResultAsync(string runId) =>
        _context.UpdateIfMatched(
            x => x.RunId == runId && x.Status == DevRunStatus.Running && (x.Result != null || x.ResultFilePath != null),
            Terminal(DevRunStatus.Success, null)
        );

    private Task<bool> CompleteAsync(string runId, DevRunStatus status, string failureDetail) =>
        _context.UpdateIfMatched(x => x.RunId == runId && x.Status == DevRunStatus.Running, Terminal(status, failureDetail));

    private static UpdateDefinition<DomainDevRun> Terminal(DevRunStatus status, string failureDetail) =>
        Builders<DomainDevRun>.Update.Set(x => x.Status, status).Set(x => x.CompletedAt, DateTime.UtcNow).Set(x => x.FailureDetail, failureDetail);
}
