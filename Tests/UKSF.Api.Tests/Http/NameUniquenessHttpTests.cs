using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class NameUniquenessHttpTests : IAsyncLifetime
{
    private static readonly string AlphaUnit = ObjectId.GenerateNewId().ToString();
    private static readonly string BravoUnit = ObjectId.GenerateNewId().ToString();
    private static readonly string BravoRank = ObjectId.GenerateNewId().ToString();
    private static readonly string BravoRole = ObjectId.GenerateNewId().ToString();
    private static readonly string BravoTraining = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<IUnitsService>();
                services.AddMock<IGetUnitTreeQuery>();
                services.AddMock<IUnitTreeMapper>();
                services.AddMock<IMedicAttachmentService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IRolesContext, RolesContext>();
                services.AddSingleton<ITrainingsContext, TrainingsContext>();
                services.AddSingleton<ITrainingCategoriesContext, TrainingCategoriesContext>();
                services.AddTransient<ITrainingCategoriesService, TrainingCategoriesService>();
                services.AddTransient<IUpdateUnitCommandHandler, UpdateUnitCommandHandler>();
            }
        );
        await _host.Database.GetCollection<DomainUnit>("units")
                   .InsertManyAsync(
                       [
                           new DomainUnit
                           {
                               Id = AlphaUnit,
                               Name = "Alpha",
                               Shortname = "A",
                               Parent = ObjectId.Empty.ToString()
                           },
                           new DomainUnit
                           {
                               Id = BravoUnit,
                               Name = "Bravo",
                               Shortname = "B",
                               Parent = AlphaUnit
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainRank>("ranks")
                   .InsertManyAsync(
                       [
                           new DomainRank
                           {
                               Name = "Alpha",
                               TeamspeakGroup = "1",
                               Order = 0
                           },
                           new DomainRank
                           {
                               Id = BravoRank,
                               Name = "Bravo",
                               TeamspeakGroup = "2",
                               Order = 1
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainRole>("roles")
                   .InsertManyAsync([new DomainRole { Name = "Alpha" }, new DomainRole { Id = BravoRole, Name = "Bravo" }]);
        await _host.Database.GetCollection<DomainTraining>("training")
                   .InsertManyAsync(
                       [
                           new DomainTraining
                           {
                               Name = "Alpha",
                               ShortName = "A",
                               TeamspeakGroup = "1"
                           },
                           new DomainTraining
                           {
                               Id = BravoTraining,
                               Name = "Bravo",
                               ShortName = "B",
                               TeamspeakGroup = "2"
                           }
                       ]
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static HttpRequestMessage Write(string write)
    {
        var (method, path, body) = write switch
        {
            "create rank" => ("POST", "/ranks", (object)new { name = "alpha", teamspeakGroup = "7" }),
            "rename rank" => ("PATCH", "/ranks", new
            {
                id = BravoRank,
                name = " ALPHA ",
                teamspeakGroup = "2"
            }),
            "create role" => ("PUT", "/roles", new { name = "alpha" }),
            "rename role" => ("PATCH", "/roles", new { id = BravoRole, name = "ALPHA" }),
            "create training" => ("POST", "/trainings", new
            {
                name = "alpha",
                shortName = "Z",
                teamspeakGroup = "7"
            }),
            "rename training" => ("PATCH", "/trainings", new
            {
                id = BravoTraining,
                name = "ALPHA",
                shortName = "B",
                teamspeakGroup = "2"
            }),
            "create unit" => ("POST", "/units", new
            {
                name = "alpha",
                shortname = "Z",
                parent = AlphaUnit
            }),
            "rename unit" => ("PUT", $"/units/{BravoUnit}", new
            {
                name = "ALPHA",
                shortname = "B",
                parent = AlphaUnit
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(write), write, null)
        };
        return new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(body) };
    }

    private async Task<int> AlphaCount(string write)
    {
        var collection = write.Split(' ')[1] switch
        {
            "rank"     => "ranks",
            "role"     => "roles",
            "training" => "training",
            _          => "units"
        };
        var names = await _host.Database.GetCollection<BsonDocument>(collection).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        return names.Count(x => string.Equals((x.Contains("name") ? x["name"] : x["Name"]).AsString.Trim(), "alpha", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("create rank")]
    [InlineData("rename rank")]
    [InlineData("create role")]
    [InlineData("rename role")]
    [InlineData("create training")]
    [InlineData("rename training")]
    [InlineData("create unit")]
    [InlineData("rename unit")]
    public async Task A_name_already_used_in_another_case_is_refused_and_nothing_is_written(string write)
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command, Permissions.Admin).SendAsync(Write(write));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await AlphaCount(write)).Should().Be(1);
    }

    [Fact]
    public async Task A_unit_can_keep_its_own_name_on_edit()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Admin)
                                  .PutAsJsonAsync(
                                      $"/units/{BravoUnit}",
                                      new
                                      {
                                          name = "Bravo",
                                          shortname = "BB",
                                          parent = AlphaUnit
                                      }
                                  );

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }
}
