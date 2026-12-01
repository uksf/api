namespace UKSF.Api.Modpack.BuildProcess.Steps;

public class ModBuildStep : FileBuildStep
{
    internal bool IsBuildNeeded(string key)
    {
        if (!GetEnvironmentVariable<bool>($"{key}_updated"))
        {
            StepLogger.Log("\nBuild is not needed");
            return false;
        }

        return true;
    }

    internal const string Hemtt = "hemtt";

    internal static string HemttCommand(string arguments = "")
    {
        return $"{arguments} -v";
    }

    internal async Task RunHemttRelease(string modName, string rootPath, TimeSpan timeout)
    {
        HemttReleaseMarker.Clear(rootPath);
        await RunProcess(rootPath, Hemtt, HemttCommand("release --no-archive"), (int)timeout.TotalMilliseconds, true, redirectStderrToOutput: true);

        var commit = GetEnvironmentVariable<string>($"{modName}_commit");
        if (!string.IsNullOrEmpty(commit))
        {
            HemttReleaseMarker.Write(rootPath, commit);
        }
    }
}
