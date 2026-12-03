using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Signalr.Clients;

public interface IModpackClient
{
    Task ReceiveReleaseCandidateBuild(ModpackBuildSummary build);
    Task ReceiveBuild(ModpackBuildSummary build);
    Task ReceiveBuildStep(ModpackBuildStep step);
    Task ReceiveRelease(DomainModpackRelease release);
    Task ReceiveWorkshopModAdded();
    Task ReceiveWorkshopModUpdate(string id);
}
