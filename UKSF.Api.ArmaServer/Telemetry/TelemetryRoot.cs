namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryRoot
{
    public static string Resolve(IConfiguration configuration, string executable) => Chosen(configuration) ?? ExecutableDefault(executable);

    public static string Chosen(IConfiguration configuration)
    {
        var configured = configuration?["Telemetry:SpoolRoot"];
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var env = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        return null;
    }

    private static string ExecutableDefault(string executable)
    {
        var directory = Path.GetDirectoryName(string.IsNullOrEmpty(executable) ? "" : Path.GetFullPath(executable));
        return Path.Combine(string.IsNullOrEmpty(directory) ? Path.GetFullPath(".") : directory, "uksf_telemetry");
    }
}
