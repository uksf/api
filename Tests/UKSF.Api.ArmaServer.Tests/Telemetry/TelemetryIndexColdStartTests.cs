using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryIndexColdStartTests
{
    private static Mock<IMongoCollection<T>> Collection<T>(Func<CancellationToken, Task<string>> createIndex)
    {
        var collection = new Mock<IMongoCollection<T>>();
        collection.Setup(x => x.WithReadConcern(It.IsAny<ReadConcern>())).Returns(collection.Object);
        collection.Setup(x => x.WithWriteConcern(It.IsAny<WriteConcern>())).Returns(collection.Object);
        collection.Setup(x => x.WithReadPreference(It.IsAny<ReadPreference>())).Returns(collection.Object);
        var indexes = new Mock<IMongoIndexManager<T>>();
        indexes.Setup(x => x.CreateOneAsync(It.IsAny<CreateIndexModel<T>>(), It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
               .Returns<CreateIndexModel<T>, CreateOneIndexOptions, CancellationToken>((_, _, token) => createIndex(token));
        collection.Setup(x => x.Indexes).Returns(indexes.Object);
        return collection;
    }

    private static async Task<string> UntilCancelled(CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        return "never";
    }

    [Fact]
    public async Task StalledTokenIndexCreation_EndsWhenTheCallerCancels()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(x => x.GetCollection<TelemetryEntry>("telemetrySegments", It.IsAny<MongoCollectionSettings>()))
                .Returns(Collection<TelemetryEntry>(_ => Task.FromResult("ix_run_producer_segment")).Object);
        database.Setup(x => x.GetCollection<TelemetryToken>("telemetryTokens", It.IsAny<MongoCollectionSettings>()))
                .Returns(Collection<TelemetryToken>(UntilCancelled).Object);
        var index = new TelemetryIndex(database.Object);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var get = index.Get("run", 1, 1, cancellation.Token);
        var finished = await Task.WhenAny(get, Task.Delay(TimeSpan.FromSeconds(10)));

        finished.Should().BeSameAs(get);
        await get.Invoking(x => x).Should().ThrowAsync<OperationCanceledException>();
    }
}
