using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRunOwnerTests : SyntheticSlotFixture
{
    [Fact]
    public async Task GameDataExportInsertFailingAfterSpawn_HoldsTheSlotUntilExitIsProven()
    {
        Sight(4242, ProcessSight.Unreadable);
        _exports.SetupSequence(x => x.Add(It.IsAny<DomainGameDataExport>())).ThrowsAsync(new MongoException("insert failed")).Returns(Task.CompletedTask);
        var sut = Exports();

        var trigger = () => sut.Trigger("5.0.0");
        trigger.Should().Throw<MongoException>();

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.0.0").Outcome == TriggerOutcome.Started, 4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<System.Diagnostics.Process>()), Times.Never);
    }
}
