using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using Xunit;

namespace UKSF.Api.Tests.Http;

public class ProfileAuthorizationTests
{
    [Fact]
    public async Task Anonymous_requests_are_unauthorized()
    {
        await using var host = await ApiHost.Start();
        var client = host.Anonymous();
        var id = ObjectId.GenerateNewId().ToString();
        (await client.GetAsync($"/accounts/training?ids={id}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PutAsync($"/accounts/{id}/training", JsonContent.Create(new string[0]))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PatchAsync("/accounts/training", JsonContent.Create(new { }))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync($"/accounts/{id}/qualifications")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PutAsync($"/accounts/{id}/qualifications", JsonContent.Create(new { }))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync($"/accounts/{id}/deployments")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Authenticated_nonmember_cannot_read_self_training()
    {
        await using var host = await ApiHost.Start();
        var id = ObjectId.GenerateNewId().ToString();
        (await host.As(id).GetAsync($"/accounts/training?ids={id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Command_training_writes_dispatch_both_commands()
    {
        var handler = new Mock<IUpdateAccountTrainingCommandHandler>();
        await using var host = await ApiHost.Start(services => ApiHost.Replace(services, handler.Object));
        var id = ObjectId.GenerateNewId().ToString();
        var training = ObjectId.GenerateNewId().ToString();
        var client = host.As(id, Permissions.Command);
        var put = await client.PutAsync($"/accounts/{id}/training", JsonContent.Create(new[] { training }));
        var patch = await client.PatchAsync(
            "/accounts/training",
            JsonContent.Create(
                new
                {
                    accountIds = new[] { id },
                    trainingIds = new[] { training },
                    remove = true
                }
            )
        );
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        patch.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Verify(
            x => x.ExecuteAsync(It.Is<UpdateAccountTrainingCommand>(c => c.AccountId == id && c.TrainingIds.Count == 1 && c.TrainingIds[0] == training)),
            Times.Once
        );
        handler.Verify(
            x => x.ExecuteAsync(
                It.Is<BulkUpdateAccountTrainingCommand>(c => c.AccountIds.Count == 1 &&
                                                             c.AccountIds[0] == id &&
                                                             c.TrainingIds.Count == 1 &&
                                                             c.TrainingIds[0] == training &&
                                                             c.Remove
                )
            ),
            Times.Once
        );
    }
}
