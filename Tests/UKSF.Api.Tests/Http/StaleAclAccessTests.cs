using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.Core;
using UKSF.Api.Signalr;
using Xunit;

namespace UKSF.Api.Tests.Http;

[Collection("access-fixes")]
public sealed class StaleAclAccessTests : IAsyncLifetime
{
    private readonly StaleAclAccessHost _host = new();

    public async Task InitializeAsync() => await _host.Start();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_discharged_explicit_board_member_is_denied_at_admission_read_and_dispatch()
    {
        var admitted = await _host.AdmitBoard(_host.ExplicitBoardId, _host.DischargedExplicitId, Permissions.Discharged, Permissions.Member, Permissions.Admin);
        var read = await _host.Client(_host.DischargedExplicitId).GetAsync($"/commentthread/{_host.BoardThreadId}");
        var boards = await _host.Client(_host.DischargedExplicitId).GetAsync($"/boards/{_host.ExplicitBoardId}");
        _host.Connections.Join(LiveDelivery.Board, "explicit-discharged", _host.DischargedExplicitId, _host.ExplicitBoardId);
        var sent = await _host.DispatchBoard(_host.ExplicitBoardId);

        await ExpectDenied(admitted, read, StaleAclAccessHost.BoardThreadSecret, sent, "explicit-discharged", boards, StaleAclAccessHost.ExplicitCard);
    }

    [Fact]
    public async Task A_discharged_unit_acl_member_is_denied_at_admission_read_and_dispatch()
    {
        var admitted = await _host.AdmitBoard(_host.UnitBoardId, _host.DischargedUnitId, Permissions.Discharged);
        var read = await _host.Client(_host.DischargedUnitId).GetAsync($"/commentthread/{_host.UnitThreadId}");
        _host.Connections.Join(LiveDelivery.Board, "unit-discharged", _host.DischargedUnitId, _host.UnitBoardId);
        var sent = await _host.DispatchBoard(_host.UnitBoardId);

        await ExpectDenied(admitted, read, StaleAclAccessHost.UnitThreadSecret, sent, "unit-discharged");
    }

    [Fact]
    public async Task A_deleted_account_on_an_acl_is_denied_at_admission_read_and_dispatch()
    {
        var admitted = await _host.AdmitBoard(_host.ExplicitBoardId, _host.DeletedId, Permissions.Member, Permissions.Admin);
        var read = await _host.Client(_host.DeletedId).GetAsync($"/commentthread/{_host.BoardThreadId}");
        _host.Connections.Join(LiveDelivery.Board, "deleted-acl", _host.DeletedId, _host.ExplicitBoardId);
        var sent = await _host.DispatchBoard(_host.ExplicitBoardId);

        await ExpectDenied(admitted, read, StaleAclAccessHost.BoardThreadSecret, sent, "deleted-acl", unauthorized: true);
    }

    [Fact]
    public async Task A_discharged_recruiter_still_on_the_roster_cannot_read_another_applicants_threads()
    {
        var publicAdmitted = await _host.AdmitThread(_host.PublicThreadId, _host.DischargedRecruiterId, Permissions.Discharged, Permissions.Recruiter);
        var internalAdmitted = await _host.AdmitThread(_host.InternalThreadId, _host.DischargedRecruiterId, Permissions.Discharged, Permissions.Recruiter);
        var client = _host.Client(_host.DischargedRecruiterId);
        var publicRead = await client.GetAsync($"/commentthread/{_host.PublicThreadId}");
        var internalRead = await client.GetAsync($"/commentthread/{_host.InternalThreadId}");
        _host.Connections.Join(LiveDelivery.Comment, "roster-public", _host.DischargedRecruiterId, _host.PublicThreadId);
        _host.Connections.Join(LiveDelivery.Comment, "roster-internal", _host.DischargedRecruiterId, _host.InternalThreadId);
        var publicSent = await _host.DispatchThread(_host.PublicThreadId);
        var internalSent = await _host.DispatchThread(_host.InternalThreadId);

        var failures = new List<string>();
        if (publicAdmitted) failures.Add("public thread admitted");
        if (internalAdmitted) failures.Add("internal thread admitted");
        await DenyRead(failures, "public", publicRead, StaleAclAccessHost.PublicSecret, StaleAclAccessHost.ApplicantName);
        await DenyRead(failures, "internal", internalRead, StaleAclAccessHost.InternalSecret);
        if (publicSent.Contains("roster-public")) failures.Add("public dispatch sent");
        if (internalSent.Contains("roster-internal")) failures.Add("internal dispatch sent");
        failures.Should().BeEmpty(string.Join("; ", failures));
    }

