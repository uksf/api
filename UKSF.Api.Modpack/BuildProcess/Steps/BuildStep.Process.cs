using System.Text.Json;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

public partial class BuildStep
{
    protected async Task<List<string>> RunProcess(
        string workingDirectory,
        string executable,
        string args,
        int timeout,
        bool log = false,
        bool suppressOutput = false,
        bool raiseErrors = true,
        bool errorSilently = false,
        List<string> errorExclusions = null,
        string ignoreErrorGateClose = "",
        string ignoreErrorGateOpen = "",
        bool redirectStderrToOutput = false
    )
    {
        List<string> results = [];
        var errorFilter = new ErrorFilter
        {
            ErrorExclusions = errorExclusions ?? [],
            IgnoreErrorGateOpen = ignoreErrorGateOpen,
            IgnoreErrorGateClose = ignoreErrorGateClose
        };

        var command = _processCommandFactory.CreateCommand(executable, workingDirectory, args)
                                            .WithProcessId(Build?.Id)
                                            .WithTimeout(TimeSpan.FromMilliseconds(timeout))
                                            .WithLogging(log)
                                            .WithProcessTracker(_processTracker)
                                            .WithRedirectStderrToOutput(redirectStderrToOutput);

        Exception delayedException = null;
        var processExitCode = 0;

        await foreach (var outputLine in BuildStepProcessRead.Execute(command, CancellationTokenSource.Token))
        {
            results.Add(outputLine.Content);

            switch (outputLine.Type)
            {
                case ProcessOutputType.Output:

                    if (!suppressOutput)
                    {
                        if (outputLine.IsJson && !string.IsNullOrEmpty(outputLine.Color))
                        {
                            StepLogger.Log(outputLine.Content, outputLine.Color);
                        }
                        else
                        {
                            StepLogger.Log(outputLine.Content);
                        }
                    }

                    break;

                case ProcessOutputType.Error:
                    var shouldIgnoreError = errorFilter.ShouldIgnoreError(outputLine.Content);

                    if (!shouldIgnoreError)
                    {
                        if (!errorSilently)
                        {
                            StepLogger.LogErrorContent(outputLine.Content);
                        }

                        if (raiseErrors)
                        {
                            delayedException = outputLine.Exception ?? new Exception(outputLine.Content);
                        }
                    }

                    break;

                case ProcessOutputType.ProcessCompleted: processExitCode = outputLine.ExitCode; break;

                case ProcessOutputType.ProcessCancelled: throw new OperationCanceledException("Process execution was cancelled", outputLine.Exception);
            }
        }

        if (processExitCode != 0 && raiseErrors)
        {
            throw new Exception($"Process failed with exit code {processExitCode}");
        }

        if (delayedException != null)
        {
            throw delayedException;
        }

        return results;
    }

    internal Task SetEnvironmentVariable(string key, object value)
    {
        Build.EnvironmentVariables[key] = value;
        return _buildUpdatedCallback(Builders<DomainModpackBuild>.Update.Set(x => x.EnvironmentVariables, Build.EnvironmentVariables));
    }

    internal T GetEnvironmentVariable<T>(string key)
    {
        if (Build.EnvironmentVariables.TryGetValue(key, out var variable))
        {
            return (T)variable;
        }

        return default;
    }
}
