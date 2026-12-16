using System.Text.Json;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Core.Processes;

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
    private readonly CancellationTokenSource _updatePusherCancellationTokenSource = new();
    private readonly SemaphoreSlim _updateSemaphore = new(1);
    private ModpackBuildStep _buildStep;
    private Func<UpdateDefinition<DomainModpackBuild>, Task> _buildUpdatedCallback;
    private IUksfLogger _logger;
    private Func<Task> _stepUpdatedCallback;
    private TimeSpan _updateInterval;
    protected DomainModpackBuild Build;
    protected CancellationTokenSource CancellationTokenSource;
    protected IServiceProvider ServiceProvider;
    protected IStepLogger StepLogger;
    protected IVariablesService VariablesService;
    private IProcessCommandFactory _processCommandFactory;
    private IBuildProcessTracker _processTracker;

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
        _logger = logger;
        VariablesService = ServiceProvider.GetService<IVariablesService>();
        _processCommandFactory = ServiceProvider.GetService<IProcessCommandFactory>();
        _processTracker = ServiceProvider.GetService<IBuildProcessTracker>();
        Build = modpackBuild;
        _buildStep = modpackBuildStep;
        _buildUpdatedCallback = buildUpdatedCallback;
        _stepUpdatedCallback = stepUpdatedCallback;
        CancellationTokenSource = newCancellationTokenSource;
        StepLogger = new StepLogger(_buildStep);

        var updateInterval = VariablesService.GetVariable("BUILD_STATE_UPDATE_INTERVAL").AsDouble();
        _updateInterval = TimeSpan.FromSeconds(updateInterval);
    }

    public async Task Start()
    {
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
        StartUpdatePusher();
        _buildStep.Running = true;
        _buildStep.StartTime = DateTime.UtcNow;
        StepLogger.LogStart();
        await Update();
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
        await Update();
    }

    public async Task Process()
    {
        CancellationTokenSource.Token.ThrowIfCancellationRequested();
        StepLogger.Log("\nProcess", ColourBlue);
        await ProcessExecute();

        await Task.Delay(500, CancellationToken.None);
        await Update();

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
        return GetEnvironmentPath(Build.Environment);
    }

    internal string GetEnvironmentPath(GameEnvironment environment)
    {
        return environment switch
        {
            GameEnvironment.Release     => VariablesService.GetVariable("MODPACK_PATH_RELEASE").AsString(),
            GameEnvironment.Rc          => VariablesService.GetVariable("MODPACK_PATH_RC").AsString(),
            GameEnvironment.Development => VariablesService.GetVariable("MODPACK_PATH_DEV").AsString(),
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    internal string GetServerEnvironmentPath(GameEnvironment environment)
    {
        return environment switch
        {
            GameEnvironment.Release     => VariablesService.GetVariable("SERVER_PATH_RELEASE").AsString(),
            GameEnvironment.Rc          => VariablesService.GetVariable("SERVER_PATH_RC").AsString(),
            GameEnvironment.Development => VariablesService.GetVariable("SERVER_PATH_DEV").AsString(),
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    internal string GetEnvironmentRepoName()
    {
        return Build.Environment switch
        {
            GameEnvironment.Release     => "UKSF",
            GameEnvironment.Rc          => "UKSF-Rc",
            GameEnvironment.Development => "UKSF-Dev",
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    internal string GetBuildSourcesPath()
    {
        return VariablesService.GetVariable("BUILD_PATH_SOURCES").AsString();
    }
}
