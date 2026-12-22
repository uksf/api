using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class VariablesAuditTests : IAsyncLifetime
{
    private const string Key = "ZX_SECRET_KEY";
    private const string FirstValue = "zx-first-secret-value";
    private const string SecondValue = "zx-second-secret-value";
    private readonly ConcurrentQueue<string> _audits = new();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IUksfLogger>()
                        .Setup(x => x.LogAudit(It.IsAny<string>(), It.IsAny<string>()))
                        .Callback<string, string>((message, _) => _audits.Enqueue(message));
                services.AddSingleton<IVariablesContext, VariablesContext>();
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Adding_editing_and_deleting_a_variable_audits_the_key_without_any_value()
    {
        var admin = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

        var add = await admin.PutAsJsonAsync("/variables", new { key = Key, item = FirstValue });
        var edit = await admin.PatchAsJsonAsync("/variables", new { key = Key, item = SecondValue });
        var delete = await admin.DeleteAsync($"/variables/{Key}");

        add.StatusCode.Should().Be(HttpStatusCode.OK, await add.Content.ReadAsStringAsync());
        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
        delete.StatusCode.Should().Be(HttpStatusCode.OK, await delete.Content.ReadAsStringAsync());
        _audits.Should().Equal($"VariableItem added '{Key}'", $"VariableItem '{Key}' updated", $"VariableItem deleted '{Key}'");
    }
}
