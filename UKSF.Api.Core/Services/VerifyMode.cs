namespace UKSF.Api.Core.Services;

public sealed class VerifyMode(string? flag, string? emailDirectory, string? gameServerMonitorFlag = null)
{
    public const string EnvironmentKey = "UKSF_VERIFY_MODE";
    public const string EmailDirectoryKey = "UKSF_VERIFY_EMAIL_DIR";
    public const string GameServerMonitorKey = "UKSF_VERIFY_GAME_SERVER_MONITOR";

    public bool Enabled { get; } = IsOn(flag);

    public bool MonitorsGameServers { get; } = IsOn(gameServerMonitorFlag);

    public string EmailDirectory { get; } = string.IsNullOrWhiteSpace(emailDirectory) ? Path.Combine(Path.GetTempPath(), "uksf-verify-email") : emailDirectory;

    public static VerifyMode FromEnvironment()
    {
        return new VerifyMode(
            Environment.GetEnvironmentVariable(EnvironmentKey),
            Environment.GetEnvironmentVariable(EmailDirectoryKey),
            Environment.GetEnvironmentVariable(GameServerMonitorKey)
        );
    }

    private static bool IsOn(string? flag)
    {
        return flag is "1" || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
    }
}
