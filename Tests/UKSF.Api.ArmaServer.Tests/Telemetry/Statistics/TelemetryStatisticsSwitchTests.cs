using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.Consumers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Services.StatsEventProcessors;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryStatisticsSwitchTests
{
    [Fact]
    public async Task Enabled_statistics_drop_the_legacy_batch_and_a_missing_setting_still_processes_it()
    {
        var service = new Mock<IMissionStatsService>();
        var raw = new Mock<IRawEventStore>();
        var processor = new Mock<IStatsEventProcessor>();
        processor.Setup(x => x.EventType).Returns("shot");
        service.Setup(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
               .ReturnsAsync(new MissionSession { Id = "session-1", SessionId = "run" });
        service.Setup(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>())).Returns(Task.CompletedTask);
        raw.Setup(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>())).Returns(Task.CompletedTask);
        var enabled = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { [TelemetryStatisticsWorker.EnabledKey] = "true" })
                                                .Build();
        var off = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { [TelemetryStatisticsWorker.EnabledKey] = "false" }).Build();
        var dropped = new ProcessMissionStatsBatchConsumer(
            service.Object,
            raw.Object,
            [processor.Object],
            new Mock<IUksfLogger>().Object,
            new TelemetryStatisticsMode(enabled)
        );
        var explicitOff = new ProcessMissionStatsBatchConsumer(
            service.Object,
            raw.Object,
            [processor.Object],
            new Mock<IUksfLogger>().Object,
            new TelemetryStatisticsMode(off)
        );
        var missing = new ProcessMissionStatsBatchConsumer(
            service.Object,
            raw.Object,
            [processor.Object],
            new Mock<IUksfLogger>().Object,
            new TelemetryStatisticsMode(new ConfigurationBuilder().Build())
        );

        await dropped.Consume(Batch());
        await explicitOff.Consume(Batch());
        await missing.Consume(Batch());

        service.Verify(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()), Times.Exactly(2));
        raw.Verify(x => x.StoreAsync("run", It.IsAny<List<BsonDocument>>()), Times.Exactly(2));
        processor.Verify(x => x.ProcessForPlayer(It.IsAny<BsonDocument>(), It.IsAny<PlayerMissionStats>()), Times.Exactly(2));
    }

    private static ConsumeContext<ProcessMissionStatsBatch> Batch()
    {
        var context = new Mock<ConsumeContext<ProcessMissionStatsBatch>>();
        context.SetupGet(x => x.Message)
        .Returns(
            new ProcessMissionStatsBatch
            {
                SessionId = "run",
                Mission = "mission",
                Map = "map",
                ReceivedAt = new DateTime(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc),
                Events = ["""{"type":"shot","uid":"P1"}"""]
            }
        );
        context.SetupGet(x => x.CancellationToken).Returns(CancellationToken.None);
        return context.Object;
    }
}
