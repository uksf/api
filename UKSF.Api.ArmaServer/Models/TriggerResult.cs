namespace UKSF.Api.ArmaServer.Models;

public enum TriggerOutcome
{
    Started,
    AlreadyRunning,
    Unavailable
}

public record TriggerResult(TriggerOutcome Outcome, string RunId);
