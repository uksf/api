namespace UKSF.Api.ArmaServer.Services;

public enum SyntheticAdmission
{
    Acquired,
    Busy,
    Unavailable
}

public interface IArmaSyntheticLaunchGate
{
    SyntheticUnits Units { get; }
    string CurrentRunId { get; }
    SyntheticAdmission TryAcquire(string runId, Action launchMain);
    void Release(string runId);
    void Open();
}
