using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public enum SyntheticAdmission
{
    Acquired,
    Busy,
    Unavailable
}

public interface IArmaSyntheticLaunchGate
{
    SyntheticAdmission TryAcquire(string runId, string marker);
    void Register(string runId, TrackedProcess process);
    Task ReleaseAsync(string runId);
    void Open();
    string CurrentRunId { get; }
}
