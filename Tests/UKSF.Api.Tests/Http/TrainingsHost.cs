using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Tests.Http;

public static class TrainingsHost
{
    public static Task<ApiHost> Start(bool memoryCache = false)
    {
        return ApiHost.Start(
            services =>
            {
                services.AddSingleton<ITrainingsContext, TrainingsContext>();
                services.AddSingleton<ITrainingCategoriesContext, TrainingCategoriesContext>();
                services.AddTransient<ITrainingCategoriesService, TrainingCategoriesService>();
                services.AddHostedService<TrainingCategoryIndexes>();
            },
            memoryCache
        );
    }

    public static HttpClient Commander(this ApiHost host) => host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);

    public static HttpClient Member(this ApiHost host) => host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member);

    public static async Task<string> AddCategory(this ApiHost host, string name)
    {
        var response = await host.Commander().PostAsJsonAsync("/training-categories", new { name });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).EnumerateArray().Single(x => x.GetProperty("name").GetString() == name.Trim()).GetProperty("id").GetString();
    }

    public static async Task<string> InsertTraining(this ApiHost host, string name, string categoryId)
    {
        var training = new DomainTraining
        {
            Name = name,
            ShortName = name,
            TeamspeakGroup = "1",
            CategoryId = categoryId
        };
        await host.Trainings().InsertOneAsync(training);
        return training.Id;
    }

    public static IMongoCollection<DomainTraining> Trainings(this ApiHost host) => host.Database.GetCollection<DomainTraining>("training");

    public static IMongoCollection<DomainTrainingCategory> Categories(this ApiHost host) =>
        host.Database.GetCollection<DomainTrainingCategory>("trainingCategories");

    public static async Task<DomainTraining> StoredTraining(this ApiHost host, string id) => await host.Trainings().Find(x => x.Id == id).SingleAsync();

    public static async Task<string> StoredCategoryId(this ApiHost host, string trainingId) => (await host.StoredTraining(trainingId)).CategoryId;

    public static async Task<List<string>> StoredCategoryNames(this ApiHost host) =>
        (await host.Categories().Find(FilterDefinition<DomainTrainingCategory>.Empty).ToListAsync()).Select(x => x.Name).ToList();

    public static async Task<JsonElement> Json(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    public static IEnumerable<string> PropertyNames(JsonElement element) => element.EnumerateObject().Select(x => x.Name);
}
