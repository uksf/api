using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class MissionsServiceTests : IDisposable
{
    [Fact]
    public void FindMissionFilePath_ShouldFindInActivePath()
    {
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsPath()).Returns(_tempDir);
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsArchivePath()).Returns(Path.Combine(_tempDir, "archive"));
        File.WriteAllText(Path.Combine(_tempDir, "test.Altis.pbo"), "");

        var result = _subject.FindMissionFilePath("test.Altis.pbo");

        result.Should().Be(Path.Combine(_tempDir, "test.Altis.pbo"));
    }

    [Fact]
    public void FindMissionFilePath_ShouldFindInArchivePath()
    {
        var archiveDir = Path.Combine(_tempDir, "archive");
        Directory.CreateDirectory(archiveDir);
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsPath()).Returns(_tempDir);
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsArchivePath()).Returns(archiveDir);
        File.WriteAllText(Path.Combine(archiveDir, "test.Altis.pbo"), "");

        var result = _subject.FindMissionFilePath("test.Altis.pbo");

        result.Should().Be(Path.Combine(archiveDir, "test.Altis.pbo"));
    }

    [Fact]
    public void FindMissionFilePath_ShouldReturnNullWhenNotFound()
    {
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsPath()).Returns(_tempDir);
        _mockGameServerHelpers.Setup(x => x.GetGameServerMissionsArchivePath()).Returns(Path.Combine(_tempDir, "archive"));

        var result = _subject.FindMissionFilePath("nonexistent.pbo");

        result.Should().BeNull();
    }
}
