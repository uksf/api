using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class CommandRequestCompletionOutcomeTests : IDisposable
{
    private readonly string _reviewerId = ObjectId.GenerateNewId().ToString();
    private readonly string _loaId = ObjectId.GenerateNewId().ToString();
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly CommandRequestContext _commandRequestContext;
    private readonly Mock<ILoaService> _loaService = new();
    private readonly CommandRequestCompletionService _subject;

    public CommandRequestCompletionOutcomeTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"completion-{ObjectId.GenerateNewId()}");
        var factory = new MongoCollectionFactory(_database);
        Mock<IVariablesService> variables = new();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(false);
        _commandRequestContext = new CommandRequestContext(factory, new Mock<IEventBus>().Object, variables.Object);
        var archiveContext = new CommandRequestArchiveContext(factory, new Mock<IEventBus>().Object);
        var commandRequestService = new CommandRequestService(null, null, _commandRequestContext, archiveContext, null, null, null, null, null, null);

        Mock<ICommandRequestsClient> hubClients = new();
        hubClients.Setup(x => x.ReceiveRequestUpdate()).Returns(Task.CompletedTask);
        Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>> hub = new();
        hub.Setup(x => x.Clients.All).Returns(hubClients.Object);

        _subject = new CommandRequestCompletionService(
            null,
            _commandRequestContext,
            null,
            null,
            commandRequestService,
            null,
            _loaService.Object,
            null,
            hub.Object,
            null,
            new Mock<IHttpContextService>().Object,
            new Mock<IDisplayNameService>().Object,
            new Mock<IUksfLogger>().Object,
            null
        );
    }

    public void Dispose()
    {
        _runner.Dispose();
    }

    private async Task<string> SeedLoaRequest(ReviewState vote)
    {
        var request = new DomainCommandRequest
        {
            Type = CommandRequestType.Loa,
            Value = _loaId,
            DisplayFrom = "2026-03-01",
            DisplayValue = "2026-03-05",
            Reviews = new Dictionary<string, ReviewState> { [_reviewerId] = vote }
        };
        await _database.GetCollection<DomainCommandRequest>("commandRequests").InsertOneAsync(request);
        return request.Id;
    }

    private DomainCommandRequest Live(string requestId)
    {
        return _database.GetCollection<DomainCommandRequest>("commandRequests").Find(x => x.Id == requestId).SingleOrDefault();
    }

    [Fact]
    public async Task A_request_whose_outcome_another_caller_claimed_is_left_to_that_caller()
    {
        var requestId = await SeedLoaRequest(ReviewState.Approved);
        await _database.GetCollection<DomainCommandRequest>("commandRequests")
                       .UpdateOneAsync(x => x.Id == requestId, Builders<DomainCommandRequest>.Update.Set(x => x.Outcome, ReviewState.Rejected));

        await _subject.Resolve(requestId);

        _loaService.Verify(x => x.SetLoaState(It.IsAny<string>(), It.IsAny<LoaReviewState>()), Times.Never);
        Live(requestId).Outcome.Should().Be(ReviewState.Rejected);
        _database.GetCollection<DomainCommandRequest>("commandRequestsArchive").CountDocuments(x => x.Id == requestId).Should().Be(0);
    }

    [Fact]
    public async Task Resolving_the_same_request_twice_applies_its_effect_once()
    {
        var requestId = await SeedLoaRequest(ReviewState.Approved);

        await Task.WhenAll(_subject.Resolve(requestId), _subject.Resolve(requestId));

        _loaService.Verify(x => x.SetLoaState(_loaId, LoaReviewState.Approved), Times.Once);
        Archived(requestId).Outcome.Should().Be(ReviewState.Approved);
    }

    [Fact]
    public async Task A_request_that_is_gone_resolves_to_nothing()
    {
        var resolve = () => _subject.Resolve(ObjectId.GenerateNewId().ToString());

        await resolve.Should().NotThrowAsync();
        _loaService.Verify(x => x.SetLoaState(It.IsAny<string>(), It.IsAny<LoaReviewState>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_effect_releases_the_claim_so_the_request_can_resolve_again()
    {
        var requestId = await SeedLoaRequest(ReviewState.Approved);
        _loaService.Setup(x => x.SetLoaState(_loaId, LoaReviewState.Approved)).ThrowsAsync(new InvalidOperationException("boom"));

        var resolve = () => _subject.Resolve(requestId);

        await resolve.Should().ThrowAsync<InvalidOperationException>();
        Live(requestId).Outcome.Should().BeNull();
    }

    private void VoteChangesWhileApplying(string requestId, ReviewState newVote)
    {
        _loaService.Setup(x => x.SetLoaState(_loaId, It.IsAny<LoaReviewState>()))
                   .Returns(() => _commandRequestContext.Update(requestId, Builders<DomainCommandRequest>.Update.Set($"reviews.{_reviewerId}", newVote)));
    }

    private DomainCommandRequest Archived(string requestId)
    {
        return _database.GetCollection<DomainCommandRequest>("commandRequestsArchive").Find(x => x.Id == requestId).Single();
    }

    [Theory]
    [InlineData(ReviewState.Approved, LoaReviewState.Approved)]
    [InlineData(ReviewState.Rejected, LoaReviewState.Rejected)]
    public async Task The_applied_outcome_is_archived_even_when_a_vote_changes_before_archival(ReviewState decision, LoaReviewState applied)
    {
        var requestId = await SeedLoaRequest(decision);
        VoteChangesWhileApplying(requestId, ReviewState.Pending);

        await _subject.Resolve(requestId);

        _loaService.Verify(x => x.SetLoaState(_loaId, applied), Times.Once);
        _loaService.Verify(x => x.SetLoaState(_loaId, It.IsAny<LoaReviewState>()), Times.Once);
        var archived = Archived(requestId);
        archived.Outcome.Should().Be(decision);
        archived.Reviews[_reviewerId].Should().Be(ReviewState.Pending);
        _database.GetCollection<DomainCommandRequest>("commandRequests").CountDocuments(x => x.Id == requestId).Should().Be(0);
    }
}
