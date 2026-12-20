using UKSF.Api.Core.Processes;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

internal static class BuildStepProcessRead
{
    public static async IAsyncEnumerable<ProcessOutputLine> Execute(ProcessCommand command, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var line in command.ExecuteAsync(cancellationToken))
            {
                yield return line;
            }
        }
        catch (TaskCanceledException exception)
        {
            throw new OperationCanceledException("Process execution was cancelled", exception);
        }
    }
}
