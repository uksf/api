using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryPendingCopy
{
    public static async Task Run(TelemetryService service, CancellationToken cancellationToken)
    {
        if (!service.Enabled) return;
        cancellationToken.ThrowIfCancellationRequested();
        var pending = service.Launches.Read(cancellationToken);
        var today = DateOnly.FromDateTime(service.Clock.GetUtcNow().UtcDateTime);
        if (pending.Error is not null)
        {
            service.Diagnostics.Deliver(
                "state",
                today,
                ["Telemetry launch state is incomplete at " + pending.Error + "; telemetry cleanup is paused"],
                false,
                Warn(service)
            );
        }

        foreach (var record in pending.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = new List<string>();
            var finished = false;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(service.LaunchAttempt);
            try
            {
                finished = await CopyOne(service, pending, record, found.Add, attempt.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                found.Add("Telemetry copy failed for " + record.Folder + ": " + exception.Message);
            }

            service.Diagnostics.Deliver(record.Id, today, found, finished, Warn(service));
        }
    }

    private static bool Exited(TelemetryService service, TelemetryLaunchRecord record) =>
        record.Unit is null
            ? OwnedProcesses.Probe(record.Identity) == OwnedProcessState.Gone
            : HandedOff(service, record) && service.Units?.Query(record.Unit) == LaunchUnitState.Gone;

    private static bool HandedOff(TelemetryService service, TelemetryLaunchRecord record) =>
        record.State == TelemetryLaunchState.Started || record.Instance != service.InstanceId;

    private static Action<string> Warn(TelemetryService service) => message => service.Logger?.LogWarning(message);

    private static async Task<bool> CopyOne(
        TelemetryService service,
        TelemetryPending pending,
        TelemetryLaunchRecord record,
        Action<string> report,
        CancellationToken cancellationToken
    )
    {
        if (!service.Admitted(record.SpoolRoot))
        {
            report("Telemetry launch " + record.Folder + " is in a spool that was not admitted at startup");
            return false;
        }

        if (!Exited(service, record)) return false;
        if (record.ExitSeenAt is null)
        {
            record.ExitSeenAt = service.Clock.GetUtcNow().UtcDateTime;
            service.Launches.Save(record);
        }

        var spool = Path.GetFullPath(record.SpoolRoot);
        var source = Path.GetFullPath(record.Folder);
        if (!TelemetryPaths.LexicalUnder(spool, source) || TelemetryPaths.Linked(spool, source))
        {
            report("link " + source);
            return false;
        }

        switch (TelemetryPaths.Present(source))
        {
            case false:
                service.Launches.Remove(record);
                return true;
            case null:
                report("unreadable " + source);
                return TelemetryCleanup.RemoveIfExpired(service, pending, record, spool, report);
        }

        if (!record.Ingested)
        {
            if (!await Ingest(service, record, spool, source, report, cancellationToken))
                return TelemetryCleanup.RemoveIfExpired(service, pending, record, spool, report);
            record.Ingested = true;
            service.Launches.Save(record);
        }

        var refused = TelemetryCleanup.Remove(service, pending, spool, source);
        if (refused is not null)
        {
            report("Telemetry launch " + source + " was copied but could not be deleted: " + refused);
            return false;
        }

        service.Launches.Remove(record);
        return true;
    }

    private static async Task<bool> Ingest(
        TelemetryService service,
        TelemetryLaunchRecord record,
        string spool,
        string source,
        Action<string> report,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await TelemetryCopy.IngestLaunch(service, record, spool, source, report, cancellationToken);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            report("unreadable " + source);
            return false;
        }
    }
}
