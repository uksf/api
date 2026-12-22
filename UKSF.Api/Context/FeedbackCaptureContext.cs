using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Models.Domain;

namespace UKSF.Api.Context;

public interface IFeedbackCaptureContext : IMongoContext<DomainFeedbackCapture>
{
    Task MarkResolved(string id, string note);
}

public class FeedbackCaptureContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainFeedbackCapture>(mongoCollectionFactory, eventBus, "feedbackCaptures"), IFeedbackCaptureContext
{
    public Task MarkResolved(string id, string note)
    {
        var update = Builders<DomainFeedbackCapture>.Update.Set(x => x.Status, "resolved").Set(x => x.ResolutionNote, note);
        return Update(id, update);
    }
}
