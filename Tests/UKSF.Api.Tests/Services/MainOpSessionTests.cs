using System;
using System.Globalization;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class MainOpSessionTests
{
    private static DateTime Utc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static MissionSession Session(string started, string ended, int players = 10, string server = "Main") =>
        new()
        {
            Server = server,
            MissionStarted = Utc(started),
            MissionEnded = Utc(ended),
            PlayerPresence = [..Enumerable.Range(0, players).Select(x => new PlayerPresence { Uid = $"player-{x}" })]
        };

    [Theory]
    [InlineData("2026-12-12 19:22", "2026-12-12 22:39", true)]
    [InlineData("2026-12-12 18:50", "2026-12-12 22:39", true)]
    [InlineData("2026-12-12 21:59", "2026-12-12 22:39", true)]
    [InlineData("2026-12-12 22:00", "2026-12-12 23:30", false)]
    [InlineData("2026-12-12 17:00", "2026-12-12 19:00", false)]
    [InlineData("2026-07-11 18:28", "2026-07-11 21:12", true)]
    [InlineData("2026-07-11 21:00", "2026-07-11 22:30", false)]
    [InlineData("2026-12-09 19:22", "2026-12-09 22:39", false)]
    [InlineData("2026-12-11 19:22", "2026-12-12 20:00", false)]
    [InlineData("2026-12-13 19:22", "2026-12-13 22:39", false)]
    public void Only_sessions_running_on_saturday_evening_in_london_are_main_ops(string started, string ended, bool expected)
    {
        MainOpSession.Is(Session(started, ended)).Should().Be(expected);
    }

    [Theory]
    [InlineData("Main", true)]
    [InlineData("Secondary", true)]
    [InlineData(null, true)]
    [InlineData("RC", false)]
    [InlineData("Dev", false)]
    public void Rc_and_dev_servers_never_host_a_main_op(string server, bool expected)
    {
        MainOpSession.Is(Session("2026-12-12 19:22", "2026-12-12 22:39", server: server)).Should().Be(expected);
    }

    [Fact]
    public void Fewer_than_ten_different_players_is_a_test()
    {
        MainOpSession.Is(Session("2026-12-12 19:22", "2026-12-12 22:39", 9)).Should().BeFalse();
        var reconnecting = Session("2026-12-12 19:22", "2026-12-12 22:39", 9);
        reconnecting.PlayerPresence.Add(new PlayerPresence { Uid = "player-0" });
        MainOpSession.Is(reconnecting).Should().BeFalse();
    }

    [Fact]
    public void An_early_session_with_no_presence_records_is_a_main_op()
    {
        MainOpSession.Is(Session("2026-03-14 19:29", "2026-03-14 22:32", 0, null)).Should().BeTrue();
    }

    [Fact]
    public void A_running_op_counts_before_its_end_is_known()
    {
        var running = Session("2026-12-12 19:22", "2026-12-12 22:39");
        running.MissionEnded = null;
        MainOpSession.Is(running).Should().BeTrue();
    }
}
