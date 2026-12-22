using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public class ProfileIdValidationTests
{
    [Theory]
    [InlineData(false, "qualifications")]
    [InlineData(true, "qualifications")]
    [InlineData(false, "deployments")]
    [InlineData(true, "deployments")]
    public async Task Malformed_ids_are_rejected_before_account_or_stats_lookup(bool cache, string route)
    {
        await using var host = await ApiHost.Start(
            services =>
            {
                ApiHost.Replace(services, new Mock<IQualificationsUpdateCommand>().Object);
                ApiHost.Replace(services, new Mock<IDisplayNameService>().Object);
            },
            cache
        );
        var client = host.As(ObjectId.GenerateNewId().ToString(), Permissions.Command);
        host.ClearCommands();
        var response = await client.GetAsync($"/accounts/not-an-object-id/{route}");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        host.CommandCount("find", "accounts").Should().Be(0);
        host.CommandCount("find", "playerMissionStats").Should().Be(0);
    }
}
