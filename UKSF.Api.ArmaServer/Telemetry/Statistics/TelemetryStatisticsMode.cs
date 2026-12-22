namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsMode
{
    public const string Key = "Telemetry:Statistics";

    public TelemetryStatisticsMode(IConfiguration configuration) => Enabled = configuration.GetValue<bool>(Key);

    public bool Enabled { get; }
}
