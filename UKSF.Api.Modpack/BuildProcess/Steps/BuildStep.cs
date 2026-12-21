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

public partial class BuildStep : IBuildStep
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
        await Task.Delay(500, CancellationToken.None);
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

    private async Task Stop()
    {
        _buildStep.Running = false;
        _buildStep.Finished = true;
        _buildStep.EndTime = DateTime.UtcNow;

        await _updatePusher.StopAndFinalUpdate();
        _updatePusher.Dispose();
    }
}
