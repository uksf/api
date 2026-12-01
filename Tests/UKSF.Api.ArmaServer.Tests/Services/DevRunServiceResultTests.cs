using System;
using System.IO;
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class DevRunServiceTests
{
    [Fact]
    public async Task AppendResultAsync_inlines_when_under_1MB()
    {
        var record = new DomainDevRun { Id = "id1", RunId = "run1" };
        SetupGetSingle(record);

        string capturedResult = null;
        _context.Setup(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, string>>>(), It.IsAny<string>()))
                .Callback<string, Expression<Func<DomainDevRun, string>>, string>((_, _, v) => capturedResult = v)
                .Returns(Task.CompletedTask);

        var smallPayload = new string('a', 100);
        var sut = BuildService();
        await sut.AppendResultAsync("run1", smallPayload);

        capturedResult.Should().Be(smallPayload);
        Directory.EnumerateFiles(_tempResultsDir).Should().BeEmpty();
    }

    [Fact]
    public async Task AppendResultAsync_writes_to_disk_when_over_1MB_under_14MB()
    {
        var record = new DomainDevRun { Id = "id1", RunId = "run1" };
        SetupGetSingle(record);

        string capturedFilePath = null;
        _context.Setup(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, string>>>(), It.IsAny<string>()))
                .Callback<string, Expression<Func<DomainDevRun, string>>, string>((_, _, v) => capturedFilePath = v)
                .Returns(Task.CompletedTask);

        var payload = new string('x', 2 * 1_048_576);
        var sut = BuildService();
        await sut.AppendResultAsync("run1", payload);

        var expectedPath = Path.Combine(_tempResultsDir, "run1.txt");
        capturedFilePath.Should().Be(expectedPath);
        File.Exists(expectedPath).Should().BeTrue();
        (new FileInfo(expectedPath).Length).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task AppendResultAsync_rejects_over_14MB_with_FailedTooLarge()
    {
        var record = new DomainDevRun
        {
            Id = "id1",
            RunId = "run1",
            Status = DevRunStatus.Running
        };
        SetupGetSingle(record);

        DevRunStatus? capturedStatus = null;
        _context.Setup(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), It.IsAny<DevRunStatus>()))
                .Callback<string, Expression<Func<DomainDevRun, DevRunStatus>>, DevRunStatus>((_, _, v) => capturedStatus = v)
                .Returns(Task.CompletedTask);

        var payload = new string('z', 15 * 1_048_576);
        var sut = BuildService();
        await sut.AppendResultAsync("run1", payload);

        capturedStatus.Should().Be(DevRunStatus.FailedTooLarge);
    }

    [Fact]
    public void GetStatus_returns_null_when_record_missing()
    {
        _context.Setup(x => x.GetSingle(It.IsAny<Func<DomainDevRun, bool>>())).Returns((DomainDevRun)null);

        var sut = BuildService();
        var result = sut.GetStatus("nonexistent-run");

        result.Should().BeNull();
    }

    [Fact]
    public void GetStatus_includes_first_256_chars_of_Result()
    {
        var longResult = new string('r', 500);
        var record = new DomainDevRun
        {
            Id = "id1",
            RunId = "run1",
            Status = DevRunStatus.Success,
            Result = longResult
        };
        SetupGetSingle(record);

        var sut = BuildService();
        var response = sut.GetStatus("run1");

        response.Should().NotBeNull();
        response!.ResultPreview.Should().HaveLength(256);
        response.ResultPreview.Should().Be(longResult[..256]);
    }

    [Fact]
    public void GetStatus_returns_null_ResultPreview_when_Result_is_null()
    {
        var record = new DomainDevRun
        {
            Id = "id1",
            RunId = "run1",
            Status = DevRunStatus.Running,
            Result = null
        };
        SetupGetSingle(record);

        var sut = BuildService();
        var response = sut.GetStatus("run1");

        response!.ResultPreview.Should().BeNull();
    }
}
