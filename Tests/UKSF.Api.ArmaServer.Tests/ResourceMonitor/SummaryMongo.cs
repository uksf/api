using System;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public sealed class SummaryMongo : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();

    public SummaryMongo()
    {
        Database = new MongoClient(_runner.ConnectionString).GetDatabase($"resources-{ObjectId.GenerateNewId()}");
        Store = new ResourceStore(Database);
        Clock.Setup(x => x.UtcNow()).Returns(() => Now);
    }

    public IMongoDatabase Database { get; }
    public ResourceStore Store { get; }
    public Mock<IClock> Clock { get; } = new();
    public DateTime Now { get; set; }

    public ResourceRunSummaryStore Summaries(int sampleCap = ResourceRunSummaryStore.DefaultSampleCap) => new(Database, Store, Clock.Object, sampleCap);

    public Task Prepare() => Store.EnsureCollectionsAsync(CancellationToken.None);

    public Task Insert(ResourceSample sample) => Store.InsertSampleAsync(false, sample, CancellationToken.None);

    public Task Save(ResourceRun run) => Store.SaveRunAsync(run, CancellationToken.None);

    public void Dispose() => _runner.Dispose();
}
