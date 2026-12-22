using System;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Models.Domain;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FeedbackCaptureContextTests : IDisposable
{
    private const string OlderId = "65a000000000000000000002";
    private const string NewerId = "65a000000000000000000001";
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly FeedbackCaptureContext _subject;

    public FeedbackCaptureContextTests()
    {
        var database = new MongoClient(_runner.ConnectionString).GetDatabase($"feedback-{ObjectId.GenerateNewId()}");
        _subject = new FeedbackCaptureContext(new MongoCollectionFactory(database), new Mock<IEventBus>().Object, database);
    }

    public void Dispose()
    {
        _runner.Dispose();
    }

    [Fact]
    public async Task The_list_is_newest_first_and_carries_no_screenshot()
    {
        await _subject.Add(Capture(OlderId, 1));
        await _subject.Add(Capture(NewerId, 2));

        var list = _subject.NewestFirstWithoutScreenshots();

        list.Select(x => x.Id).Should().Equal(NewerId, OlderId);
        list.Select(x => x.Route).Should().Equal("/day/2", "/day/1");
        list.Should().OnlyContain(x => x.Screenshot == null);
    }

    [Fact]
    public async Task MarkResolved_sets_the_status_and_note_and_keeps_the_screenshot()
    {
        await _subject.Add(Capture(OlderId, 1));

        await _subject.MarkResolved(OlderId, "fixed");

        var stored = _subject.GetSingle(OlderId);
        stored.Status.Should().Be("resolved");
        stored.ResolutionNote.Should().Be("fixed");
        stored.Screenshot.Should().Equal(1, 2, 3);
    }

    private static DomainFeedbackCapture Capture(string id, int day)
    {
        return new DomainFeedbackCapture
        {
            Id = id,
            CreatedAt = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc),
            Status = "queued",
            Route = $"/day/{day}",
            Screenshot = [1, 2, 3]
        };
    }
}
