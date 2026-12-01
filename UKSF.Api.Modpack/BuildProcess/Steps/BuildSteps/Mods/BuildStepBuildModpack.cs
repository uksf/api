using System.Text.RegularExpressions;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.Modpack.BuildProcess.Steps.BuildSteps.Mods;

[BuildStep(Name)]
public class BuildStepBuildModpack : ModBuildStep
{
    public const string Name = "Build UKSF";
    private const string ModName = "modpack";

    public static (string Executable, string Arguments) WhisperFetchCommand(bool isWindows, string cacheDir)
    {
        return isWindows
            ? ("pwsh", $"-NoProfile -ExecutionPolicy Bypass -File {Path.Join("tools", "fetch_whisper_model.ps1")} -CacheDir \"{cacheDir}\"")
            : ("sh", $"tools/fetch_whisper_model.sh \"{cacheDir}\"");
    }

    protected override async Task ProcessExecute()
    {
        StepLogger.Log("Running build for UKSF");

        var rootPath = Path.Join(GetBuildSourcesPath(), ModName);
        var extensionPath = Path.Join(rootPath, "extension");
        var hemttReleasePath = Path.Join(rootPath, ".hemttout", "release");
        var buildPath = Path.Join(GetBuildEnvironmentPath(), "Build", "@uksf");

        var configuration = GetEnvironmentVariable<string>("configuration");
        if (string.IsNullOrEmpty(configuration))
        {
            throw new Exception("Configuration not set for build");
        }

        if (!string.IsNullOrEmpty(Build.Version))
        {
            StepLogger.LogSurround("\nSetting extension version...");
            var cargoTomlPath = Path.Join(extensionPath, "Cargo.toml");
            var cargoToml = await File.ReadAllTextAsync(cargoTomlPath);
            cargoToml = Regex.Replace(cargoToml, @"^version\s*=\s*""[^""]*""", $"version = \"{Build.Version}\"", RegexOptions.Multiline);
            await File.WriteAllTextAsync(cargoTomlPath, cargoToml);
            StepLogger.Log($"Set extension version to '{Build.Version}'");
            StepLogger.LogSurround("Set extension version");
        }

        foreach (var target in ExtensionTargets.For(OperatingSystem.IsWindows()))
        {
            StepLogger.LogSurround($"\nBuilding Rust extension {target.FileName}...");
            await RunProcess(
                extensionPath,
                target.Executable,
                target.Arguments,
                (int)TimeSpan.FromMinutes(10).TotalMilliseconds,
                true,
                redirectStderrToOutput: true
            );
            var built = Path.Join(extensionPath, target.BuiltPath);
            var destination = Path.Join(rootPath, target.FileName);
            File.Copy(built, destination, true);
            StepLogger.Log($"Copied {built} to {destination}");
            StepLogger.LogSurround($"Built Rust extension {target.FileName}");
        }

        StepLogger.LogSurround("\nProvisioning whisper STT model...");
        var whisperCache = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uksf", "whisper");
        var (whisperExecutable, whisperArguments) = WhisperFetchCommand(OperatingSystem.IsWindows(), whisperCache);
        await RunProcess(rootPath, whisperExecutable, whisperArguments, (int)TimeSpan.FromMinutes(15).TotalMilliseconds, true, redirectStderrToOutput: true);
        StepLogger.LogSurround("Provisioned whisper STT model");

        StepLogger.LogSurround("\nSetting configuration...");
        var configurationFile = Path.Join(rootPath, "addons", "main", "script_configuration.hpp");
        await File.WriteAllTextAsync(configurationFile, $"#define CONFIGURATION '{configuration}'\n");
        StepLogger.Log($"Set configuration to '{configuration}'");
        StepLogger.LogSurround("Set configuration");

        StepLogger.LogSurround("\nRunning hemtt release...");
        await RunHemttRelease(ModName, rootPath, TimeSpan.FromMinutes(5));
        StepLogger.LogSurround("Hemtt release complete");

        StepLogger.LogSurround("\nMoving UKSF release to build...");
        await CopyDirectory(hemttReleasePath, buildPath);
        StepLogger.LogSurround("Moved UKSF release to build");

        if (Build.Environment == GameEnvironment.Rc)
        {
            StepLogger.LogSurround("\nMoving RC optional...");
            await MoveRcOptional(buildPath);
            StepLogger.LogSurround("Moved RC optionals");
        }

        var optionalsPath = Path.Join(buildPath, "optionals");
        if (Directory.Exists(optionalsPath))
        {
            StepLogger.LogSurround("\nRemoving optionals folder...");
            Directory.Delete(optionalsPath, true);
            StepLogger.LogSurround("Removed optionals folder");
        }
    }

    private async Task MoveRcOptional(string buildPath)
    {
        DirectoryInfo addons = new(Path.Join(buildPath, "addons"));
        DirectoryInfo optionalAddons = new(Path.Join(buildPath, "optionals", "@uksf_rc", "addons"));

        var pboFiles = GetDirectoryContents(optionalAddons);
        await CopyFiles(optionalAddons, addons, pboFiles);

        DirectoryInfo keys = new(Path.Join(buildPath, "keys"));
        DirectoryInfo optionalKeys = new(Path.Join(buildPath, "optionals", "@uksf_rc", "keys"));
        if (optionalKeys.Exists)
        {
            var keyFiles = GetDirectoryContents(optionalKeys, "*.bikey");
            await CopyFiles(optionalKeys, keys, keyFiles);
        }
    }
}
