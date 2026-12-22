using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public static class CommandRequestCommit
{
    public static PipelineDefinition<DomainCommandRequest, DomainCommandRequest> Review(string reviewerId, ReviewState state)
    {
        return Stages(new BsonDocument("$set", new BsonDocument($"reviews.{reviewerId}", (int)state)), Outcome());
    }

    public static PipelineDefinition<DomainCommandRequest, DomainCommandRequest> Override(ReviewState state, string actorId)
    {
        return Stages(new BsonDocument("$set", new BsonDocument { { "overriddenState", (int)state }, { "overriddenBy", ObjectId.Parse(actorId) } }), Outcome());
    }

    private static PipelineDefinition<DomainCommandRequest, DomainCommandRequest> Stages(params BsonDocument[] stages)
    {
        return PipelineDefinition<DomainCommandRequest, DomainCommandRequest>.Create(stages);
    }

    private static BsonDocument Outcome()
    {
        var reviews = new BsonDocument("$objectToArray", new BsonDocument("$ifNull", new BsonArray { "$reviews", new BsonDocument() }));
        return new BsonDocument(
            "$set",
            new BsonDocument(
                "outcome",
                new BsonDocument(
                    "$switch",
                    new BsonDocument
                    {
                        {
                            "branches",
                            new BsonArray
                            {
                                When(Equal("$overriddenState", (int)ReviewState.Approved), (int)ReviewState.Approved),
                                When(Equal("$overriddenState", (int)ReviewState.Rejected), (int)ReviewState.Rejected),
                                When(EveryReview(reviews, (int)ReviewState.Approved), (int)ReviewState.Approved),
                                When(AnyReview(reviews, (int)ReviewState.Rejected), (int)ReviewState.Rejected)
                            }
                        },
                        { "default", "$outcome" }
                    }
                )
            )
        );
    }

    private static BsonDocument When(BsonDocument condition, int outcome)
    {
        return new BsonDocument { { "case", condition }, { "then", outcome } };
    }

    private static BsonDocument Equal(string field, int value)
    {
        return new BsonDocument("$eq", new BsonArray { field, value });
    }

    private static BsonDocument EveryReview(BsonDocument reviews, int value)
    {
        return new BsonDocument(
            "$and",
            new BsonArray
            {
                new BsonDocument("$gt", new BsonArray { new BsonDocument("$size", reviews), 0 }),
                new BsonDocument(
                    "$allElementsTrue",
                    new BsonDocument(
                        "$map",
                        new BsonDocument
                        {
                            { "input", reviews },
                            { "as", "review" },
                            { "in", new BsonDocument("$eq", new BsonArray { "$$review.v", value }) }
                        }
                    )
                )
            }
        );
    }

    private static BsonDocument AnyReview(BsonDocument reviews, int value)
    {
        return new BsonDocument(
            "$anyElementTrue",
            new BsonDocument(
                "$map",
                new BsonDocument
                {
                    { "input", reviews },
                    { "as", "review" },
                    { "in", new BsonDocument("$eq", new BsonArray { "$$review.v", value }) }
                }
            )
        );
    }
}
