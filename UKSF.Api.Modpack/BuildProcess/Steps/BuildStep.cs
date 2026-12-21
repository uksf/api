using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

public interface IBuildStep
{
    void Init(
        IServiceProvider serviceProvider,
        IUksfLogger logger,
        DomainModpackBuild modpackBuild,
        ModpackBuildStep modpackBuildStep,
        Func<UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
        Func<Task> stepUpdatedCallback,
        CancellationTokenSource cancellationTokenSource
    );

    Task Start();
    bool CheckGuards();
    Task Setup();
    Task Process();
    Task Succeed();
    Task Fail(Exception exception);
    Task Cancel();
    void Warning(string message);
    Task Skip();
}

public class BuildStep : IBuildStep
{
    private const string ColourBlue = "#0c78ff";
    private ModpackBuildStep _buildStep;
    private Func<UpdateDefinition<DomainModpackBuild>, Task> _buildUpdatedCallback;
    private IProcessCommandFactory _processCommandFactory;
    private IBuildProcessTracker _processTracker;
    private BuildStepUpdatePusher _updatePusher;
    protected DomainModpackBuild Build;
    protected CancellationTokenSource CancellationTokenSource;
    protected IServiceProvider ServiceProvider;
    protected IStepLogger StepLogger;
    protected IVariablesService VariablesService;

    public void Init(
        IServiceProvider newServiceProvider,
        IUksfLogger logger,
        DomainModpackBuild modpackBuild,
        ModpackBuildStep modpackBuildStep,
        Func<UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
        Func<Task> stepUpdatedCallback,
        CancellationTokenSource newCancellationTokenSource
    )
    {
        ServiceProvider = newServiceProvider;
        VariablesService = ServiceProvider.GetService<IVariablesService>();
        _processCommandFactory = ServiceProvider.GetService<IProcessCommandFactory>();
        _processTracker = ServiceProvider.GetService<IBuildProcessTracker>();
        Build = modpackBuild;
        _buildStep = modpackBuildStep;
        _buildUpdatedCallback = buildUpdatedCallback;
        CancellationTokenSource = newCancellationTokenSource;
        StepLogger = new StepLogger(_buildStep);

        var updateInterval = TimeSpan.FromSeconds(VariablesService.GetVariable("BUILD_STATE_UPDATE_INTERVAL").AsDouble());
        _updatePusher = new BuildStepUpdatePusher(_buildStep, stepUpdatedCallback, CancellationTokenSource.Token, updateInterval, logger);
    }

    public async Task Start()
    {
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
        _updatePusher.Start();
        _buildStep.Running = true;
        _buildStep.StartTime = DateTime.UtcNow;
        StepLogger.LogStart();
        await _updatePusher.Update();
    }

    public virtual bool CheckGuards()
    {
        return true;
    }

    public async Task Setup()
    {
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
        StepLogger.Log("\nSetup", ColourBlue);
        await SetupExecute();
        await _updatePusher.Update();
    }

    public async Task Process()
    {
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
        StepLogger.Log("\nProcess", ColourBlue);
        await ProcessExecute();
        await _updatePusher.Update();
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
    }

    public async Task Succeed()
    {
        StepLogger.LogSuccess();
        if (_buildStep.BuildResult != ModpackBuildResult.Warning)
        {
            _buildStep.BuildResult = ModpackBuildResult.Success;
        }

        await Stop();
    }

    public async Task Fail(Exception exception)
    {
        StepLogger.LogError(exception);
        _buildStep.BuildResult = ModpackBuildResult.Failed;
        await Stop();
    }

    public async Task Cancel()
    {
        StepLogger.LogCancelled();
        _buildStep.BuildResult = ModpackBuildResult.Cancelled;
        await Stop();
    }

    public void Warning(string message)
    {
        StepLogger.LogWarning(message);
        _buildStep.BuildResult = ModpackBuildResult.Warning;
    }

    public async Task Skip()
    {
        StepLogger.LogSkipped();
        _buildStep.BuildResult = ModpackBuildResult.Skipped;
        await Stop();
    }

    protected virtual Task SetupExecute()
    {
        StepLogger.Log("---");
        return Task.CompletedTask;
    }

    protected virtual Task ProcessExecute()
    {
        StepLogger.Log("---");
        return Task.CompletedTask;
    }

    internal string GetBuildEnvironmentPath()
    {
        return BuildEnvironmentPaths.GetEnvironmentPath(VariablesService, Build.Environment);
    }

    internal string GetEnvironmentPath(GameEnvironment environment)
    {
        return BuildEnvironmentPaths.GetEnvironmentPath(VariablesService, environment);
    }

    internal string GetServerEnvironmentPath(GameEnvironment environment)
    {
        return BuildEnvironmentPaths.GetServerEnvironmentPath(VariablesService, environment);
    }

    internal string GetEnvironmentRepoName()
    {
        return BuildEnvironmentPaths.GetEnvironmentRepoName(Build.Environment);
    }

    internal string GetBuildSourcesPath()
    {
        return BuildEnvironmentPaths.GetBuildSourcesPath(VariablesService);
    }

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
                    if (!errorFilter.ShouldIgnoreError(outputLine.Content))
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

    internal async Task SetEnvironmentVariable(string key, object value)
    {
        Build.EnvironmentVariables[key] = value;
        await _buildUpdatedCallback(Builders<DomainModpackBuild>.Update.Set(x => x.EnvironmentVariables, Build.EnvironmentVariables));
    }

    internal T GetEnvironmentVariable<T>(string key)
    {
        if (Build.EnvironmentVariables.TryGetValue(key, out var variable))
        {
            return (T)variable;
        }

        return default;
    }

    private async Task Stop()
    {
        _buildStep.Running = false;
        _buildStep.Finished = true;
        _buildStep.EndTime = DateTime.UtcNow;

        await _updatePusher.StopAndFinalUpdate();
        _updatePusher.Dispose();
    }
}
