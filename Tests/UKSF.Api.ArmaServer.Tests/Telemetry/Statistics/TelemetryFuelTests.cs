using FluentAssertions;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryFuelTests
{
    [Fact]
    public void Fuel_litres_are_the_fraction_drop_times_ace_capacity_for_the_driver_at_the_prior_sample()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Class("B_MRAP_01_F", "CfgVehicles", "80")
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .At(10)
                .Row(33, "5:1", 1.0, 1, 0)
                .At(15)
                .Row(9, "12:1", "5:1", "cargo", new[] { "-1" })
                .At(20)
                .Row(33, "5:1", 0.5, 1, 0)
        );

        result.Players["P1"].TotalFuelLitres.Should().Be(40);
        result.Players.Should().NotContainKey("P2");
    }

    [Fact]
    public void Fuel_goes_to_the_driver_and_not_to_the_passengers()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Class("B_MRAP_01_F", "CfgVehicles", "80")
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "5:1", "cargo", new[] { "-1" })
                .At(10)
                .Row(33, "5:1", 1.0, 1, 0)
                .At(20)
                .Row(33, "5:1", 0.5, 1, 0)
        );

        result.Players["P1"].TotalFuelLitres.Should().Be(40);
        result.Players.Should().NotContainKey("P2");
    }

    [Fact]
    public void A_vehicle_without_ace_capacity_adds_no_fuel_litres()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Class("B_MRAP_01_F", "CfgVehicles", "0")
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .At(10)
                .Row(33, "5:1", 1.0, 1, 0)
                .At(20)
                .Row(33, "5:1", 0.8, 1, 0)
        );

        result.Players.Should().NotContainKey("P1");
    }
}
