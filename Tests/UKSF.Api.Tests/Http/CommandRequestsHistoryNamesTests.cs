using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using Xunit;
using static UKSF.Api.Tests.Http.HistoryFixtures;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestsHistoryNamesTests : IAsyncLifetime
{
    private readonly string _majorOne = ObjectId.GenerateNewId().ToString();
    private readonly string _majorTwo = ObjectId.GenerateNewId().ToString();
    private readonly string _captain = ObjectId.GenerateNewId().ToString();
    private readonly string _unknownRank = ObjectId.GenerateNewId().ToString();
    private readonly string _overrider = ObjectId.GenerateNewId().ToString();
    private readonly string _missing = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        _host = await StartHost();
        await _host.Database.GetCollection<DomainRank>("ranks")
                   .InsertManyAsync([new DomainRank { Name = "Major", Abbreviation = "Maj" }, new DomainRank { Name = "Captain", Abbreviation = "Capt" }]);
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           Member(_majorOne, "Rupert", "Ashworth", "Major"),
                           Member(_majorTwo, "Helen", "Baird", "Major"),
                           Member(_captain, "Owen", "Carver", "Captain"),
                           Member(_unknownRank, "Ines", "Dorsey", "Brigadier"),
                           Member(_overrider, "Dana", "Kendrick", "Captain")
                       ]
                   );
        _client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainAccount Member(string id, string firstname, string lastname, string rank)
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = firstname,
            Lastname = lastname,
            Rank = rank,
            MembershipState = MembershipState.Member
        };
    }

    private DomainCommandRequest Reviewed(string recipient, params string[] reviewers)
    {
        var request = Request(CommandRequestType.Promotion, "merit", ReviewState.Approved);
        request.DisplayRecipient = recipient;
        request.Reviews = reviewers.ToDictionary(x => x, _ => ReviewState.Approved);
        return request;
    }

    private DomainCommandRequest Overridden(string recipient, params string[] reviewers)
    {
        var request = Reviewed(recipient, reviewers);
        request.OverriddenState = ReviewState.Approved;
        request.OverriddenBy = _overrider;
        return request;
    }

    private static List<string> Names(JsonElement items, string recipient)
    {
        var row = items.EnumerateArray().Single(x => x.GetProperty("data").GetProperty("displayRecipient").GetString() == recipient);
        return row.GetProperty("reviews").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
    }

    private static string OverriddenBy(JsonElement items, string recipient)
    {
        return items.EnumerateArray()
                    .Single(x => x.GetProperty("data").GetProperty("displayRecipient").GetString() == recipient)
                    .GetProperty("overriddenBy")
                    .GetString();
    }

    [Fact]
    public async Task A_page_of_repeated_and_distinct_reviewers_reads_accounts_once_and_ranks_once_with_caching_off()
    {
        await _host.Archive()
                   .InsertManyAsync(
                       [
                           Reviewed("one", _majorOne, _majorTwo),
                           Reviewed("two", _majorOne, _captain, _unknownRank),
                           Reviewed("three", _majorTwo, _missing),
                           Overridden("four", _captain),
                           Overridden("five", _majorOne)
                       ]
                   );
        await _client.GetHistory("?pageSize=100");
        _host.ClearCommands();

        var items = (await _client.GetHistory("?pageSize=100")).GetProperty("data");

        Names(items, "one").Should().Equal("Maj.Ashworth.R", "Maj.Baird.H");
        Names(items, "two").Should().Equal("Maj.Ashworth.R", "Capt.Carver.O", "Dorsey.I");
        Names(items, "three").Should().Equal("Maj.Baird.H", _missing);
        OverriddenBy(items, "four").Should().Be("Capt.Kendrick.D");
        OverriddenBy(items, "five").Should().Be("Capt.Kendrick.D");
        _host.CommandCount("find", "accounts").Should().Be(1);
        _host.CommandCount("aggregate", "accounts").Should().Be(0);
        (_host.CommandCount("find", "ranks") + _host.CommandCount("aggregate", "ranks")).Should().Be(1);
    }
}
