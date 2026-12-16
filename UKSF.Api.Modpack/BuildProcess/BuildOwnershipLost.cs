namespace UKSF.Api.Modpack.BuildProcess;

public sealed class BuildOwnershipLost(string buildId) : Exception($"Build {buildId} write was rejected")
{
    public string BuildId { get; } = buildId;
}
