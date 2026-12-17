using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryArmedGapTests
{
    [Fact]
    public void Hostile_kill_counts_and_records_that_armed_status_was_not_checked()
    {
        var hostile = TelemetryKillTests.Build(TelemetryKillTests.Base().At(1).Row(4, "3:1", "2:1", "2:1"));
        var unknown = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("16:1", "O_Soldier_F", "UNKNOWN", "Unknown").At(1).Row(4, "16:1", "2:1", "2:1")
        );
        var neutral = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("17:1", "I_Soldier_F", "GUER", "Independent").At(1).Row(4, "17:1", "2:1", "2:1")
        );
        var captive = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("18:1", "C_man_1", "CIV", "Prisoner", "", 1).At(1).Row(4, "18:1", "2:1", "2:1")
        );
        var civilian = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("11:1", "C_man_1", "CIV", "Farmer").At(1).Row(4, "11:1", "2:1", "2:1")
        );
        var friendly = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("4:1", "B_Soldier_F", "WEST", "Friend").At(1).Row(4, "4:1", "2:1", "2:1")
        );
        var collision = TelemetryKillTests.Build(
            TelemetryKillTests.Base().Identity("5:1", "B_MRAP_01_F", "WEST").Row(9, "2:1", "5:1", "driver", new[] { "-1" }).At(3).Row(4, "3:1", "5:1", "")
        );

        hostile.Players["P1"].Kills.Direct.Should().Be(1);
        hostile.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1, ["armedUnverified"] = 1 });
        unknown.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["missingEvidence"] = 1 });
        neutral.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["neutral"] = 1 });
        captive.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["captives"] = 1 });
        civilian.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["civilians"] = 1 });
        friendly.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["friendlyFire"] = 1 });
        collision.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }
}