    [Fact]
    public async Task A_current_member_keeps_board_access_at_admission_read_and_dispatch()
    {
        var admitted = await _host.AdmitBoard(_host.ExplicitBoardId, _host.CurrentMemberId, Permissions.Confirmed);
        var unitAdmitted = await _host.AdmitBoard(_host.UnitBoardId, _host.CurrentMemberId, Permissions.Confirmed);
        var board = await _host.Client(_host.CurrentMemberId).GetAsync($"/boards/{_host.ExplicitBoardId}");
        var thread = await _host.Client(_host.CurrentMemberId).GetAsync($"/commentthread/{_host.BoardThreadId}");
        _host.Connections.Join(LiveDelivery.Board, "current-member", _host.CurrentMemberId, _host.ExplicitBoardId);
        var sent = await _host.DispatchBoard(_host.ExplicitBoardId);

        admitted.Should().BeTrue();
        unitAdmitted.Should().BeTrue();
        board.StatusCode.Should().Be(HttpStatusCode.OK);
        (await board.Content.ReadAsStringAsync()).Should().Contain(StaleAclAccessHost.ExplicitCard);
        thread.StatusCode.Should().Be(HttpStatusCode.OK);
        (await thread.Content.ReadAsStringAsync()).Should().Contain(StaleAclAccessHost.BoardThreadSecret);
        sent.Should().Contain("current-member");
    }

    [Fact]
    public async Task A_current_recruiter_can_read_public_and_internal_threads()
    {
        var publicAdmitted = await _host.AdmitThread(_host.PublicThreadId, _host.CurrentRecruiterId, Permissions.Member);
        var internalAdmitted = await _host.AdmitThread(_host.InternalThreadId, _host.CurrentRecruiterId, Permissions.Member);
        var client = _host.Client(_host.CurrentRecruiterId);
        var publicRead = await client.GetAsync($"/commentthread/{_host.PublicThreadId}");
        var internalRead = await client.GetAsync($"/commentthread/{_host.InternalThreadId}");
        _host.Connections.Join(LiveDelivery.Comment, "recruiter-public", _host.CurrentRecruiterId, _host.PublicThreadId);
        var sent = await _host.DispatchThread(_host.PublicThreadId);

        publicAdmitted.Should().BeTrue();
        internalAdmitted.Should().BeTrue();
        publicRead.StatusCode.Should().Be(HttpStatusCode.OK);
        internalRead.StatusCode.Should().Be(HttpStatusCode.OK);
        (await publicRead.Content.ReadAsStringAsync()).Should().Contain(StaleAclAccessHost.PublicSecret);
        (await internalRead.Content.ReadAsStringAsync()).Should().Contain(StaleAclAccessHost.InternalSecret);
        sent.Should().Contain("recruiter-public");
    }

    [Fact]
    public async Task An_applicant_can_read_their_own_public_thread_but_not_the_internal_thread()
    {
        var publicAdmitted = await _host.AdmitThread(_host.PublicThreadId, _host.ApplicantId, Permissions.Confirmed);
        var internalAdmitted = await _host.AdmitThread(_host.InternalThreadId, _host.ApplicantId, Permissions.Confirmed);
        var client = _host.Client(_host.ApplicantId);
        var publicRead = await client.GetAsync($"/commentthread/{_host.PublicThreadId}");
        var internalRead = await client.GetAsync($"/commentthread/{_host.InternalThreadId}");
        _host.Connections.Join(LiveDelivery.Comment, "owner-public", _host.ApplicantId, _host.PublicThreadId);
        _host.Connections.Join(LiveDelivery.Comment, "owner-internal", _host.ApplicantId, _host.InternalThreadId);
        var publicSent = await _host.DispatchThread(_host.PublicThreadId);
        var internalSent = await _host.DispatchThread(_host.InternalThreadId);

        publicAdmitted.Should().BeTrue();
        internalAdmitted.Should().BeFalse();
        publicRead.StatusCode.Should().Be(HttpStatusCode.OK);
        (await publicRead.Content.ReadAsStringAsync()).Should().Contain(StaleAclAccessHost.PublicSecret);
        internalRead.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await internalRead.Content.ReadAsStringAsync()).Should().NotContain(StaleAclAccessHost.InternalSecret);
        publicSent.Should().Contain("owner-public");
        internalSent.Should().NotContain("owner-internal");
    }

    private static async Task ExpectDenied(
        bool admitted,
        HttpResponseMessage read,
        string secret,
        List<string> sent,
        string connectionId,
        HttpResponseMessage boards = null,
        string card = null,
        bool unauthorized = false
    )
    {
        var failures = new List<string>();
        if (admitted) failures.Add("admitted");
        await DenyRead(failures, "thread", read, secret, unauthorized: unauthorized);
        if (boards is not null)
        {
            await DenyRead(failures, "board", boards, card);
        }

        if (sent.Contains(connectionId)) failures.Add($"dispatch sent to {connectionId}");
        failures.Should().BeEmpty(string.Join("; ", failures));
    }

    private static async Task DenyRead(
        List<string> failures,
        string name,
        HttpResponseMessage response,
        string secret,
        string extra = null,
        bool unauthorized = false
    )
    {
        var body = await response.Content.ReadAsStringAsync();
        var expected = unauthorized ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        if (response.StatusCode != expected) failures.Add($"{name} status {response.StatusCode} body {body}");
        if (body.Contains(secret)) failures.Add($"{name} leaked {secret}");
        if (extra is not null && body.Contains(extra)) failures.Add($"{name} leaked {extra}");
    }
}
