using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ArmaClassifierTests
{
    private static readonly DateTime Boot = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static RawProcess Arma(int pid, int startSeconds, params string[] arguments) =>
        new(pid, "rvMain", 'S', 0, Boot.AddSeconds(startSeconds), 0, ["/srv/uksf/arma/release/arma3server_x64", .. arguments], "/system.slice/x.service", []);

    [Fact]
    public void Managed_processes_match_by_pid_and_start_time_and_name_their_headless_clients()
    {
        var server = Arma(10, 1);
        var hc = Arma(11, 2, "-client");
        var reusedPid = Arma(12, 99);
        var managed = new ManagedServer(
            "abc",
            "Main",
            new TrackedProcess(10, Boot.AddSeconds(1)),
            [new TrackedProcess(11, Boot.AddSeconds(2)), new TrackedProcess(12, Boot.AddSeconds(3))],
            12,
            "running"
        );

        var instances = new ArmaClassifier().Classify([server, hc, reusedPid], [managed]);

        instances.Select(instance => (instance.Series, instance.Label, instance.Managed, instance.Role, instance.Players))
                 .Should()
                 .Equal(
                     ("gs:abc", "Main", true, ArmaRoles.Server, 12),
                     ("gs:abc:hc1", "Main HC 1", true, ArmaRoles.HeadlessClient, null),
                     ("unnamed:12", "12", false, ArmaRoles.Server, null)
                 );
        instances[2].RunKey.Should().Be(ArmaClassifier.UnnamedRunKey);
    }

    [Fact]
    public void A_managed_headless_client_is_labelled_with_its_launch_name()
    {
        var server = Arma(10, 1, "-name=server");
        var hc = Arma(11, 2, "-client", "-profiles=/srv/uksf/arma/profiles/MainUltron", "-name=Ultron");
        var managed = new ManagedServer("abc", "Main", new TrackedProcess(10, Boot.AddSeconds(1)), [new TrackedProcess(11, Boot.AddSeconds(2))], 0, "running");

        var instances = new ArmaClassifier().Classify([server, hc], [managed]);

        instances.Select(instance => (instance.Series, instance.Label)).Should().Equal(("gs:abc", "Main"), ("gs:abc:hc1", "Ultron"));
    }

    [Theory]
    [InlineData("/srv/uksf/flops-perf/altisops/profiles", "altisops")]
    [InlineData("/srv/rigs/altisops", "altisops")]
    [InlineData("/profiles", "profiles")]
    [InlineData("op", "op")]
    public void A_run_is_named_after_the_rig_folder_not_a_profiles_folder(string runKey, string expected)
    {
        ArmaClassifier.RunName(runKey).Should().Be(expected);
    }

    [Fact]
    public void Untracked_series_come_from_the_profiles_parent_and_name_and_duplicates_get_a_number()
    {
        var classifier = new ArmaClassifier();
        var first = Arma(20, 1, "-profiles=/srv/rigs/altisops/main", "-name=Main");
        var duplicate = Arma(21, 2, "-profiles=/srv/rigs/altisops/main2", "-name=Main");
        var hc = Arma(22, 3, "-client", "-profiles=/srv/rigs/altisops/jarvis", "-port=2702");

        var instances = classifier.Classify([duplicate, hc, first], []);

        instances.Select(instance => (instance.Series, instance.Label, instance.Role))
                 .Should()
                 .Equal(
                     ("/srv/rigs/altisops:Main", "Main", ArmaRoles.Server),
                     ("/srv/rigs/altisops:Main #2", "Main #2", ArmaRoles.Server),
                     ("/srv/rigs/altisops:jarvis", "jarvis", ArmaRoles.HeadlessClient)
                 );
        instances.Should().OnlyContain(instance => instance.RunKey == "/srv/rigs/altisops" && instance.RunName == "altisops");
    }

    [Fact]
    public void A_series_keeps_its_number_until_its_process_exits_and_a_later_start_reuses_the_base_series()
    {
        var classifier = new ArmaClassifier();
        var first = Arma(20, 1, "-profiles=/srv/rigs/a/x", "-name=Main");
        var second = Arma(21, 2, "-profiles=/srv/rigs/a/y", "-name=Main");
        classifier.Classify([first, second], []);

        classifier.Classify([second], []).Single().Series.Should().Be("/srv/rigs/a:Main #2");

        var restarted = Arma(30, 50, "-profiles=/srv/rigs/a/x", "-name=Main");
        classifier.Classify([second, restarted], []).Select(instance => instance.Series).Should().Equal("/srv/rigs/a:Main #2", "/srv/rigs/a:Main");
    }

    [Fact]
    public void Managed_process_matches_by_boot_id_and_start_ticks_before_wall_clock_tolerance()
    {
        var drifted = new RawProcess(10, "rvMain", 'S', 0, Boot.AddSeconds(5), 0, ["/srv/uksf/arma/release/arma3server_x64"], "", [], "boot-1", 42);
        var differentTicks = new RawProcess(11, "rvMain", 'S', 0, Boot.AddSeconds(1), 0, ["/srv/uksf/arma/release/arma3server_x64"], "", [], "boot-1", 99);
        var differentBoot = new RawProcess(12, "rvMain", 'S', 0, Boot.AddSeconds(1), 0, ["/srv/uksf/arma/release/arma3server_x64"], "", [], "boot-2", 42);
        var managed = new ManagedServer(
            "abc",
            "Main",
            new TrackedProcess(10, Boot.AddSeconds(1), "boot-1", 42),
            [
                new TrackedProcess(11, Boot.AddSeconds(1), "boot-1", 42),
                new TrackedProcess(12, Boot.AddSeconds(1), "boot-1", 42)
            ],
            0,
            "running"
        );

        var instances = new ArmaClassifier().Classify([drifted, differentTicks, differentBoot], [managed]);

        instances.Select(instance => (instance.Process.Pid, instance.Managed)).Should().BeEquivalentTo([(11, false), (12, false), (10, true)]);
    }

    [Fact]
    public void Only_processes_whose_executable_starts_with_arma3server_count()
    {
        ArmaClassifier.IsArma(Arma(1, 1)).Should().BeTrue();
        ArmaClassifier.IsArma(new RawProcess(2, "rvMain", 'S', 0, Boot, 0, ["/usr/bin/arma3"], "", [])).Should().BeFalse();
        ArmaClassifier.IsArma(new RawProcess(3, "sh", 'S', 0, Boot, 0, [], "", [])).Should().BeFalse();
    }
}
