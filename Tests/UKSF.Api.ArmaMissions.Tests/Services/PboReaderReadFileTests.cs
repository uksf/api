using System;
using System.IO;
using System.Text;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Services;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public sealed class PboReaderReadFileTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uksf_pbo_readfile_").FullName;

    public void Dispose()
    {
        Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void ReadFile_returns_one_entry_by_name_ignoring_case()
    {
        var pboPath = PboFixture.Write(
            Path.Combine(_tempDir, "op.Altis.pbo"),
            ("description.ext", 0u, Encoding.ASCII.GetBytes("onLoadName=\"Op\";"), 0u),
            ("Mission.sqm", 0u, Encoding.ASCII.GetBytes("version=54;"), 0u)
        );

        Encoding.ASCII.GetString(PboReader.ReadFile(pboPath, "mission.sqm")).Should().Be("version=54;");
    }

    [Fact]
    public void ReadFile_returns_null_when_the_entry_is_missing()
    {
        var pboPath = PboFixture.Write(Path.Combine(_tempDir, "op.Altis.pbo"), ("description.ext", 0u, Encoding.ASCII.GetBytes("x"), 0u));

        PboReader.ReadFile(pboPath, "mission.sqm").Should().BeNull();
    }
}
