using System;
using System.Collections.Generic;
using System.Threading;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ReadingRevisionRaceTests
{
    [Fact]
    public void An_older_read_that_finishes_after_a_newer_read_does_not_take_a_higher_revision()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var calls = 0;
        var servers = new Mock<IGameServersContext>();
        servers.Setup(x => x.Get())
               .Returns(() =>
                   {
                       var call = Interlocked.Increment(ref calls);
                       if (call == 1)
                       {
                           entered.Set();
                           if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("older ReadRunning was not released within 5s");
                           return Servers(1, "older");
                       }

                       return Servers(182, "newer");
                   }
               );
        var state = new ResourceServerState(servers.Object, new Mock<IMongoDatabase>().Object);
        ServerReading older = null;
        ServerReading newer = null;
        var first = new Thread(() => older = state.Current()) { IsBackground = true, Name = "older-read" };
        first.Start();
        entered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue("the first ReadRunning should enter before the revision lock");
        var second = new Thread(() => newer = state.Current()) { IsBackground = true, Name = "newer-read" };
        second.Start();
        SpinWait.SpinUntil(() => Volatile.Read(ref calls) >= 2, TimeSpan.FromMilliseconds(750));
        release.Set();
        first.Join(TimeSpan.FromSeconds(5)).Should().BeTrue("older-read did not finish within 5s");
        second.Join(TimeSpan.FromSeconds(5)).Should().BeTrue("newer-read did not finish within 5s");
        older.Should().NotBeNull("older-read returned no reading");
        newer.Should().NotBeNull("newer-read returned no reading");
        older.Servers.Should().ContainSingle().Which.AiCount.Should().Be(1);
        newer.Servers.Should().ContainSingle().Which.AiCount.Should().Be(182);
        newer.Revision.Should().BeGreaterThan(older.Revision, $"newer reading revision {newer.Revision} must outrank older reading revision {older.Revision}");
    }

    private static List<DomainGameServer> Servers(int ai, string mission) =>
    [
        new()
        {
            Id = "main",
            Name = "Main",
            Status = new GameServerStatus
            {
                Running = true,
                AiCount = ai,
                Mission = mission
            }
        }
    ];
}
