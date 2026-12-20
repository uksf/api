using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.Models;
using UKSF.Api.Backups.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.Backups.Tests.Services;

public class BackupRunnerSingleFlightTests
{
    [Fact]
    public async Task Start_throws_conflict_when_another_backup_is_running()
    {
        var harness = new BackupRunnerHarness();
        var dumpEntered = new TaskCompletionSource();
        var releaseDump = new TaskCompletionSource();

        harness.MockMongoDumpService.Setup(x => x.Dump(It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .Returns(async () =>
                   {
                       dumpEntered.SetResult();
                       await releaseDump.Task;
                       return new List<MongoDumpFile>();
                   }
               );

        var first = await harness.Subject.Start();
        await dumpEntered.Task;

        var act = () => harness.Subject.Start();
        await act.Should().ThrowAsync<UksfException>().Where(e => e.StatusCode == 409);

        releaseDump.SetResult();
        first.Should().NotBeNull();
    }
}
