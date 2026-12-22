using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using UKSF.Api.ArmaServer.Commands;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Queries;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Npc.Observability;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services.StatsEventProcessors;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer;

public static class ApiArmaServerExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddUksfArmaServer()
        {
            JsonElementSerializerRegistration.Register(static serializer => BsonSerializer.TryRegisterSerializer(serializer));
            PersistenceBsonClassMaps.Register();

            return services.AddContexts()
                           .AddHostedService<TelemetryStartup>()
                           .AddHostedService<TelemetryStatisticsWorker>()
                           .AddServices()
                           .AddCommands()
                           .AddQueries()
                           .AddActions()
                           .AddHostedService<MissionStatsIndexes>()
                           .AddHostedService<DevRunIndexes>()
                           .AddHostedService<NpcIndexes>()
                           .AddHostedService<NpcVoiceReconciler>()
                           .AddHostedService<NpcMoodGenWorker>()
                           .AddHostedService<NpcWarmKeeper>()
                           .AddHostedService<NpcTraceWriter>()
                           .AddHostedService<NpcTraceMaintenance>()
                           .AddSingleton<IResourceStore, ResourceStore>()
                           .AddSingleton<IResourceRunSummaryStore, ResourceRunSummaryStore>()
                           .AddSingleton<IResourceServerState, ResourceServerState>()
                           .AddSingleton<ResourcePublisher>()
                           .AddSingleton<ResourceMonitorService>()
                           .AddSingleton<IResourceMonitor>(provider => provider.GetRequiredService<ResourceMonitorService>())
                           .AddHostedService(provider => provider.GetRequiredService<ResourceMonitorService>());
        }

        private IServiceCollection AddContexts()
        {
            return services.AddContext<IGameServersContext, GameServersContext>()
                           .AddContext<IMissionSessionsContext, MissionSessionsContext>()
                           .AddContext<IMissionStatsEventsSamplerContext, MissionStatsEventsSamplerContext>()
                           .AddContext<IMissionStatsEventsCombatContext, MissionStatsEventsCombatContext>()
                           .AddContext<IMissionStatsEventsLifecycleContext, MissionStatsEventsLifecycleContext>()
                           .AddContext<IPlayerMissionStatsContext, PlayerMissionStatsContext>()
                           .AddContext<IMissionStatsContext, MissionStatsContext>()
                           .AddContext<IPersistenceSessionsContext, PersistenceSessionsContext>()
                           .AddContext<IGameDataExportsContext, GameDataExportsContext>()
                           .AddContext<IDevRunsContext, DevRunsContext>()
                           .AddContext<INpcSessionsContext, NpcSessionsContext>()
                           .AddContext<INpcAudioClipsContext, NpcAudioClipsContext>()
                           .AddContext<INpcVoicesContext, NpcVoicesContext>()
                           .AddContext<INpcVoiceJobsContext, NpcVoiceJobsContext>()
                           .AddCachedContext<ICampaignsContext, CampaignsContext>()
                           .AddCachedContext<IOperationsContext, OperationsContext>()
                           .AddCachedContext<ICampaignMissionsContext, CampaignMissionsContext>()
                           .AddCachedContext<IIntelPagesContext, IntelPagesContext>()
                           .AddContext<ITerrainsContext, TerrainsContext>();
        }

        private IServiceCollection AddServices()
        {
            return services.AddSingleton<ITelemetryIndex, TelemetryIndex>()
                           .AddSingleton<TelemetryService>()
                           .AddSingleton<TelemetryStatisticsMode>()
                           .AddSingleton<TelemetryStatisticsStore>()
                           .AddSingleton(provider => new TelemetryStatisticsPass(
                                             provider.GetRequiredService<TelemetryStatisticsStore>(),
                                             () => provider.GetRequiredService<TelemetryService>().Archive,
                                             provider.GetRequiredService<IUksfLogger>()
                                         )
                           )
                           .AddSingleton<IGameServersService, GameServersService>()
                           .AddSingleton<IGameServerLifecycleReader, GameServerLifecycleReader>()
                           .AddSingleton<IGameServerLifecycleReports, GameServerLifecycleReports>()
                           .AddSingleton<IMissionsService, MissionsService>()
                           .AddSingleton<IPersistenceSessionsService, PersistenceSessionsService>()
                           .AddSingleton<ILogSubscriptionService, LogSubscriptionService>()
                           .AddSingleton<IGameServerHelpers, GameServerHelpers>()
                           .AddSingleton<IRptLogService, RptLogService>()
                           .AddSingleton<ISteamCmdService, SteamCmdService>()
                           .AddSingleton<IRawEventStore, RawEventStore>()
                           .AddTransient<IMissionStatsService, MissionStatsService>()
                           .AddTransient<IStatsEventProcessor, ShotEventProcessor>()
                           .AddTransient<IStatsEventProcessor, HitEventProcessor>()
                           .AddTransient<IStatsEventProcessor, KillEventProcessor>()
                           .AddTransient<IStatsEventProcessor, DamageEventProcessor>()
                           .AddTransient<IStatsEventProcessor, DamageReceivedEventProcessor>()
                           .AddTransient<IStatsEventProcessor, SamplerBatchEventProcessor>()
                           .AddTransient<IStatsEventProcessor, ExplosivePlacedEventProcessor>()
                           .AddTransient<IStatsEventProcessor, UnconsciousEventProcessor>()
                           .AddTransient<IStatsEventProcessor, CardiacArrestEventProcessor>()
                           .AddTransient<IStatsEventProcessor, ComaEventProcessor>()
                           .AddTransient<IPerformanceService, PerformanceService>()
                           .AddScoped<IGameServerEventHandler, GameServerEventHandler>()
                           .AddSingleton<IGameServerProcessManager, GameServerProcessManager>()
                           .AddSingleton<ISyntheticServerLauncher, SyntheticServerLauncher>()
                           .AddSingleton<IGameDataExportProcessLauncher, GameDataExportProcessLauncher>()
                           .AddSingleton<IArmaSyntheticLaunchGate, ArmaSyntheticLaunchGate>()
                           .AddSingleton<IGameDataExportService, GameDataExportService>()
                           .AddSingleton<IDevRunLauncher, DevRunLauncher>()
                           .AddSingleton<IDevRunService, DevRunService>()
                           .AddHostedService<GameServerProcessManagerStartup>()
                           .AddHostedService<GameDataExportRecoveryStartup>()
                           .AddHostedService<SyntheticRunRecoveryStartup>()
                           .AddSingleton<INpcAudioStore, NpcAudioStore>()
                           .AddSingleton<INpcVoiceStore, NpcVoiceStore>()
                           .AddSingleton<IClacksClient, ClacksClient>()
                           .AddSingleton<NpcBrainService>()
                           .AddSingleton<INpcJevClient, NpcJevClient>()
                           .AddSingleton<NpcTraceRecorder>()
                           .AddSingleton<INpcTraceRecorder>(provider => provider.GetRequiredService<NpcTraceRecorder>())
                           .AddSingleton<INpcTraceSink, MongoNpcTraceSink>()
                           .AddSingleton<INpcTraceMissions, NpcTraceMissions>()
                           .AddSingleton<NpcGuardedJevBrain>()
                           .AddSingleton<NpcPlainJevBrain>()
                           .AddSingleton<INpcBrainClient, NpcJevBrainClient>()
                           .AddSingleton<IGameServerCommandSender, GameServerCommandSender>()
                           .AddSingleton<INpcBrokerService, NpcBrokerService>()
                           .AddTransient<IOperationsService, OperationsService>()
                           .AddTransient<ICampaignMissionsService, CampaignMissionsService>()
                           .AddTransient<IMissionAoService, MissionAoService>()
                           .AddTransient<ITerrainGazetteer, TerrainGazetteer>()
                           .AddSingleton<IMissionFileAoCache, MissionFileAoCache>()
                           .AddTransient<IMissionFileAoService, MissionFileAoService>()
                           .AddTransient<IMissionSessionCaptureService, MissionSessionCaptureService>()
                           .AddTransient<IGameServerLaunchService, GameServerLaunchService>();
        }

        private IServiceCollection AddCommands()
        {
            return services.AddTransient<IUpdateServerInfrastructureCommand, UpdateServerInfrastructureCommand>();
        }

        private IServiceCollection AddQueries()
        {
            return services.AddTransient<IGetLatestServerInfrastructureQuery, GetLatestServerInfrastructureQuery>()
                           .AddTransient<IGetCurrentServerInfrastructureQuery, GetCurrentServerInfrastructureQuery>()
                           .AddTransient<IGetInstalledServerInfrastructureQuery, GetInstalledServerInfrastructureQuery>();
        }

        private IServiceCollection AddActions()
        {
            return services.AddSelfCreatingScheduledAction<IActionCheckForServerUpdate, ActionCheckForServerUpdate>()
                           .AddSelfCreatingScheduledAction<IActionCleanupRunningServers, ActionCleanupRunningServers>()
                           .AddSelfCreatingScheduledAction<IActionLaunchDueMissions, ActionLaunchDueMissions>();
        }
    }

    extension(IEndpointRouteBuilder builder)
    {
        public void AddUksfArmaServerSignalr()
        {
            builder.MapHub<ServersHub>($"/hub/{ServersHub.EndPoint}");
            builder.MapHub<ResourcesHub>($"/hub/{ResourcesHub.EndPoint}");
        }
    }
}
