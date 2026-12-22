using MassTransit;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Driver;
using UKSF.Api.ArmaMissions;
using UKSF.Api.ArmaServer;
using UKSF.Api.Backups;
using UKSF.Api.Commands;
using UKSF.Api.Context;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;
using UKSF.Api.EventHandlers;
using UKSF.Api.Integrations.Discord;
using UKSF.Api.Integrations.Instagram;
using UKSF.Api.Integrations.Teamspeak;
using UKSF.Api.Mappers;
using UKSF.Api.Middleware;
using UKSF.Api.Modpack;
using UKSF.Api.ArmaServer.Consumers;
using UKSF.Api.Modpack.WorkshopModProcessing;
using UKSF.Api.Modpack.WorkshopModProcessing.Consumers;
using UKSF.Api.Queries;
using UKSF.Api.ScheduledActions;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Hubs;

namespace UKSF.Api.Extensions;

public static class ServiceExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddUksf(IConfiguration configuration, IHostEnvironment currentEnvironment)
        {
            return services.AddSingleton(services)
                           .AddContexts()
                           .AddEventHandlers()
                           .AddServices()
                           .AddCommands()
                           .AddQueries()
                           .AddMappers()
                           .AddActions()
                           .AddMiddlewares()
                           .AddSingleton<MigrationUtility>()
                           .AddHostedService<CommandRequestHistoryIndexes>()
                           .AddComponents(configuration, currentEnvironment);
        }

        private IServiceCollection AddContexts()
        {
            return services.AddContext<IApplicationFunnelEventContext, ApplicationFunnelEventContext>()
                           .AddContext<ICommandRequestArchiveContext, CommandRequestArchiveContext>()
                           .AddCachedContext<ICommandRequestContext, CommandRequestContext>()
                           .AddCachedContext<IDischargeContext, DischargeContext>()
                           .AddCachedContext<ILoaContext, LoaContext>()
                           .AddCachedContext<ICommentThreadContext, CommentThreadContext>()
                           .AddContext<IBoardContext, BoardContext>()
                           .AddContext<IFeedbackCaptureContext, FeedbackCaptureContext>()
                           .AddContext<IFundingTransactionContext, FundingTransactionContext>();
        }

        private IServiceCollection AddEventHandlers()
        {
            return services.AddEventHandler<IUksfLoggerEventHandler, UksfLoggerEventHandler>()
                           .AddEventHandler<ILogDataEventHandler, LogDataEventHandler>()
                           .AddEventHandler<ICommandRequestEventHandler, CommandRequestEventHandler>()
                           .AddEventHandler<IAccountDataEventHandler, AccountDataEventHandler>()
                           .AddEventHandler<ICommentThreadEventHandler, CommentThreadEventHandler>()
                           .AddEventHandler<IDiscordEventHandler, DiscordEventHandler>()
                           .AddEventHandler<INotificationsEventHandler, NotificationsEventHandler>();
        }

        private IServiceCollection AddServices()
        {
            return services.AddSingleton<IBotDetectionService, BotDetectionService>()
                           .AddSingleton<ISteamLinkService, SteamLinkService>()
                           .AddSingleton(new ConnectOriginStore(TimeProvider.System))
                           .AddSingleton(new PasskeyFlowStore(TimeProvider.System))
                           .AddSingleton<IPasskeyService, PasskeyService>()
                           .AddSingleton<IAnalyticsRateLimiter, AnalyticsRateLimiter>()
                           .AddSingleton<IDataCacheService, DataCacheService>()
                           .AddTransient<ICommandRequestCompletionService, CommandRequestCompletionService>()
                           .AddTransient<ICommandRequestService, CommandRequestService>()
                           .AddTransient<ILoaService, LoaService>()
                           .AddTransient<ILoginService, LoginService>()
                           .AddTransient<IOcapEmbedTokenService, OcapEmbedTokenService>()
                           .AddTransient<IPermissionsService, PermissionsService>()
                           .AddTransient<ICommentThreadService, CommentThreadService>()
                           .AddSingleton<LiveConnections>()
                           .AddTransient<BoardAccess>()
                           .AddTransient<LiveDelivery>()
                           .AddTransient<ICommentThreadAccess, CommentThreadAccess>()
                           .AddTransient<IBoardService, BoardService>()
                           .AddSingleton<IPaypalIpnVerifier>(_ => new PaypalIpnVerifier(new SocketsHttpHandler { AllowAutoRedirect = false }))
                           .AddSingleton<FundingIndexReadiness>()
                           .AddSingleton<FundingIndexes>()
                           .AddSingleton<IFundingIndexes>(provider => provider.GetRequiredService<FundingIndexes>())
                           .AddSingleton<IFundingService, FundingService>()
                           .AddHostedService<FundingConfigurationGuard>()
                           .AddHostedService<FundingIndexes>()
                           .AddTransient<IApplicationFunnelService, ApplicationFunnelService>()
                           .AddTransient<IFeedbackCaptureService, FeedbackCaptureService>()
                           .AddHostedService<FeedbackCaptureIndexes>()
                           .AddTransient<ITrainingCategoriesService, TrainingCategoriesService>()
                           .AddHostedService<TrainingCategoryIndexes>()
                           .AddScoped<IDocumentFolderService, DocumentFolderService>()
                           .AddScoped<IDocumentService, DocumentService>()
                           .AddScoped<IDocumentPermissionsService, DocumentPermissionsService>();
        }

        private IServiceCollection AddCommands()
        {
            return services.AddTransient<IRequestPasswordResetCommand, RequestPasswordResetCommand>()
                           .AddTransient<IResetPasswordCommand, ResetPasswordCommand>()
                           .AddTransient<IConnectTeamspeakIdToAccountCommand, ConnectTeamspeakIdToAccountCommand>()
                           .AddTransient<ICreateApplicationCommand, CreateApplicationCommand>()
                           .AddTransient<ICreateCommentThreadCommand, CreateCommentThreadCommand>()
                           .AddTransient<IQualificationsUpdateCommand, QualificationsUpdateCommand>()
                           .AddTransient<IUpdateUnitCommandHandler, UpdateUnitCommandHandler>();
        }

        private IServiceCollection AddQueries()
        {
            return services.AddTransient<IGetCommandMembersPagedQuery, GetCommandMembersPagedQuery>()
                           .AddTransient<IGetPagedLoasQuery, GetPagedLoasQuery>()
                           .AddTransient<IAllNationsByAccountQuery, AllNationsByAccountQuery>()
                           .AddTransient<IGetUnitTreeQuery, GetUnitTreeQuery>()
                           .AddTransient<IGetCompletedApplicationsPagedQueryHandler, GetCompletedApplicationsPagedQueryHandler>();
        }

        private IServiceCollection AddMappers()
        {
            return services.AddTransient<ICommandMemberMapper, CommandMemberMapper>()
                           .AddTransient<ILoaMapper, LoaMapper>()
                           .AddTransient<IUnitTreeMapper, UnitTreeMapper>()
                           .AddTransient<ICompletedApplicationMapper, CompletedApplicationMapper>();
        }

        private IServiceCollection AddMiddlewares()
        {
            return services.AddSingleton<ExceptionMiddleware>().AddSingleton<CorsMiddleware>().AddSingleton<IExceptionHandler, ExceptionHandler>();
        }

        private IServiceCollection AddActions()
        {
            return services.AddSelfCreatingScheduledAction<IActionPruneLogs, ActionPruneLogs>()
                           .AddSelfCreatingScheduledAction<IActionPruneNotifications, ActionPruneNotifications>();
        }

        private IServiceCollection AddComponents(IConfiguration configuration, IHostEnvironment currentEnvironment)
        {
            return services.AddUksfShared(configuration, currentEnvironment)
                           .AddUksfAuthentication(configuration)
                           .AddUksfMassTransit(configuration)
                           .AddUksfModpack()
                           .AddUksfArmaMissions()
                           .AddUksfArmaServer()
                           .AddUksfBackups()
                           .AddUksfIntegrationDiscord()
                           .AddUksfIntegrationInstagram()
                           .AddUksfIntegrationTeamspeak()
                           .RemoveExternalHostedServicesInVerifyMode()
                           .UseCurrentNotificationPrivacy();
        }

        private IServiceCollection UseCurrentNotificationPrivacy()
        {
            services.RemoveAll<INotificationPrivacy>();
            return services.AddSingleton<INotificationPrivacy, NotificationPrivacy>();
        }

        private IServiceCollection RemoveExternalHostedServicesInVerifyMode()
        {
            var verifyMode = VerifyMode.FromEnvironment();
            return verifyMode.Enabled ? services.RemoveExternalHostedServices(verifyMode) : services;
        }

        private IServiceCollection AddUksfMassTransit(IConfiguration configuration)
        {
            var appSettings = new AppSettings();
            configuration.GetSection(nameof(AppSettings)).Bind(appSettings);

            services.AddMassTransit(x =>
                {
                    x.AddConsumer<ProcessMissionStatsBatchConsumer>(cfg => cfg.ConcurrentMessageLimit = 1);

                    const int SharedSteamCmdAllowsOneStepAtATime = 1;
                    x.AddConsumer<WorkshopModDownloadConsumer>(cfg => cfg.ConcurrentMessageLimit = SharedSteamCmdAllowsOneStepAtATime);
                    x.AddConsumer<WorkshopModCheckConsumer>(cfg => cfg.ConcurrentMessageLimit = SharedSteamCmdAllowsOneStepAtATime);
                    x.AddConsumer<WorkshopModExecuteConsumer>(cfg => cfg.ConcurrentMessageLimit = SharedSteamCmdAllowsOneStepAtATime);
                    x.AddConsumer<WorkshopModUninstallConsumer>(cfg => cfg.ConcurrentMessageLimit = SharedSteamCmdAllowsOneStepAtATime);
                    x.AddConsumer<WorkshopModCleanupConsumer>(cfg => cfg.ConcurrentMessageLimit = SharedSteamCmdAllowsOneStepAtATime);

                    x.AddSagaStateMachine<WorkshopModStateMachine, WorkshopModInstanceState>()
                     .MongoDbRepository(r =>
                         {
                             r.Connection = appSettings.ConnectionStrings.Database;
                             r.DatabaseName = MongoUrl.Create(appSettings.ConnectionStrings.Database).DatabaseName;
                             r.CollectionName = "workshopModSagas";
                         }
                     );

                    x.UsingInMemory((context, cfg) =>
                        {
                            cfg.ConfigureEndpoints(context);
                            cfg.UseInMemoryOutbox(context);
                        }
                    );

                    x.Configure<MassTransitHostOptions>(options =>
                        {
                            options.WaitUntilStarted = true;
                            options.StopTimeout = TimeSpan.FromSeconds(5);
                            options.ConsumerStopTimeout = TimeSpan.FromSeconds(2);
                        }
                    );
                }
            );

            return services;
        }
    }

    extension(IEndpointRouteBuilder builder)
    {
        public void AddUksfSignalr()
        {
            builder.MapHub<AdminHub>($"/hub/{AdminHub.EndPoint}");
            builder.MapHub<UtilityHub>($"/hub/{UtilityHub.EndPoint}");
            builder.MapHub<CommandRequestsHub>($"/hub/{CommandRequestsHub.EndPoint}");
            builder.MapHub<CommentThreadHub>($"/hub/{CommentThreadHub.EndPoint}");
            builder.MapHub<BoardHub>($"/hub/{BoardHub.EndPoint}");
        }
    }
}
