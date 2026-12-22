using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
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
                   .Returns<DomainAccount>(x => x.Id == caller ? scenario != "lead" : x.Id == other && scenario != "non-recruiter-target");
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
        var accounts = host.Database.GetCollection<DomainAccount>("accounts");
        var callerAccount = await accounts.Find(x => x.Id == caller).SingleAsync();
        var otherAccount = await accounts.Find(x => x.Id == other).SingleAsync();
        callerAccount.Settings.Sr1Enabled.Should().Be(expected == HttpStatusCode.OK && target == caller);
        otherAccount.Settings.Sr1Enabled.Should().Be(expected == HttpStatusCode.OK && target == other);
        events.Verify(x => x.Send(It.Is<EventModel>(e => e.EventSource == "accounts.Update")), expected == HttpStatusCode.OK ? Times.Once() : Times.Never());
        if (scenario == "non-recruiter-target") (await response.Content.ReadAsStringAsync()).Should().Contain("Target account must be a recruiter");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"sr1Enabled\":null}")]
    public async Task Missing_availability_is_rejected_without_changing_enabled_recruiter(string body)
    {
        var caller = ObjectId.GenerateNewId().ToString();
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>())).Returns(true);
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, recruitment.Object);
                ApiHost.Replace(services, new Mock<INotificationsService>().Object);
                ApiHost.Replace(services, new Mock<IGetCompletedApplicationsPagedQueryHandler>().Object);
                ApiHost.Replace(services, new Mock<ICompletedApplicationMapper>().Object);
            }
        );
        var accounts = host.Database.GetCollection<DomainAccount>("accounts");
        await accounts.InsertOneAsync(new DomainAccount { Id = caller, Settings = new AccountSettings { Sr1Enabled = true } });

        var response = await host.As(caller, Permissions.Recruiter)
                                 .PutAsync($"/recruitment/recruiters/{caller}/sr1-enabled", new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await accounts.Find(x => x.Id == caller).SingleAsync()).Settings.Sr1Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Stats_show_other_recruiters_availability_and_counts_without_notification_preferences()
    {
        var caller = ObjectId.GenerateNewId().ToString();
        var other = new DomainAccount { Id = ObjectId.GenerateNewId().ToString(), Settings = new AccountSettings { Sr1Enabled = false } };
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.GetRecruiterAccounts(false)).Returns([other]);
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, recruitment.Object);
                ApiHost.Replace(services, new Mock<INotificationsService>().Object);
                ApiHost.Replace(services, new Mock<IGetCompletedApplicationsPagedQueryHandler>().Object);
                ApiHost.Replace(services, new Mock<ICompletedApplicationMapper>().Object);
            }
        );
        await host.Database.GetCollection<DomainAccount>("accounts")
                  .InsertOneAsync(
                      new DomainAccount
                      {
                          Id = ObjectId.GenerateNewId().ToString(), Application = new() { Recruiter = other.Id, State = ApplicationState.Waiting }
                      }
                  );

        var stats = await host.As(caller, Permissions.Recruiter).GetFromJsonAsync<System.Text.Json.JsonElement>("/recruitment/stats");
        var row = stats.GetProperty("activity")[0];
        row.GetProperty("active").GetInt32().Should().Be(1);
        var account = row.GetProperty("account");
        account.GetProperty("id").GetString().Should().Be(other.Id);
        var settings = account.GetProperty("settings");
        settings.GetProperty("sr1Enabled").GetBoolean().Should().BeFalse();
        settings.EnumerateObject().Should().ContainSingle();
    }

    [Fact]
    public async Task Malformed_target_id_is_rejected_for_lead()
    {
        var caller = ObjectId.GenerateNewId().ToString();
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, new Mock<IRecruitmentService>().Object);
                ApiHost.Replace(services, new Mock<INotificationsService>().Object);
                ApiHost.Replace(services, new Mock<IGetCompletedApplicationsPagedQueryHandler>().Object);
                ApiHost.Replace(services, new Mock<ICompletedApplicationMapper>().Object);
            }
        );

        var response = await host.As(caller, Permissions.RecruiterLead)
                                 .PutAsJsonAsync("/recruitment/recruiters/not-an-object-id/sr1-enabled", new { sr1Enabled = true });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }
}
