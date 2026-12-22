using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.Integrations.Teamspeak.Controllers;
using UKSF.Api.Integrations.Teamspeak.Models;
using Xunit;

namespace UKSF.Api.Integrations.Teamspeak.Tests.Controllers;

public class OperationsControllerSlotTests
{
    [Fact]
    public void GetReportData_includes_last_half_hour_slot_and_exact_boundaries()
    {
        var day = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var snapshots = new List<TeamspeakServerSnapshot>
        {
            new() { Timestamp = day.AddHours(0).AddMinutes(0), Users = [new TeamspeakClient { ClientName = "ExactStart" }] },
            new()
            {
                Timestamp = day.AddHours(1).AddMinutes(30),
                Users = [new TeamspeakClient { ClientName = "ExactHalf" }, new TeamspeakClient { ClientName = "Second" }]
            },
            new() { Timestamp = day.AddHours(23).AddMinutes(45), Users = [new TeamspeakClient { ClientName = "LateNight", ChannelName = "ACRE" }] }
        };

        var data = OperationsController.GetReportData(snapshots, day, false);

        data.Should().HaveCount(48);
        data[0].Should().Be(1);
        data[3].Should().Be(2);
        data[47].Should().Be(1);
    }
}
