using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using Xunit;
using static UKSF.Api.Tests.Http.HistoryFixtures;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestsHistoryPagingTests : IAsyncLifetime
{
    private const int Rows = 20;
    private ApiHost _host;
    private HttpClient _client;
    private string[] _newestFirst;

    public async Task InitializeAsync()
    {
        _host = await StartHost();
        var requests = Enumerable.Range(0, Rows).Select(_ => Request(CommandRequestType.Promotion, "merit", ReviewState.Approved)).ToList();
        requests[0].DisplayRecipient = "Pte.Selective.Z";
        requests[1].DisplayRecipient = "a.c";
        requests[2].DisplayRecipient = "abc";
        requests[3].DateCreated = Created.AddDays(1);
        await _host.Archive().InsertManyAsync(requests);
        _newestFirst = requests.OrderByDescending(x => x.DateCreated).ThenByDescending(x => ObjectId.Parse(x.Id)).Select(x => x.Id).ToArray();
        _client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static string[] Ids(JsonElement page)
    {
        return page.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("data").GetProperty("id").GetString()).ToArray();
    }

    [Fact]
    public async Task Adjacent_pages_with_tied_timestamps_are_ordered_by_id_without_overlap()
    {
        var first = await _client.GetHistory("?page=1&pageSize=3");
        var second = await _client.GetHistory("?page=2&pageSize=3");
        var third = await _client.GetHistory("?page=3&pageSize=3");

        Ids(first).Should().Equal(_newestFirst[..3]);
        Ids(second).Should().Equal(_newestFirst[3..6]);
        Ids(third).Should().Equal(_newestFirst[6..9]);
        first.GetProperty("totalCount").GetInt32().Should().Be(Rows);
    }

    [Fact]
    public async Task A_history_read_sorts_before_paging_under_a_database_time_limit()
    {
        _host.ClearCommands();

        await _client.GetHistory("?query=selective");

        var command = _host.LastCommand("aggregate", "commandRequestsArchive");
        command["maxTimeMS"].ToInt64().Should().Be(5000);
        command["pipeline"].AsBsonArray.Select(x => x.AsBsonDocument.GetElement(0).Name).Should().Equal("$match", "$sort", "$facet", "$limit");
    }

    [Fact]
    public async Task The_archive_has_a_newest_first_index_for_history()
    {
        var indexes = await (await _host.Archive().Indexes.ListAsync()).ToListAsync();

        indexes.Single(x => x["name"] == "ix_dateCreated_id")["key"].AsBsonDocument.ToString().Should().Be("{ \"dateCreated\" : -1, \"_id\" : -1 }");
    }

    [Fact]
    public async Task Each_page_runs_one_aggregate_command()
    {
        _host.ClearCommands();

        await _client.GetHistory("?page=2&pageSize=5&query=Fenwick");

        _host.CommandCount("aggregate", "commandRequestsArchive").Should().Be(1);
    }

    [Fact]
    public async Task A_selective_search_counts_and_returns_only_its_match()
    {
        var page = await _client.GetHistory("?query=selective");

        page.GetProperty("totalCount").GetInt32().Should().Be(1);
        page.GetProperty("data")[0].GetProperty("data").GetProperty("displayRecipient").GetString().Should().Be("Pte.Selective.Z");
    }

    [Fact]
    public async Task Regex_metacharacters_match_literally()
    {
        var page = await _client.GetHistory("?query=a.c");

        page.GetProperty("totalCount").GetInt32().Should().Be(1);
        page.GetProperty("data")[0].GetProperty("data").GetProperty("displayRecipient").GetString().Should().Be("a.c");
    }

    [Fact]
    public async Task A_blank_query_returns_everything_and_an_omitted_page_size_uses_the_default()
    {
        var page = await _client.GetHistory("?query=%20%20");

        page.GetProperty("totalCount").GetInt32().Should().Be(Rows);
        Ids(page).Should().Equal(_newestFirst[..15]);
    }

    [Fact]
    public async Task The_last_allowed_offset_is_served()
    {
        var page = await _client.GetHistory("?page=101&pageSize=100");

        page.GetProperty("totalCount").GetInt32().Should().Be(Rows);
        page.GetProperty("data").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("?page=102&pageSize=100")]
    [InlineData("?page=2147483647&pageSize=100")]
    [InlineData("?page=99999999999")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?pageSize=0")]
    public async Task Requests_outside_the_paging_budget_are_rejected_before_mongo(string queryString)
    {
        _host.ClearCommands();

        var response = await _client.GetAsync($"/commandrequests/history{queryString}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _host.CommandCount("aggregate", "commandRequestsArchive").Should().Be(0);
    }

    [Theory]
    [InlineData("ab%00c")]
    [InlineData("%00")]
    [InlineData("a%0Ab")]
    [InlineData("a%1Fb")]
    [InlineData("a%7Fb")]
    public async Task A_query_with_a_control_character_is_rejected_before_mongo(string query)
    {
        _host.ClearCommands();

        var response = await _client.GetAsync($"/commandrequests/history?query={query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        _host.CommandCount("aggregate", "commandRequestsArchive").Should().Be(0);
    }

    [Fact]
    public async Task An_overlong_query_is_rejected_before_mongo()
    {
        _host.ClearCommands();

        var response = await _client.GetAsync($"/commandrequests/history?query={new string('x', 101)}");
        var atLimit = await _client.GetHistory($"?query={new string('x', 100)}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        atLimit.GetProperty("totalCount").GetInt32().Should().Be(0);
        _host.CommandCount("aggregate", "commandRequestsArchive").Should().Be(1);
    }
}
