using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class LoaReasonVisibilityTests : IAsyncLifetime
{
    private const string InChainReason = "zx-in-chain-reason";
    private const string OutOfChainReason = "zx-out-of-chain-reason";
    private readonly string _inChainRecipient = ObjectId.GenerateNewId().ToString();
    private readonly string _outOfChainRecipient = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        Mock<IGetPagedLoasQuery> loas = new();
        loas.Setup(x => x.ExecuteAsync(It.IsAny<GetPagedLoasQueryArgs>()))
            .ReturnsAsync(new PagedResult<DomainLoaWithAccount>(2, [Loa(_inChainRecipient, InChainReason), Loa(_outOfChainRecipient, OutOfChainReason)]));
        Mock<IChainOfCommandService> chainOfCommand = new();
        chainOfCommand.Setup(x => x.InContextChainOfCommand(_inChainRecipient)).Returns(true);

        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, loas.Object);
                ApiHost.Replace(services, chainOfCommand.Object);
                ApiHost.Replace(services, new Mock<ILoaContext>().Object);
                ApiHost.Replace(services, new Mock<ICommandRequestContext>().Object);
                ApiHost.Replace(services, new Mock<INotificationsService>().Object);
                services.AddTransient<ILoaMapper, LoaMapper>();
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainLoaWithAccount Loa(string recipient, string reason)
    {
        return new DomainLoaWithAccount
        {
            Recipient = recipient,
            Reason = reason,
            Start = new DateTime(2026, 3, 1),
            End = new DateTime(2026, 3, 5),
            Account = new DomainAccount
            {
                Id = recipient,
                Firstname = "Sam",
                Lastname = "Reed"
            }
        };
    }

    private async Task<(string Body, string InChain, string OutOfChain)> GetLoas(params string[] roles)
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), roles).GetAsync("/loa?page=1");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var reasons = JsonDocument.Parse(body)
                                  .RootElement.GetProperty("data")
                                  .EnumerateArray()
                                  .ToDictionary(x => x.GetProperty("inChainOfCommand").GetBoolean(), x => x.GetProperty("reason").GetString());
        return (body, reasons[true], reasons[false]);
    }

    [Theory]
    [InlineData(Permissions.Member)]
    [InlineData(Permissions.Member, Permissions.Personnel)]
    [InlineData(Permissions.Member, Permissions.Servers)]
    public async Task A_viewer_without_an_allowed_role_gets_reasons_only_for_their_chain_of_command(params string[] roles)
    {
        var (body, inChain, outOfChain) = await GetLoas(roles);

        inChain.Should().Be(InChainReason);
        outOfChain.Should().BeNull();
        body.Should().NotContain(OutOfChainReason);
    }

    [Theory]
    [InlineData(Permissions.Nco)]
    [InlineData(Permissions.Command)]
    [InlineData(Permissions.Recruiter)]
    public async Task Each_allowed_role_gets_every_reason(string role)
    {
        var (_, inChain, outOfChain) = await GetLoas(Permissions.Member, role);

        inChain.Should().Be(InChainReason);
        outOfChain.Should().Be(OutOfChainReason);
    }
}
