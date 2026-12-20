using System.Runtime.CompilerServices;
using System.Threading.Channels;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

internal static class BuildStepProcessRead
{
    public static async IAsyncEnumerable<ProcessOutputLine> Execute(ProcessCommand command, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<ProcessOutputLine>();
        var pump = Pump(command, channel.Writer, cancellationToken);

        try
        {
            await foreach (var line in channel.Reader.ReadAllAsync(CancellationToken.None))
            {
                yield return line;
            }
        }
        finally
        {
            await pump;
        }
    }

    private static async Task Pump(ProcessCommand command, ChannelWriter<ProcessOutputLine> writer, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var line in command.ExecuteAsync(cancellationToken))
            {
                await writer.WriteAsync(line, CancellationToken.None);
            }

            writer.TryComplete();
        }
        catch (TaskCanceledException exception)
        {
            writer.TryComplete(new OperationCanceledException("Process execution was cancelled", exception));
        }
        catch (Exception exception)
        {
            writer.TryComplete(exception);
        }
    }
}
