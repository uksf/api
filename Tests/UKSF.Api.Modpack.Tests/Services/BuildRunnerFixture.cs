using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class BuildRunnerFixture : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();

    public BuildRunnerFixture()
    {
        Database = new MongoClient(_runner.ConnectionString).GetDatabase($"runner-{ObjectId.GenerateNewId()}");
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(true);
        Context = new BuildsContext(new MongoCollectionFactory(Database), new Mock<IEventBus>().Object, variables.Object);
        Builds = new BuildsService(
            Context,
            Steps.Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            Tracker.Object,
            Logger.Object
        );
    }

    public IMongoDatabase Database { get; }
    public BuildsContext Context { get; }
    public BuildsService Builds { get; }
    public Mock<IBuildStepService> Steps { get; } = new();
    public Mock<IBuildProcessTracker> Tracker { get; } = new();
    public Mock<IUksfLogger> Logger { get; } = new();

    public void Dispose() => _runner.Dispose();

    public BuildProcessorService Processor(IBuildsService builds = null) =>
        new(new Mock<IServiceProvider>().Object, Steps.Object, builds ?? Builds, Logger.Object);

    public void Resolve(params ScriptedStep[] steps)
    {
        foreach (var step in steps)
        {
            Steps.Setup(x => x.ResolveBuildStep(step.Name)).Returns(step);
        }
    }

    public ModpackService Modpack(IBuildQueueService queue, IBuildsService builds = null) =>
        new(
            new Mock<IReleasesContext>().Object,
            Context,
            new Mock<IReleaseService>().Object,
            builds ?? Builds,
            queue,
            new Mock<IGithubService>().Object,
            new Mock<IVersionService>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IHubContext<ModpackHub, IModpackClient>>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IGitService>().Object,
            new Mock<IWorkshopModsService>().Object,
            Logger.Object
        );

    public async Task<DomainModpackBuild> Seed(params string[] stepNames)
    {
        var steps = new List<ModpackBuildStep>();
        for (var index = 0; index < stepNames.Length; index++)
        {
            steps.Add(new ModpackBuildStep(stepNames[index]) { Index = index });
        }

        var build = new DomainModpackBuild
        {
            Version = "5.0.0",
            BuildNumber = 3,
            Environment = GameEnvironment.Development,
            Commit = new GithubCommit { After = "sha", Branch = "None" },
            Steps = steps
        };
        await Context.Add(build);
        return build;
    }

    public async Task<DomainModpackBuild> Stored(string id) =>
        await Database.GetCollection<DomainModpackBuild>("modpackBuilds").Find(x => x.Id == id).FirstOrDefaultAsync();

    public async Task<DomainModpackBuild> WaitFinished(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var stored = await Stored(id);
            if (stored.Finished)
            {
                return stored;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, $"{id} was never finished; stored step running: {stored.Steps[0].Running}");
            await Task.Delay(50);
        }
    }
}

public sealed class ScriptedStep(string name, Func<CancellationToken, Task> process) : IBuildStep
{
    private ModpackBuildStep _step;
    private Func<Task> _commit;
    private CancellationTokenSource _token;

    public string Name { get; } = name;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<string> FinalWriteErrors { get; } = [];
    public bool WarnOnProcess { get; init; }
    public Exception FailError { get; init; }

    public static ScriptedStep UntilCancelled(string name) => new(name, token => Task.Delay(Timeout.Infinite, token));

    public void Init(
        IServiceProvider serviceProvider,
        IUksfLogger logger,
        DomainModpackBuild modpackBuild,
        ModpackBuildStep modpackBuildStep,
        Func<MongoDB.Driver.UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
        Func<Task> stepUpdatedCallback,
        CancellationTokenSource cancellationTokenSource
    )
    {
        _step = modpackBuildStep;
        _commit = stepUpdatedCallback;
        _token = cancellationTokenSource;
    }

    public Task Start()
    {
        _step.Running = true;
        return _commit();
    }

    public bool CheckGuards() => true;
    public Task Setup() => Task.CompletedTask;

    public async Task Process()
    {
        if (WarnOnProcess)
        {
            Warning("warned");
        }

        Entered.TrySetResult();
        await process(_token.Token);
    }

    public Task Succeed() => Finish(_step.BuildResult == ModpackBuildResult.Warning ? ModpackBuildResult.Warning : ModpackBuildResult.Success);

    public Task Fail(Exception exception)
    {
        if (FailError is not null)
        {
            throw FailError;
        }

        return Finish(ModpackBuildResult.Failed);
    }

    public Task Cancel() => Finish(ModpackBuildResult.Cancelled);
    public void Warning(string message) => _step.BuildResult = ModpackBuildResult.Warning;
    public Task Skip() => Finish(ModpackBuildResult.Skipped);

    private async Task Finish(ModpackBuildResult result)
    {
        _step.Running = false;
        _step.Finished = true;
        _step.BuildResult = result;
        try
        {
            await _commit();
        }
        catch (Exception exception)
        {
            FinalWriteErrors.Add(exception.Message);
        }
    }
}
