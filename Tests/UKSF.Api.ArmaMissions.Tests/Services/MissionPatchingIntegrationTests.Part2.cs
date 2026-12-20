using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaMissions.Tests.Helpers;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public partial class MissionPatchingIntegrationTests : IDisposable
{
    [Fact]
    public async Task RealMission_FullPatchingSucceeds()
    {
        _fixture.SetupMission("RealMission");

        var result = await _fixture.Patch();

        result.Success.Should().BeTrue();

        var sqmLines = _fixture.ReadCapturedFile("mission.sqm");

        sqmLines.Should().Contain(l => l.Contains("O_Soldier_F"));
        sqmLines.Should().Contain(l => l.Contains("ModuleEndMission_F"));
        sqmLines.Should().Contain(l => l.Contains("Land_CampingTable_F"));

        AssertCallsignInSqm(sqmLines, "Kestrel");
        AssertCallsignInSqm(sqmLines, "JSFAW");

        CountOccurrences(sqmLines, "ModuleCurator_F").Should().Be(8);

        var playableCount = CountPlayable(sqmLines);
        result.PlayerCount.Should().Be(playableCount);

        result.Reports.Should().Contain(r => r.Title.Contains("onLoadName"));
        result.Reports.Should().Contain(r => r.Title.Contains("onLoadMission"));
        result.Reports.Should().Contain(r => r.Title.Contains("overviewText"));

        var descLines = _fixture.ReadCapturedFile("description.ext");
        descLines.Should().Contain(l => l.Contains("allowProfileGlasses"));

        AssertSequentialItemIndices(sqmLines);
    }
}
