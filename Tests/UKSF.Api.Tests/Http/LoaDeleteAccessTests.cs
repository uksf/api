using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class LoaDeleteAccessTests : IAsyncLifetime
{
    private readonly string _loaId = ObjectId.GenerateNewId().ToString();
    private readonly string _ownerId = ObjectId.GenerateNewId().ToString();
    private readonly string _requestId = ObjectId.GenerateNewId().ToString();
    private Mock<IChainOfCommandService> _chainOfCommand;
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<INotificationsService>();
                services.AddMock<IGetPagedLoasQuery>();
                services.AddMock<ILoaMapper>();
                _chainOfCommand = services.AddMock<IChainOfCommandService>();
                _chainOfCommand.Setup(x => x.InContextChainOfCommand(It.IsAny<string>())).Returns(false);
                services.AddSingleton<ILoaContext, LoaContext>();
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
            }
        );
        await _host.Database.GetCollection<DomainLoa>("loas")
        .InsertOneAsync(
            new DomainLoa
            {
                Id = _loaId,
                Recipient = _ownerId,
                Start = DateTime.UtcNow.AddDays(1),
                End = DateTime.UtcNow.AddDays(3)
            }
        );
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .InsertOneAsync(
                       new DomainCommandRequest
                       {
                           Id = _requestId,
                           Type = CommandRequestType.Loa,
                           Value = _loaId,
                           Recipient = _ownerId,
                           Requester = _ownerId,
                           Reviews = new Dictionary<string, ReviewState>()
                       }
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private Task<long> Count<T>(string collection) => _host.Database.GetCollection<T>(collection).CountDocumentsAsync(FilterDefinition<T>.Empty);

    [Fact]
    public async Task A_member_outside_the_chain_of_command_without_personnel_cannot_delete_and_both_records_remain()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member).DeleteAsync($"/loa/{_loaId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Count<DomainLoa>("loas")).Should().Be(1);
        (await Count<DomainCommandRequest>("commandRequests")).Should().Be(1);
    }

    [Fact]
    public async Task The_members_chain_of_command_can_delete_and_both_records_are_removed()
    {
        _chainOfCommand.Setup(x => x.InContextChainOfCommand(_ownerId)).Returns(true);

        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member).DeleteAsync($"/loa/{_loaId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await Count<DomainLoa>("loas")).Should().Be(0);
        (await Count<DomainCommandRequest>("commandRequests")).Should().Be(0);
    }

    [Fact]
    public async Task Personnel_can_delete_and_both_records_are_removed()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Personnel).DeleteAsync($"/loa/{_loaId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await Count<DomainLoa>("loas")).Should().Be(0);
        (await Count<DomainCommandRequest>("commandRequests")).Should().Be(0);
    }
}
