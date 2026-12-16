using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

[Collection("access-fixes")]
public sealed class CurrentAccessHttpTests : IAsyncLifetime
{
    private readonly CurrentAccessHost _host = new();

    public async Task InitializeAsync() => await _host.Start();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("0123456789abcdef01234567")]
    [InlineData("")]
    public async Task An_admin_token_without_a_current_account_is_unauthenticated(string accountId)
    {
        using var client = _host.Stale(accountId);
        using var response = await client.GetAsync("/gameservers/s1");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await SecretFree(response, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
    }

    [Fact]
    public async Task A_demoted_member_keeping_the_admin_token_cannot_read_a_private_board()
    {
        var list = await _host.Stale(_host.DemotedId).GetAsync("/boards");
        var detail = await _host.Stale(_host.DemotedId).GetAsync($"/boards/{_host.BoardId}");

        (await list.Content.ReadAsStringAsync()).Should().NotContain(CurrentAccessHost.BoardName);
        (await detail.Content.ReadAsStringAsync()).Should().NotContain(CurrentAccessHost.BoardCard);
        detail.IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task A_demoted_member_keeping_the_admin_token_cannot_read_post_or_delete_a_private_comment()
    {
        var client = _host.Stale(_host.DemotedId);
        var read = await client.GetAsync($"/commentthread/{_host.ThreadId}");
        var post = await client.PutAsJsonAsync($"/commentthread/{_host.ThreadId}", new { content = "zx-new-comment" });
        var delete = await client.PostAsync($"/commentthread/{_host.ThreadId}/{_host.DemotedCommentId}", null);

        (await read.Content.ReadAsStringAsync()).Should().NotContain(CurrentAccessHost.CommentSecret);
        read.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        post.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        delete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.Requests.Verify(x => x.SetRequestReviewState(It.IsAny<DomainCommandRequest>(), It.IsAny<string>(), It.IsAny<ReviewState>()), Times.Never);
    }

    [Fact]
    public async Task A_demoted_member_keeping_the_admin_token_cannot_review_or_override_command_requests()
    {
        var client = _host.Stale(_host.DemotedId);
        var review = await client.PatchAsJsonAsync($"/commandrequests/{_host.RequestId}", new { reviewState = (int)ReviewState.Approved, overriden = false });
        var over = await client.PatchAsJsonAsync($"/commandrequests/{_host.RequestId}", new { reviewState = (int)ReviewState.Rejected, overriden = true });

        review.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        over.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.Requests.Verify(x => x.SetRequestReviewState(It.IsAny<DomainCommandRequest>(), It.IsAny<string>(), It.IsAny<ReviewState>()), Times.Never);
        _host.Requests.Verify(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), It.IsAny<ReviewState>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task A_demoted_member_keeping_the_admin_token_cannot_read_recruitment_or_server_credentials()
    {
        var client = _host.Stale(_host.DemotedId);
        var detail = await client.GetAsync($"/recruitment/applications/{_host.ApplicantId}");
        var active = await client.GetAsync("/recruitment/applications/active");
        var completed = await client.GetAsync("/recruitment/applications/completed");
        var server = await client.GetAsync("/gameservers/s1");
        var list = await client.GetAsync("/gameservers");
        var name = await client.PostAsJsonAsync("/gameservers/Main", new { });

        await SecretFree(detail, CurrentAccessHost.RecruitmentDetail);
        await SecretFree(active, CurrentAccessHost.RecruitmentActive);
        await SecretFree(completed, CurrentAccessHost.RecruitmentCompleted);
        await SecretFree(server, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
        await SecretFree(list, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
        await SecretFree(name, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
        detail.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        active.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        completed.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        server.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_discharged_account_that_keeps_its_admin_flag_and_token_is_denied_the_same_boundaries()
    {
        var client = _host.Stale(_host.DischargedId);
        var board = await client.GetAsync("/boards");
        var read = await client.GetAsync($"/commentthread/{_host.ThreadId}");
        var post = await client.PutAsJsonAsync($"/commentthread/{_host.ThreadId}", new { content = "zx-discharged-post" });
        var delete = await client.PostAsync($"/commentthread/{_host.ThreadId}/{_host.DischargedCommentId}", null);
        var review = await client.PatchAsJsonAsync($"/commandrequests/{_host.RequestId}", new { reviewState = (int)ReviewState.Approved, overriden = false });
        var over = await client.PatchAsJsonAsync($"/commandrequests/{_host.RequestId}", new { reviewState = (int)ReviewState.Rejected, overriden = true });
        var detail = await client.GetAsync($"/recruitment/applications/{_host.ApplicantId}");
        var active = await client.GetAsync("/recruitment/applications/active");
        var completed = await client.GetAsync("/recruitment/applications/completed");
        var server = await client.GetAsync("/gameservers/s1");
        var list = await client.GetAsync("/gameservers");
        var name = await client.PostAsJsonAsync("/gameservers/Main", new { });

        (await board.Content.ReadAsStringAsync()).Should().NotContain(CurrentAccessHost.BoardName);
        (await read.Content.ReadAsStringAsync()).Should().NotContain(CurrentAccessHost.CommentSecret);
        read.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        post.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        delete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        review.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        over.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await SecretFree(detail, CurrentAccessHost.RecruitmentDetail);
        await SecretFree(active, CurrentAccessHost.RecruitmentActive);
        await SecretFree(completed, CurrentAccessHost.RecruitmentCompleted);
        await SecretFree(server, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
        await SecretFree(list, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
        await SecretFree(name, CurrentAccessHost.ServerPassword, CurrentAccessHost.AdminPassword);
    }

    [Fact]
    public async Task A_current_admin_is_still_allowed_with_a_member_only_token()
    {
        var client = _host.CurrentAdmin();
        var board = await client.GetAsync("/boards");
        var detail = await client.GetAsync($"/boards/{_host.BoardId}");
        var read = await client.GetAsync($"/commentthread/{_host.ThreadId}");
        var recruitment = await client.GetAsync($"/recruitment/applications/{_host.ApplicantId}");
        var server = await client.GetAsync("/gameservers/s1");

        board.StatusCode.Should().Be(HttpStatusCode.OK);
        (await board.Content.ReadAsStringAsync()).Should().Contain(CurrentAccessHost.BoardName);
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
        (await detail.Content.ReadAsStringAsync()).Should().Contain(CurrentAccessHost.BoardCard);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadAsStringAsync()).Should().Contain(CurrentAccessHost.CommentSecret);
        recruitment.StatusCode.Should().Be(HttpStatusCode.OK);
        (await recruitment.Content.ReadAsStringAsync()).Should().Contain(CurrentAccessHost.RecruitmentDetail);
        server.StatusCode.Should().Be(HttpStatusCode.OK);
        (await server.Content.ReadAsStringAsync()).Should().Contain(CurrentAccessHost.ServerPassword);
    }

    private static async Task SecretFree(HttpResponseMessage response, params string[] secrets)
    {
        var body = await response.Content.ReadAsStringAsync();
        foreach (var secret in secrets)
        {
            body.Should().NotContain(secret);
        }
    }
}
