using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CliWrap;
using CliWrap.EventStream;

namespace UKSF.Api.Core.Processes;

public class ProcessCommand(IUksfLogger logger, string executable, string workingDirectory, string arguments)
{
    private readonly string _logContext = $"'{executable}' in '{workingDirectory}' with '{arguments}'";
    private bool _enableInternalLogging;
    private string _processId;
    private IProcessTracker _processTracker;
    private bool _redirectStderrToOutput;
    private TimeSpan _timeout = TimeSpan.FromMinutes(10);

    public ProcessCommand WithProcessId(string processId)
    {
        _processId = processId;
        return this;
    }

    public ProcessCommand WithTimeout(TimeSpan timeout)
    {
        _timeout = timeout;
        return this;
    }

    public ProcessCommand WithLogging(bool enableInternalLogging = false)
    {
        _enableInternalLogging = enableInternalLogging;
        return this;
    }

    public ProcessCommand WithProcessTracker(IProcessTracker processTracker)
    {
        _processTracker = processTracker;
        return this;
    }

    public ProcessCommand WithRedirectStderrToOutput(bool redirectStderrToOutput = true)
    {
        _redirectStderrToOutput = redirectStderrToOutput;
        return this;
    }

    public async IAsyncEnumerable<ProcessOutputLine> ExecuteAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<ProcessOutputLine>();
        var writer = channel.Writer;
        var reader = channel.Reader;

        using var timeoutCts = new CancellationTokenSource(_timeout);
        using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var combinedToken = combinedCts.Token;
        var timeoutToken = timeoutCts.Token;

        var executionTask = Task.Run(
            async () =>
            {
                try
                {
                    await ExecuteProcessAsync(writer, combinedToken);
                }
                catch (OperationCanceledException) when (timeoutToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    var message = $"Process execution timed out after {_timeout}";
                    LogWarning(message);
                    await writer.WriteAsync(
                        new ProcessOutputLine
                        {
                            Content = message,
                            Type = ProcessOutputType.Error,
                            Exception = new TimeoutException(message)
                        },
                        CancellationToken.None
                    );
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    LogWarning("Process execution was cancelled");
                    await writer.WriteAsync(
                        new ProcessOutputLine
                        {
                            Content = "Process execution was cancelled",
                            Type = ProcessOutputType.ProcessCancelled,
                            Exception = new OperationCanceledException("Process execution was cancelled")
                        },
                        CancellationToken.None
                    );
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    LogError($"Process execution failed: {ex.Message}", ex);
                    await writer.WriteAsync(
                        new ProcessOutputLine
                        {
                            Content = $"Process execution failed: {ex.Message}",
                            Type = ProcessOutputType.Error,
                            Exception = ex
                        },
                        CancellationToken.None
                    );
                }
                finally
                {
                    writer.TryComplete();
                }
            },
            CancellationToken.None
        );

        try
        {
            await foreach (var outputLine in reader.ReadAllAsync(cancellationToken))
            {
                yield return outputLine;
            }
        }
        finally
        {
            await combinedCts.CancelAsync();
            await executionTask;
        }
    }

    private async Task ExecuteProcessAsync(ChannelWriter<ProcessOutputLine> writer, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var jsonParser = new JsonOutputParser();
        var processId = 0;
        var exitCode = 0;

        try
        {
            var command = Cli.Wrap(executable).WithWorkingDirectory(workingDirectory).WithArguments(arguments).WithValidation(CommandResultValidation.None);

            await foreach (var cmdEvent in command.ListenAsync(cancellationToken))
            {
                switch (cmdEvent)
                {
                    case StartedCommandEvent started:
                        processId = started.ProcessId;
                        if (_processTracker != null && !string.IsNullOrEmpty(_processId))
                        {
                            _processTracker.RegisterProcess(processId, _processId, _logContext);
                        }

                        break;

                    case StandardOutputCommandEvent stdOut when !string.IsNullOrEmpty(stdOut.Text):
                        await ProcessStandardOutputAsync(stdOut.Text, jsonParser, writer, cancellationToken); break;

                    case StandardErrorCommandEvent stdErr when !string.IsNullOrEmpty(stdErr.Text):
                        var stderrType = _redirectStderrToOutput ? ProcessOutputType.Output : ProcessOutputType.Error;
                        await writer.WriteAsync(new ProcessOutputLine { Content = stdErr.Text, Type = stderrType }, cancellationToken);
                        break;

                    case ExitedCommandEvent exited:
                        exitCode = exited.ExitCode;
                        if (exited.ExitCode != 0)
                        {
                            LogWarning($"Process exited with non-zero code {exited.ExitCode}: {_logContext}");
                        }

                        await writer.WriteAsync(
                            new ProcessOutputLine
                            {
                                Content = $"Process exited with code {exited.ExitCode}",
                                Type = ProcessOutputType.ProcessCompleted,
                                ExitCode = exited.ExitCode
                            },
                            cancellationToken
                        );
                        break;
                }
            }
        }
        finally
        {
            if (_processTracker != null && processId > 0)
            {
                _processTracker.UnregisterProcess(processId);
            }

            if (cancellationToken.IsCancellationRequested && processId > 0)
            {
                KillProcessTree(processId);
            }

            stopwatch.Stop();
            if (exitCode != 0)
            {
                LogWarning($"Process failed in {stopwatch.Elapsed:mm\\:ss\\.fff} with exit code {exitCode}: {_logContext}");
            }
        }
    }

    private void KillProcessTree(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        catch (Exception ex) when (ex is AggregateException or Win32Exception)
        {
            LogWarning($"Could not kill the process tree of {processId}: {ex.Message}: {_logContext}");
        }
    }

    private static async Task ProcessStandardOutputAsync(
        string data,
        JsonOutputParser jsonParser,
        ChannelWriter<ProcessOutputLine> writer,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(data))
        {
            return;
        }

        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmedLine = line.Trim();
            if (string.IsNullOrEmpty(trimmedLine))
            {
                continue;
            }

            if (jsonParser.TryParseJsonOutput(trimmedLine, out var parsedMessages))
            {
                foreach (var (text, color) in parsedMessages)
                {
                    await writer.WriteAsync(
                        new ProcessOutputLine
                        {
                            Content = text,
                            Type = ProcessOutputType.Output,
                            Color = color,
                            IsJson = true
                        },
                        cancellationToken
                    );
                }
            }
            else
            {
                await writer.WriteAsync(new ProcessOutputLine { Content = trimmedLine, Type = ProcessOutputType.Output }, cancellationToken);
            }
        }
    }

    private void LogWarning(string message)
    {
        if (_enableInternalLogging)
        {
            logger.LogWarning(message);
        }
    }

    private void LogError(string message, Exception exception = null)
    {
        if (!_enableInternalLogging)
        {
            return;
        }

        if (exception != null)
        {
            logger.LogError(message, exception);
        }
        else
        {
            logger.LogError(message);
        }
    }
}
