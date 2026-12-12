using System.Diagnostics;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

internal static class DevRunProcess
{
    public static int Launch(IProcessUtilities utilities, string executable, string arguments) =>
        utilities.LaunchManagedProcess(executable, arguments, ProcessPriorityClass.Normal, TelemetryLaunchSession.EnvironmentFor(executable));

    public static void Kill(IEnumerable<int> pids, IProcessUtilities utilities, IUksfLogger logger)
    {
        foreach (var pid in pids)
        {
            try
            {
                var process = utilities.FindProcessById(pid);
                if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                logger.LogError(ex);
            }
        }
    }
}
