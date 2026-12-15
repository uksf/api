using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class RecruitmentSr1AvailabilityTests
{
    [Theory]
    [InlineData("own", HttpStatusCode.OK)]
    [InlineData("other", HttpStatusCode.Forbidden)]
    [InlineData("lead", HttpStatusCode.OK)]
    [InlineData("non-recruiter-target", HttpStatusCode.BadRequest)]
    [InlineData("no-role", HttpStatusCode.Forbidden)]
    public async Task Availability_requires_recruiter_target_and_authorised_caller(string scenario, HttpStatusCode expected)
    {
        var caller = ObjectId.GenerateNewId().ToString();
        var other = ObjectId.GenerateNewId().ToString();
        var target = scenario == "own" || scenario == "no-role" ? caller : other;
        var events = new Mock<IEventBus>();
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>()))
                   .Returns<DomainAccount>(x => scenario != "non-recruiter-target" && (x.Id == caller || x.Id == other));
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, recruitment.Object);
                ApiHost.Replace(services, events.Object);
                ApiHost.Replace(services, new Mock<INotificationsService>().Object);
                ApiHost.Replace(services, new Mock<IGetCompletedApplicationsPagedQueryHandler>().Object);
                ApiHost.Replace(services, new Mock<ICompletedApplicationMapper>().Object);
            }
        );
        await host.Database.GetCollection<DomainAccount>("accounts")
                  .InsertManyAsync(
                      [
                          new DomainAccount { Id = caller, Settings = new AccountSettings { Sr1Enabled = false } },
                          new DomainAccount { Id = other, Settings = new AccountSettings { Sr1Enabled = false } }
                      ]
                  );
        var client = scenario switch
        {
            "lead" or "non-recruiter-target" => host.As(caller, Permissions.RecruiterLead),
            "no-role"                        => host.As(caller, Permissions.Member),
            _                                => host.As(caller, Permissions.Recruiter)
        };

        var response = await client.PutAsJsonAsync($"/recruitment/recruiters/{target}/sr1-enabled", new { sr1Enabled = true });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        var account = await host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == target).SingleAsync();
        account.Settings.Sr1Enabled.Should().Be(expected == HttpStatusCode.OK);
        events.Verify(x => x.Send(It.Is<EventModel>(e => e.EventSource == "accounts.Update")), expected == HttpStatusCode.OK ? Times.Once() : Times.Never());
        if (scenario == "non-recruiter-target") (await response.Content.ReadAsStringAsync()).Should().Contain("Target account must be a recruiter");
    }
}
