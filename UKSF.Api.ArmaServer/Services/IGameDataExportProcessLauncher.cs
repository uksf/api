using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public record GameDataExportLaunchResult(
    int ProcessId,
    string ExpectedOutputDirectory,
    string ConfigGlob,
    string CbaSettingsGlob,
    string CbaSettingsReferenceGlob,
    TrackedProcess Tracked = null
);

public interface IGameDataExportProcessLauncher
{
    GameDataExportLaunchResult Launch(string runId, string modpackVersion, string unit = null);
}
