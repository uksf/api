using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using Xunit;
using static UKSF.Api.Tests.Http.HistoryFixtures;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestsHistoryOutcomeTests : IAsyncLifetime
{
    private readonly string _reviewerId = ObjectId.GenerateNewId().ToString();
    private readonly string _overriderId = ObjectId.GenerateNewId().ToString();
    private readonly string _missingId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        _host = await StartHost();
        await _host.Database.GetCollection<DomainRank>("ranks").InsertOneAsync(new DomainRank { Name = "Major", Abbreviation = "Maj" });
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount
                           {
                               Id = _reviewerId,
                               Firstname = "Rupert",
                               Lastname = "Ashworth",
                               Rank = "Major",
                               MembershipState = MembershipState.Member
                           },
                           new DomainAccount
                           {
                               Id = _overriderId,
                               Firstname = "Dana",
                               Lastname = "Kendrick",
                               MembershipState = MembershipState.Member
                           }
                       ]
                   );
        _client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private async Task<JsonElement> Seed(params DomainCommandRequest[] requests)
    {
        await _host.Archive().InsertManyAsync(requests);
        _host.ClearCommands();
        return (await _client.GetHistory("?pageSize=100")).GetProperty("data");
    }

    private static DomainCommandRequest Reviewed(string recipient, Dictionary<string, ReviewState> reviews)
    {
        var request = Request(CommandRequestType.Promotion, "merit", ReviewState.Approved);
        request.DisplayRecipient = recipient;
        request.Reviews = reviews;
        return request;
    }

    private static JsonElement Row(JsonElement items, string recipient)
    {
        return items.EnumerateArray().Single(x => x.GetProperty("data").GetProperty("displayRecipient").GetString() == recipient);
    }

    [Fact]
    public async Task A_legacy_row_without_terminal_evidence_is_unknown_not_rejected()
    {
        var items = await Seed(Reviewed("pending", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Pending }));

        Row(items, "pending").GetProperty("state").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_legacy_row_with_omitted_or_empty_reviews_and_no_terminal_evidence_is_unknown()
    {
        var omitted = Reviewed("omitted", []);
        var empty = Reviewed("empty", []);
        var overridden = Reviewed("overridden", []);
        overridden.OverriddenState = ReviewState.Approved;
        overridden.OverriddenBy = _overriderId;
        await _host.Archive().InsertManyAsync([omitted, empty, overridden]);
        await _host.Archive().UpdateOneAsync(x => x.Id == omitted.Id, Builders<DomainCommandRequest>.Update.Unset(x => x.Reviews));

        var items = (await _client.GetHistory("?pageSize=100")).GetProperty("data");

        _host.Archive()
             .Find(x => x.Id == omitted.Id)
             .Project(Builders<DomainCommandRequest>.Projection.Include(x => x.Reviews))
             .Single()
             .ElementCount.Should()
             .Be(1);
        Row(items, "omitted").GetProperty("state").ValueKind.Should().Be(JsonValueKind.Null);
        Row(items, "omitted").GetProperty("reviews").GetArrayLength().Should().Be(0);
        Row(items, "empty").GetProperty("state").ValueKind.Should().Be(JsonValueKind.Null);
        Row(items, "overridden").GetProperty("state").GetInt32().Should().Be((int)ReviewState.Approved);
    }

    [Fact]
    public async Task A_legacy_row_keeps_its_terminal_votes_and_a_recorded_outcome_wins_over_votes()
    {
        var recorded = Reviewed("recorded", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Pending });
        recorded.Outcome = ReviewState.Rejected;

        var items = await Seed(
            Reviewed("approved", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Approved }),
            Reviewed("rejected", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Rejected }),
            recorded
        );

        Row(items, "approved").GetProperty("state").GetInt32().Should().Be((int)ReviewState.Approved);
        Row(items, "rejected").GetProperty("state").GetInt32().Should().Be((int)ReviewState.Rejected);
        Row(items, "recorded").GetProperty("state").GetInt32().Should().Be((int)ReviewState.Rejected);
    }

    [Fact]
    public async Task Reviewer_and_override_names_resolve_with_one_account_read_per_page()
    {
        var overridden = Reviewed("overridden-1", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Pending });
        overridden.OverriddenState = ReviewState.Approved;
        overridden.OverriddenBy = _overriderId;
        var overriddenAgain = Reviewed("overridden-2", new Dictionary<string, ReviewState> { [_missingId] = ReviewState.Rejected });
        overriddenAgain.OverriddenState = ReviewState.Rejected;
        overriddenAgain.OverriddenBy = _overriderId;

        var items = await Seed(
            Reviewed("reviewed-1", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Approved }),
            Reviewed("reviewed-2", new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Approved, [_missingId] = ReviewState.Approved }),
            overridden,
            overriddenAgain
        );

        Row(items, "reviewed-1").GetProperty("reviews")[0].GetProperty("name").GetString().Should().Be("Maj.Ashworth.R");
        Row(items, "reviewed-2")
            .GetProperty("reviews")
            .EnumerateArray()
            .Select(x => x.GetProperty("name").GetString())
            .Should()
            .Equal("Maj.Ashworth.R", _missingId);
        Row(items, "overridden-1").GetProperty("overriddenBy").GetString().Should().Be("Kendrick.D");
        Row(items, "overridden-2").GetProperty("overriddenBy").GetString().Should().Be("Kendrick.D");
        Row(items, "overridden-2").GetProperty("reviews")[0].GetProperty("name").GetString().Should().Be(_missingId);
        _host.CommandCount("find", "accounts").Should().Be(1);
        _host.IdBatchReads("accounts").Should().Be(1);
    }
}
