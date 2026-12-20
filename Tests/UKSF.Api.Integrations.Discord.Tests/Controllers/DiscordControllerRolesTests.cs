using System.Collections.Generic;
using System.Threading.Tasks;
using Discord.WebSocket;
using FluentAssertions;
using Moq;
using UKSF.Api.Integrations.Discord.Controllers;
using UKSF.Api.Integrations.Discord.Services;
using Xunit;

namespace UKSF.Api.Integrations.Discord.Tests.Controllers;

public class DiscordControllerRolesTests
{
    [Fact]
    public async Task GetRoles_returns_empty_string_when_there_are_no_roles()
    {
        var mockMembers = new Mock<IDiscordMembersService>();
        mockMembers.Setup(x => x.GetRoles()).ReturnsAsync(new List<SocketRole>());
        var controller = new DiscordController(mockMembers.Object, new Mock<IDiscordGithubService>().Object);

        var result = await controller.GetRoles();

        result.Should().BeEmpty();
    }
}
