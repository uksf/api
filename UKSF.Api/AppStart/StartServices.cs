using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Extensions;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.ScheduledActions;
using UKSF.Api.Core.Services;
using UKSF.Api.EventHandlers;
using UKSF.Api.Integrations.Discord.Services;
using UKSF.Api.Integrations.Teamspeak.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Services;

namespace UKSF.Api.AppStart;

public static class StartServices
{
    extension(IServiceProvider serviceProvider)
    {
        public void StartUksfServices()
        {
            foreach (var handler in serviceProvider.GetRequiredService<IEnumerable<IEventHandler>>())
            {
                handler.EarlyInit();
            }

            serviceProvider.RunStartupMigrations();
            serviceProvider.GetRequiredService<IDataCacheService>().RefreshCachedData();

            serviceProvider.GetRequiredService<IScheduledActionFactory>()
                           .RegisterScheduledActions(serviceProvider.GetRequiredService<IEnumerable<IScheduledAction>>());
            serviceProvider.CreateSelfScheduledJobs();

            serviceProvider.GetRequiredService<IBuildStepService>().RegisterBuildSteps();
            foreach (var handler in serviceProvider.GetRequiredService<IEnumerable<IEventHandler>>())
            {
                handler.Init();
            }

            serviceProvider.StartIntegrations();
        }

        public void RunStartupMigrations()
        {
            if (serviceProvider.GetRequiredService<VerifyMode>().Enabled)
            {
                Console.Out.WriteLine(VerifyModeServices.DatabaseDescription(serviceProvider.GetRequiredService<IMongoDatabase>()));
                var overrides = serviceProvider.GetRequiredService<FeatureOverrides>();
                if (overrides.ForcedOn.Count > 0)
                {
                    Console.Out.WriteLine(VerifyModeServices.ForcedFeaturesDescription(overrides));
                }

                Console.Out.WriteLine("verify mode: database migrations are not run");
                return;
            }

            serviceProvider.GetRequiredService<MigrationUtility>().RunMigrations().Wait(TimeSpan.FromMinutes(5));
        }

        public void CreateSelfScheduledJobs()
        {
            if (serviceProvider.GetRequiredService<VerifyMode>().Enabled)
            {
                return;
            }

            var actions = serviceProvider.GetRequiredService<IEnumerable<ISelfCreatingScheduledAction>>();
            Task.WhenAll(actions.Select(x => x.CreateSelf())).GetAwaiter().GetResult();
        }

        public void StartIntegrations()
        {
            if (serviceProvider.GetRequiredService<VerifyMode>().Enabled)
            {
                Console.Out.WriteLine("verify mode: Teamspeak, Discord, the scheduler and queued builds are not started");
                return;
            }

            serviceProvider.GetRequiredService<ITeamspeakManagerService>().Start();
            serviceProvider.GetRequiredService<IDiscordActivationService>().Activate();
            serviceProvider.GetRequiredService<ISchedulerService>().Load();

            serviceProvider.StartBuildQueue(TimeSpan.FromSeconds(30));
        }

        public Task StartBuildQueue(TimeSpan cleanupDeadline)
        {
            var logger = serviceProvider.GetRequiredService<IUksfLogger>();
            var queue = RunQueuedBuildsAfterCleanup(serviceProvider.GetRequiredService<IBuildsService>().CancelInterruptedBuilds());
            if (!queue.Wait(cleanupDeadline))
            {
                logger.LogInfo("build queue starts after interrupted build cleanup finishes");
            }

            return queue;

            async Task RunQueuedBuildsAfterCleanup(Task cleanup)
            {
                try
                {
                    await cleanup;
                }
                catch (Exception exception)
                {
                    logger.LogError("Interrupted build cleanup failed; the build queue was not started", exception);
                    return;
                }

                using var scope = serviceProvider.CreateScope();
                scope.ServiceProvider.GetRequiredService<IModpackService>().RunQueuedBuilds();
            }
        }

        public void StopUksfServices()
        {
            serviceProvider.GetRequiredService<IBuildQueueService>().CancelAll().Wait(TimeSpan.FromSeconds(30));
            Console.Out.WriteLine("stopped builds");

            serviceProvider.StopIntegrations();

            serviceProvider.GetRequiredService<IUksfLoggerEventHandler>().FlushAsync().Wait(TimeSpan.FromSeconds(10));
            Console.Out.WriteLine("flushed logs");
        }

        public void StopIntegrations()
        {
            if (serviceProvider.GetRequiredService<VerifyMode>().Enabled)
            {
                return;
            }

            serviceProvider.GetRequiredService<ITeamspeakManagerService>().Stop();
            Console.Out.WriteLine("stopped ts");

            serviceProvider.GetRequiredService<IDiscordActivationService>().Deactivate().Wait(TimeSpan.FromSeconds(5));
            Console.Out.WriteLine("stopped discord");
        }
    }
}
