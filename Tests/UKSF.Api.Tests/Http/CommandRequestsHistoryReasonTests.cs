using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using Xunit;
using static UKSF.Api.Tests.Http.HistoryFixtures;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestsHistoryReasonTests : IAsyncLifetime
{
    private const string DischargeApprovedReason = "zx-approved-discharge-medical";
    private const string DischargeRejectedReason = "zx-rejected-discharge-conduct";
    private const string LoaReason = "zx-loa-family";
    private const string PromotionReason = "zx-promotion-merit";
    private readonly string _viewerId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await StartHost();
        await _host.Archive()
                   .InsertManyAsync(
                       [
                           Request(CommandRequestType.Discharge, DischargeApprovedReason, ReviewState.Approved),
                           Request(CommandRequestType.Discharge, DischargeRejectedReason, ReviewState.Rejected),
                           Request(CommandRequestType.Loa, LoaReason, ReviewState.Approved),
                           Request(CommandRequestType.Promotion, PromotionReason, ReviewState.Approved)
                       ]
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Anonymous_is_401_and_a_member_without_command_is_403()
    {
        var anonymous = await _host.Anonymous().GetAsync("/commandrequests/history");
        var member = await _host.As(_viewerId, Permissions.Member).GetAsync("/commandrequests/history");

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        member.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Command_only_never_receives_a_discharge_reason_in_any_field()
    {
        var client = _host.As(_viewerId, Permissions.Member, Permissions.Command);
        var response = await client.GetAsync("/commandrequests/history?pageSize=100");
        var body = await response.Content.ReadAsStringAsync();
        var items = JsonDocument.Parse(body).RootElement.GetProperty("data").EnumerateArray().ToList();
        var discharges = items.Where(x => x.GetProperty("data").GetProperty("type").GetString() == CommandRequestType.Discharge).ToList();

        body.Should().NotContain(DischargeApprovedReason).And.NotContain(DischargeRejectedReason);
        discharges.Should().HaveCount(2);
        discharges.Select(x => x.GetProperty("displayReason").ValueKind).Should().AllBeEquivalentTo(JsonValueKind.Null);
        discharges.Select(x => x.GetProperty("reasonHidden").GetBoolean()).Should().AllBeEquivalentTo(true);
    }

    [Theory]
    [InlineData(DischargeApprovedReason)]
    [InlineData(DischargeRejectedReason)]
    public async Task Command_only_cannot_find_or_count_a_discharge_by_its_reason(string reason)
    {
        var page = await _host.As(_viewerId, Permissions.Member, Permissions.Command).GetHistory($"?query={reason}");

        page.GetProperty("totalCount").GetInt32().Should().Be(0);
        page.GetProperty("data").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData(Permissions.Personnel)]
    [InlineData(Permissions.Nco)]
    [InlineData(Permissions.Recruiter)]
    public async Task Command_with_a_discharges_role_sees_and_finds_discharge_reasons(string role)
    {
        var client = _host.As(_viewerId, Permissions.Member, Permissions.Command, role);

        var approved = await client.GetHistory($"?query={DischargeApprovedReason}");
        var rejected = await client.GetHistory($"?query={DischargeRejectedReason}");

        approved.GetProperty("totalCount").GetInt32().Should().Be(1);
        approved.GetProperty("data")[0].GetProperty("displayReason").GetString().Should().Be(DischargeApprovedReason);
        approved.GetProperty("data")[0].GetProperty("reasonHidden").GetBoolean().Should().BeFalse();
        rejected.GetProperty("totalCount").GetInt32().Should().Be(1);
        rejected.GetProperty("data")[0].GetProperty("displayReason").GetString().Should().Be(DischargeRejectedReason);
    }

    [Theory]
    [InlineData(LoaReason)]
    [InlineData(PromotionReason)]
    public async Task Command_sees_and_finds_loa_and_ordinary_request_reasons(string reason)
    {
        var page = await _host.As(_viewerId, Permissions.Member, Permissions.Command).GetHistory($"?query={reason}");

        page.GetProperty("totalCount").GetInt32().Should().Be(1);
        page.GetProperty("data")[0].GetProperty("displayReason").GetString().Should().Be(reason);
    }

    [Fact]
    public async Task Each_item_carries_only_the_allow_listed_fields()
    {
        var page = await _host.As(_viewerId, Permissions.Member, Permissions.Command).GetHistory($"?query={PromotionReason}");
        var item = page.GetProperty("data")[0];

        page.EnumerateObject().Select(x => x.Name).Should().BeEquivalentTo("data", "totalCount");
        item.EnumerateObject()
            .Select(x => x.Name)
            .Should()
            .BeEquivalentTo("data", "displayReason", "reasonHidden", "displayType", "colorKey", "state", "overridden", "overriddenBy", "reviews");
        item.GetProperty("data")
            .EnumerateObject()
            .Select(x => x.Name)
            .Should()
            .BeEquivalentTo("id", "type", "dateCreated", "displayRecipient", "displayRequester", "displayFrom", "displayValue");
        item.GetProperty("displayType").GetString().Should().Be("Promotion");
        item.GetProperty("colorKey").GetString().Should().Be("promotion");
        item.GetProperty("reviews")[0].EnumerateObject().Select(x => x.Name).Should().BeEquivalentTo("id", "name", "state");
    }
}
