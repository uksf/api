using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Tests.Http;

public static class HistoryFixtures
{
    public static readonly DateTime Created = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    public static Task<ApiHost> StartHost()
    {
        return ApiHost.Start(services =>
            {
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<ICommandRequestService>(new CommandRequestService(null, null, null, null, null, null, null, null, null, null));
            }
        );
    }

    public static IMongoCollection<DomainCommandRequest> Archive(this ApiHost host)
    {
        return host.Database.GetCollection<DomainCommandRequest>("commandRequestsArchive");
    }

    public static DomainCommandRequest Request(string type, string reason, ReviewState vote, DateTime? created = null)
    {
        return new DomainCommandRequest
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Type = type,
            Reason = reason,
            DateCreated = created ?? Created,
            DisplayRecipient = "Cpl.Fenwick.A",
            DisplayRequester = "Sgt.Holt.B",
            DisplayFrom = "From",
            DisplayValue = "To",
            Recipient = ObjectId.GenerateNewId().ToString(),
            Requester = ObjectId.GenerateNewId().ToString(),
            Value = "secret-value",
            SecondaryValue = "secret-secondary",
            Reviews = new Dictionary<string, ReviewState> { [ObjectId.GenerateNewId().ToString()] = vote }
        };
    }

    public static async Task<JsonElement> GetHistory(this HttpClient client, string queryString)
    {
        var response = await client.GetAsync($"/commandrequests/history{queryString}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }
}
