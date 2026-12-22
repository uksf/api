using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestCreateOutcomeTests : IAsyncLifetime
{
    private readonly string _caller = ObjectId.GenerateNewId().ToString();
    private readonly string _recipient = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        DomainUnit unit = new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Auxiliary Unit",
            Shortname = "AUX",
            Branch = UnitBranch.Auxiliary,
            Members = [_recipient, _caller]
        };
        Mock<IUnitsContext> units = new();
        units.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(unit);
        Mock<IVariablesContext> variables = new();
        variables.Setup(x => x.GetSingle("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Key = "UNIT_ID_PERSONNEL", Item = unit.Id });

        units.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainUnit, bool>>())).Returns(unit);
        Mock<IChainOfCommandService> chain = new();
        chain.Setup(x => x.ResolveChain(It.IsAny<ChainOfCommandMode>(), It.IsAny<string>(), It.IsAny<DomainUnit>(), It.IsAny<DomainUnit>())).Returns([_caller]);
        Mock<IAccountService> session = new();
        session.Setup(x => x.GetUserAccount())
        .Returns(
            new DomainAccount
            {
                Id = _caller,
                Firstname = "Sam",
                Lastname = "Holt"
            }
        );

        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<ICommandRequestService, CommandRequestService>();
                services.AddSingleton(chain.Object);
                services.AddSingleton(session.Object);
                services.AddSingleton(units.Object);
                services.AddSingleton(variables.Object);
                services.AddSingleton(new Mock<ICommandRequestCompletionService>().Object);
                services.AddSingleton(new Mock<INotificationsService>().Object);
                services.AddSingleton(new Mock<IRanksService>().Object);
                services.AddSingleton(new Mock<ILoaService>().Object);
                services.AddSingleton(new Mock<IMedicAttachmentService>().Object);
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount
                           {
                               Id = _recipient,
                               Firstname = "Alex",
                               Lastname = "Fenwick",
                               Rank = "Private",
                               RoleAssignment = "Rifleman",
                               UnitAssignment = "Auxiliary Unit"
                           },
                           new DomainAccount
                           {
                               Id = _caller,
                               Firstname = "Sam",
                               Lastname = "Holt"
                           }
                       ]
                   );
        _client = _host.As(_caller, Permissions.Member, Permissions.Command);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("rank")]
    [InlineData("discharge")]
    [InlineData("role")]
    [InlineData("chainofcommandposition")]
    [InlineData("unitremoval")]
    [InlineData("transfer")]
    [InlineData("reinstate")]
    public async Task A_create_body_cannot_set_the_outcome(string route)
    {
        var body = new Dictionary<string, object>
        {
            ["recipient"] = _recipient,
            ["value"] = "Corporal",
            ["secondaryValue"] = "2iC",
            ["reason"] = "reason",
            ["outcome"] = (int)ReviewState.Approved
        };

        var response = await _client.PostAsJsonAsync($"/commandrequests/Create/{route}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                                .Find(FilterDefinition<DomainCommandRequest>.Empty)
                                .SingleAsync();
        stored.Outcome.Should().BeNull();
    }

    [Theory]
    [InlineData("rank")]
    [InlineData("discharge")]
    [InlineData("role")]
    [InlineData("chainofcommandposition")]
    [InlineData("unitremoval")]
    [InlineData("transfer")]
    [InlineData("reinstate")]
    public async Task A_create_body_cannot_set_reviews_override_or_created_date(string route)
    {
        var forgedReviewer = ObjectId.GenerateNewId().ToString();
        var forgedBy = ObjectId.GenerateNewId().ToString();
        var body = new Dictionary<string, object>
        {
            ["recipient"] = _recipient,
            ["value"] = "Corporal",
            ["secondaryValue"] = "2iC",
            ["reason"] = "reason",
            ["reviews"] = new Dictionary<string, int> { [forgedReviewer] = (int)ReviewState.Approved },
            ["overriddenState"] = (int)ReviewState.Approved,
            ["overriddenBy"] = forgedBy,
            ["dateCreated"] = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var response = await _client.PostAsJsonAsync($"/commandrequests/Create/{route}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                                .Find(FilterDefinition<DomainCommandRequest>.Empty)
                                .SingleAsync();
        stored.Reviews.Keys.Should().NotContain(forgedReviewer);
        stored.Reviews.Should().ContainKey(_caller).WhoseValue.Should().Be(ReviewState.Pending);
        stored.OverriddenState.Should().BeNull();
        stored.OverriddenBy.Should().BeNull();
        stored.DateCreated.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }
}
