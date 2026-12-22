using Microsoft.AspNetCore.SignalR;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;

namespace UKSF.Api.Modpack.EventHandlers;

public interface IBuildsEventHandler : IEventHandler;

public class BuildsEventHandler(IEventBus eventBus, IHubContext<ModpackHub, IModpackClient> hub, IUksfLogger logger) : IBuildsEventHandler
{
    private readonly Dictionary<string, long> _buildRevision = [];
    private readonly HashSet<string> _finished = [];
    private readonly Dictionary<string, long> _stepRevision = [];

    public void EarlyInit() { }

    public void Init()
    {
        eventBus.AsObservable().SubscribeWithAsyncNext<EventData>(Handle, logger.LogError);
    }

    private Task Handle(EventModel eventModel, EventData data)
    {
        return data switch
        {
            ModpackBuildStepEventData step => HandleBuildStepEvent(eventModel, step),
            ModpackBuildEventData build    => HandleBuildEvent(eventModel, build),
            _                              => Task.CompletedTask
        };
    }

    private Task HandleBuildStepEvent(EventModel eventModel, ModpackBuildStepEventData data)
    {
        if (data.BuildStep == null || eventModel.EventType != EventType.Update || !AcceptStep(data.BuildId, data.BuildStep))
        {
            return Task.CompletedTask;
        }

        return hub.Clients.Group(data.BuildId).ReceiveBuildStep(data.BuildStep);
    }

    private Task HandleBuildEvent(EventModel eventModel, ModpackBuildEventData data)
    {
        if (data.Build == null || eventModel.EventType is not (EventType.Add or EventType.Update) || !AcceptBuild(data.Build))
        {
            return Task.CompletedTask;
        }

        var summary = ModpackBuildSummary.From(data.Build);
        return data.Build.Environment == GameEnvironment.Development
            ? hub.Clients.All.ReceiveBuild(summary)
            : hub.Clients.All.ReceiveReleaseCandidateBuild(summary);
    }

    private bool AcceptStep(string buildId, ModpackBuildStep step)
    {
        if (step.Running && _finished.Contains(buildId))
        {
            return false;
        }

        var key = $"{buildId}:{step.Index}";
        _stepRevision.TryGetValue(key, out var known);
        var incoming = step.Revision;
        if (incoming <= 0 ? known > 0 : known > 0 && incoming < known)
        {
            return false;
        }

        if (incoming > known)
        {
            _stepRevision[key] = incoming;
        }

        return true;
    }

    private bool AcceptBuild(DomainModpackBuild build)
    {
        if (_buildRevision.TryGetValue(build.Id, out var known) && build.Revision <= known)
        {
            return false;
        }

        _buildRevision[build.Id] = build.Revision;
        if (build.Finished)
        {
            _finished.Add(build.Id);
        }

        return true;
    }
}
