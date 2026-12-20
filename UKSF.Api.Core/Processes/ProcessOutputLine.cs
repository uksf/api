namespace UKSF.Api.Core.Processes;

public class ProcessOutputLine
{
    public ProcessOutputType Type { get; init; } = ProcessOutputType.Output;
    public string Content { get; init; }
    public string Color { get; init; }
    public bool IsJson { get; init; }
    public Exception Exception { get; set; }
    public int ExitCode { get; init; }
}

public enum ProcessOutputType
{
    Output,
    Error,
    ProcessCompleted,
    ProcessCancelled
}
