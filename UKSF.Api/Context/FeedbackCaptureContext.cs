using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Context;

public interface IFeedbackCaptureContext : IMongoContext<DomainFeedbackCapture>
{
    List<DomainFeedbackCapture> NewestFirstWithoutScreenshots();
    Task MarkResolved(string id, string note);
}

public class FeedbackCaptureContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database)
    : MongoContext<DomainFeedbackCapture>(mongoCollectionFactory, eventBus, Collection), IFeedbackCaptureContext
{
    public const string Collection = "feedbackCaptures";

    public List<DomainFeedbackCapture> NewestFirstWithoutScreenshots()
    {
        return database.GetCollection<DomainFeedbackCapture>(Collection)
                       .Aggregate()
                       .SortByDescending(x => x.CreatedAt)
                       .Limit(FeedbackCaptureLimits.ListMax)
                       .Project<DomainFeedbackCapture>(Builders<DomainFeedbackCapture>.Projection.Exclude(x => x.Screenshot))
                       .ToList();
    }

    public Task MarkResolved(string id, string note)
    {
        var update = Builders<DomainFeedbackCapture>.Update.Set(x => x.Status, FeedbackCaptureStatus.Resolved);
        return Update(id, note is null ? update : update.Set(x => x.ResolutionNote, note));
    }
}
