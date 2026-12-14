using System;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class ArmaSyntheticLaunchGateTests
{
    private readonly OccupancyStore _store = new();

    private ArmaSyntheticLaunchGate Gate(OccupancyStore.OccupancyView view = null) => new((view ?? _store.View()).Context, new Mock<IUksfLogger>().Object, 20);

    [Fact]
    public void A_gate_that_was_never_opened_refuses_without_writing_a_record()
    {
        var gate = Gate();

        gate.TryAcquire("run-A", "DevRun_A").Should().Be(SyntheticAdmission.Unavailable);

        gate.CurrentRunId.Should().BeNull();
        _store.Records.Should().BeEmpty();
    }

    [Fact]
    public async Task The_record_holds_the_marker_before_any_spawn_and_each_registered_process_until_release()
    {
        var gate = Gate();
        gate.Open();
        var process = new TrackedProcess(10, DateTime.UnixEpoch, "boot", 100);

        gate.TryAcquire("run-A", "DevRun_A").Should().Be(SyntheticAdmission.Acquired);
        _store.Records.Should()
              .BeEquivalentTo(
                  [
                      new
                      {
                          RunId = "run-A",
                          Marker = "DevRun_A",
                          Processes = Array.Empty<TrackedProcess>()
                      }
                  ]
              );
        gate.TryAcquire("run-B", "DevRun_B").Should().Be(SyntheticAdmission.Busy);
        gate.CurrentRunId.Should().Be("run-A");

        gate.Register("run-A", process);
        _store.Records.Should().BeEquivalentTo([new { RunId = "run-A", Processes = new[] { process } }]);

        await gate.ReleaseAsync("run-A");
        _store.Records.Should().BeEmpty();
        gate.TryAcquire("run-B", "DevRun_B").Should().Be(SyntheticAdmission.Acquired);
        gate.CurrentRunId.Should().Be("run-B");
    }

    [Fact]
    public void A_failed_record_write_refuses_the_trigger_and_leaves_the_gate_free()
    {
        var view = _store.View();
        var gate = Gate(view);
        gate.Open();
        view.Stop();

        gate.TryAcquire("run-A", "DevRun_A").Should().Be(SyntheticAdmission.Unavailable);

        gate.CurrentRunId.Should().BeNull();
    }
}
