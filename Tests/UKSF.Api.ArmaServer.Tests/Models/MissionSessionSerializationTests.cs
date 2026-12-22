using System;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Conventions;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Models;

public class MissionSessionSerializationTests
{
    [Fact]
    public void MissionSession_StoresTheBatchElementNames()
    {
        ConventionRegistry.Register(
            "mission-session-camel-case",
            new ConventionPack { new CamelCaseElementNameConvention() },
            type => type == typeof(MissionSession)
        );
        var session = new MissionSession
        {
            FirstEventReceived = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc),
            LastEventReceived = new DateTime(2026, 3, 4, 6, 7, 8, DateTimeKind.Utc)
        };

        var document = session.ToBsonDocument();

        document.Names.Should().Contain("firstBatchReceived").And.Contain("lastBatchReceived");
        document.Names.Should().NotContain("firstEventReceived").And.NotContain("lastEventReceived");
        document["firstBatchReceived"].ToUniversalTime().Should().Be(session.FirstEventReceived);
        document["lastBatchReceived"].ToUniversalTime().Should().Be(session.LastEventReceived);
    }
}
