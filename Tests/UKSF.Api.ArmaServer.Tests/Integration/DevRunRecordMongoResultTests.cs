using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed partial class DevRunRecordMongoTests
{
    private readonly TempDirectory _results = new("dev-run-results");

    private DevRunService ServiceWithResults()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable("SERVER_PATH_DEV_RUN_RESULTS"))
                 .Returns(new DomainVariableItem { Key = "SERVER_PATH_DEV_RUN_RESULTS", Item = _results.Path });
        return new DevRunService(_launcher.Object, _context.Object, _processes.Object, _gate.Object, variables.Object, Mock.Of<IUksfLogger>(), 20, 60);
    }

    [Fact]
    public async Task ResultUnderTheInlineCap_IsStoredOnTheRecord()
    {
        var service = ServiceWithResults();
        var runId = await Running(service, new string('a', 100));

        Stored(runId).Result.Should().Be(new string('a', 100));
        Directory.EnumerateFiles(_results.Path).Should().BeEmpty();
    }

    [Fact]
    public async Task ResultOverTheInlineCap_IsWrittenToDiskAndLinked()
    {
        var service = ServiceWithResults();
        var runId = await Running(service, new string('x', 2 * 1_048_576));

        var expected = Path.Combine(_results.Path, runId + ".txt");
        Stored(runId).ResultFilePath.Should().Be(expected);
        File.ReadAllText(expected).Should().Be(new string('x', 2 * 1_048_576));
    }

    [Fact]
    public async Task ResultOverTheDiskCap_FailsTheRunAsTooLarge()
    {
        var service = ServiceWithResults();
        var runId = await Running(service, new string('z', 15 * 1_048_576));

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.FailedTooLarge);
        record.FailureDetail.Should().Be($"Result {15 * 1_048_576} B exceeds {14 * 1_048_576} B cap.");
    }
}
