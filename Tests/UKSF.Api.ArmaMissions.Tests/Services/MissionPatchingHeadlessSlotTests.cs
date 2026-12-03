using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Tests.Helpers;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public class MissionPatchingHeadlessSlotTests : IDisposable
{
    private readonly MissionPatchingFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task HeadlessClientSlots_CountTowardsMaxPlayers()
    {
        _fixture.SetupMission("Base", sqmOverride: "HeadlessSlots");

        var result = await _fixture.Patch();

        result.Success.Should().BeTrue();
        var sqmLines = _fixture.ReadCapturedFile("mission.sqm");
        sqmLines.Count(l => l.Contains("\"HeadlessClient_F\"")).Should().Be(2);

        var playableSlots = sqmLines.Count(l => l.Replace(" ", "").Contains("isPlayable=1"));
        result.PlayerCount.Should().Be(playableSlots);

        var descLines = _fixture.ReadCapturedFile("description.ext");
        descLines.Should().Contain($"    maxPlayers = {playableSlots};");
    }
}
