using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Core.Events;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed partial class DevRunRecordMongoTests
{
    private readonly ConcurrentQueue<BsonDocument> _foundDocuments = new();

    private void OnCommandSucceeded(CommandSucceededEvent succeeded)
    {
        if (succeeded.CommandName != "find") return;
        foreach (var document in succeeded.Reply["cursor"]["firstBatch"].AsBsonArray) _foundDocuments.Enqueue(BsonDocument.Parse(document.ToJson()));
    }

    private BsonDocument StatusReadFromMongo(DevRunService service, string runId)
    {
        _foundDocuments.Clear();
        service.GetStatus(runId);
        return _foundDocuments.Single();
    }

    [Theory]
    [InlineData(500, 256)]
    [InlineData(5, 5)]
    [InlineData(null, null)]
    public async Task GetStatus_ReadsOnlyTheStatusFieldsAndTheResultPreviewFromMongo(int? resultLength, int? previewLength)
    {
        var service = Service();
        var runId = await Running(service, resultLength is { } length ? new string('r', length) : null);
        await service.AppendLogAsync(runId, "log-line");
        Stored(runId).Logs.Should().ContainSingle();

        var document = StatusReadFromMongo(service, runId);

        document.Names.Should().BeSubsetOf(["runId", "status", "startedAt", "completedAt", "resultPreview", "failureDetail"]);
        document["runId"].AsString.Should().Be(runId);
        document["resultPreview"].AsString.Should().Be(new string('r', previewLength ?? 0));
        service.GetStatus(runId).ResultPreview.Should().Be(previewLength is { } preview ? new string('r', preview) : null);
    }
}
