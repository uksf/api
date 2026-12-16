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
    private readonly Dictionary<string, int> _phase = [];
    private readonly Dictionary<string, long> _stepRevision = [];

    public void EarlyInit() { }

    public void Init()
    {
        eventBus.AsObservable().SubscribeWithAsyncNext<ModpackBuildEventData>(HandleBuildEvent, logger.LogError);
        eventBus.AsObservable().SubscribeWithAsyncNext<ModpackBuildStepEventData>(HandleBuildStepEvent, logger.LogError);
    }

    private async Task HandleBuildStepEvent(EventModel eventModel, ModpackBuildStepEventData data)
    {
        if (data.BuildStep == null)
        {
            return;
        }

        if (eventModel.EventType == EventType.Update && AcceptStep(data.BuildId, data.BuildStep))
        {
            await hub.Clients.Group(data.BuildId).ReceiveBuildStep(data.BuildStep);
        }
    }

    private async Task HandleBuildEvent(EventModel eventModel, ModpackBuildEventData data)
    {
        if (data.Build == null || eventModel.EventType is not (EventType.Add or EventType.Update))
        {
            return;
        }

        var summary = ModpackBuildSummary.From(data.Build);
        if (!AcceptBuild(summary))
        {
            return;
        }

        if (data.Build.Environment == GameEnvironment.Development)
        {
            await hub.Clients.All.ReceiveBuild(summary);
        }
        else
        {
            await hub.Clients.All.ReceiveReleaseCandidateBuild(summary);
        }
    }

    private bool AcceptStep(string buildId, ModpackBuildStep step)
    {
        lock (_stepRevision)
        {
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
    }

    private bool AcceptBuild(ModpackBuildSummary summary)
    {
        lock (_phase)
        {
            _phase.TryGetValue(summary.Id, out var known);
            var incoming = summary.Finished ? 2 :
                summary.Running             ? 1 : 0;
            if (incoming < known)
            {
                return false;
            }

            _phase[summary.Id] = incoming;
            return true;
        }
    }
}
