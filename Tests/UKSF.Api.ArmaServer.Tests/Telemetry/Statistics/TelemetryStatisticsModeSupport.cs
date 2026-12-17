using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Consumers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

internal static class TelemetryStatisticsModeSupport
{
    internal static Mock<IMissionStatsService> StatsThatAcceptABatch()
    {
        var stats = new Mock<IMissionStatsService>();
        stats.Setup(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
             .ReturnsAsync(new MissionSession { Id = "session-1", SessionId = "run" });
        stats.Setup(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>())).Returns(Task.CompletedTask);
        return stats;
    }

    internal static ConsumeContext<ProcessMissionStatsBatch> Batch()
    {
        var context = new Mock<ConsumeContext<ProcessMissionStatsBatch>>();
        context.SetupGet(x => x.Message)
        .Returns(
            new ProcessMissionStatsBatch
            {
                SessionId = "run",
                Mission = "op",
                Map = "Altis",
                ReceivedAt = new DateTime(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc),
                Events =
                [
                    """{"type":"shot","uid":"P1","weapon":"arifle_MX_F","ammo":"B_65x39_Caseless","category":"ballistic"}"""
                ]
            }
        );
        context.SetupGet(x => x.CancellationToken).Returns(CancellationToken.None);
        return context.Object;
    }

    internal static GameServerEvent Event(string type, params (string Key, object Value)[] extra)
    {
        var data = new Dictionary<string, object>
        {
            ["sessionId"] = "run",
            ["mission"] = "op",
            ["map"] = "Altis",
            ["enqueueAt"] = "2026-12-17T21:00:00.000Z"
        };
        foreach (var (key, value) in extra) data[key] = value;
        return new GameServerEvent
        {
            Type = type,
            ApiPort = 2303,
            Data = data
        };
    }
}

internal sealed class MutableProvider : ConfigurationProvider
{
    public MutableSource Source { get; } = new();

    public MutableProvider() => Source.Provider = this;

    public void Put(string key, string value)
    {
        Data[key] = value;
        OnReload();
    }
}

internal sealed class MutableSource : IConfigurationSource
{
    public MutableProvider Provider { get; set; }
    public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
}
