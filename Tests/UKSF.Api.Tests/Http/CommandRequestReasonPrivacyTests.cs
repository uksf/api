using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestReasonPrivacyTests : IAsyncLifetime
{
    private const string DischargeReason = "zx-discharge-reason-privacy-9c2b";
    private const string LoaReason = "zx-loa-reason-privacy-7f3a";
    private const string PromotionReason = "zx-promotion-reason-visible-1d4e";
    private readonly string _caller = ObjectId.GenerateNewId().ToString();
    private readonly string _recipient = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        Mock<IChainOfCommandService> chain = new();
        chain.Setup(x => x.ResolveChain(It.IsAny<ChainOfCommandMode>(), It.IsAny<string>(), It.IsAny<DomainUnit>(), It.IsAny<DomainUnit>()))
             .Returns(() => [_caller]);
        Mock<IRanksService> ranks = new();
        ranks.Setup(x => x.Sort(It.IsAny<string>(), It.IsAny<string>())).Returns(0);
        ranks.Setup(x => x.IsSuperior(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        Mock<ICommandRequestsClient> clients = new();
        clients.Setup(x => x.ReceiveRequestUpdate()).Returns(Task.CompletedTask);
        Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>> hub = new();
        hub.Setup(x => x.Clients.All).Returns(clients.Object);
        StoringLogger logger = new();
        Mock<IUnitsContext> units = new();
        units.Setup(x => x.Get()).Returns(new List<DomainUnit>());
        units.Setup(x => x.GetSingle(It.IsAny<string>())).Returns((DomainUnit)null);
        units.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, (IUksfLogger)logger);
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<IDischargeContext, DischargeContext>();
                services.AddSingleton<ILoaContext, LoaContext>();
                services.AddSingleton(units.Object);
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddSingleton<IAuditLogContext, AuditLogContext>();
                services.AddSingleton<ILogContext, LogContext>();
                services.AddSingleton<IErrorLogContext, ErrorLogContext>();
                services.AddSingleton<ILauncherLogContext, LauncherLogContext>();
                services.AddSingleton<IDiscordLogContext, DiscordLogContext>();
                services.AddTransient<ICommandRequestService, CommandRequestService>();
                services.AddTransient<ICommandRequestCompletionService, CommandRequestCompletionService>();
                services.AddTransient<ILoaService, LoaService>();
                services.AddTransient<IServiceRecordService, ServiceRecordService>();
                services.AddTransient<IAssignmentService, AssignmentService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddSingleton(chain.Object);
                services.AddSingleton(ranks.Object);
                services.AddSingleton(hub.Object);
                services.AddSingleton(new Mock<INotificationsService>().Object);
                services.AddSingleton(new Mock<IUnitsService>().Object);
                services.AddSingleton(new Mock<IMedicAttachmentService>().Object);
                services.AddHostedService<CommandRequestHistoryIndexes>();
            }
        );
        logger.Bind(_host.Database);
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount
                           {
                               Id = _caller,
                               Firstname = "Sam",
                               Lastname = "Holt",
                               Rank = "Sergeant",
                               RoleAssignment = "Section Commander"
                           },
                           new DomainAccount
                           {
                               Id = _recipient,
                               Firstname = "Alex",
                               Lastname = "Fenwick",
                               Rank = "Private",
                               RoleAssignment = "Rifleman",
                               MembershipState = MembershipState.Member
                           }
                       ]
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Restricted_reasons_stay_out_of_audits_and_service_records_and_discharge_reason_stays_on_its_record()
    {
        var command = _host.As(_caller, Permissions.Member, Permissions.Command);
        var loa = await command.PostAsJsonAsync(
            "/commandrequests/Create/loa",
            new
            {
                reason = LoaReason,
                start = DateTime.UtcNow.AddDays(2),
                end = DateTime.UtcNow.AddDays(5)
            }
        );
        var discharge = await command.PostAsJsonAsync(
            "/commandrequests/Create/discharge",
            new
            {
                recipient = _recipient,
                reason = DischargeReason,
                value = "Discharged"
            }
        );
        var promotion = await command.PostAsJsonAsync(
            "/commandrequests/Create/rank",
            new
            {
                recipient = _recipient,
                reason = PromotionReason,
                value = "Corporal"
            }
        );

        loa.StatusCode.Should().Be(HttpStatusCode.OK, await loa.Content.ReadAsStringAsync());
        discharge.StatusCode.Should().Be(HttpStatusCode.OK, await discharge.Content.ReadAsStringAsync());
        promotion.StatusCode.Should().Be(HttpStatusCode.OK, await promotion.Content.ReadAsStringAsync());

        var createdAudits = await AuditText();
        createdAudits.Should().Contain(PromotionReason);
        createdAudits.Should().NotContain(LoaReason);
        createdAudits.Should().NotContain(DischargeReason);

        var requests = await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                                  .Find(FilterDefinition<DomainCommandRequest>.Empty)
                                  .ToListAsync();
        foreach (var request in requests.Where(x => x.Type is CommandRequestType.Loa or CommandRequestType.Discharge))
        {
            var review = await command.PatchAsJsonAsync($"/commandrequests/{request.Id}", new { reviewState = (int)ReviewState.Approved, overriden = false });
            review.StatusCode.Should().Be(HttpStatusCode.OK, await review.Content.ReadAsStringAsync());
        }

        var audits = await AuditText();
        audits.Should().NotContain(LoaReason);
        audits.Should().NotContain(DischargeReason);
        audits.Should().Contain(PromotionReason);

        var account = await _host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == _recipient).SingleAsync();
        var recordText = string.Join("\n", account.ServiceRecord.Select(x => $"{x.Occurence} {x.Notes}"));
        recordText.Should().NotContain(DischargeReason);

        var discharges = await _host.As(_caller, Permissions.Personnel).GetAsync("/discharges");
        var dischargeBody = await discharges.Content.ReadAsStringAsync();
        discharges.StatusCode.Should().Be(HttpStatusCode.OK, dischargeBody);
        dischargeBody.Should().Contain(DischargeReason);

        var history = await command.GetAsync($"/commandrequests/history?page=1&pageSize=20&query={LoaReason}");
        var historyBody = await history.Content.ReadAsStringAsync();
        history.StatusCode.Should().Be(HttpStatusCode.OK, historyBody);
        historyBody.Should().Contain(LoaReason);
    }

    private async Task<string> AuditText()
    {
        var response = await _host.As(_caller, Permissions.Admin).GetAsync("/logging/audit?page=1&pageSize=50&sortDirection=Descending&sortField=timestamp");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private sealed class StoringLogger : IUksfLogger
    {
        private IMongoDatabase _database;

        public void Bind(IMongoDatabase database)
        {
            _database = database;
        }

        public void LogAudit(string message, string userId = null)
        {
            _database.GetCollection<AuditLog>("auditLogs").InsertOne(new AuditLog(userId ?? "test", message));
        }

        public void LogDebug(string message) { }
        public void LogInfo(string message) { }
        public void LogWarning(string message) { }
        public void LogError(string message) { }
        public void LogError(Exception exception) { }
        public void LogError(string message, Exception exception) { }

        public void LogHttpError(
            Exception exception,
            Microsoft.AspNetCore.Http.HttpContext context,
            Microsoft.AspNetCore.Http.HttpResponse response,
            string userId,
            string userDisplayName
        ) { }

        public void LogDiscordEvent(
            DiscordUserEventType discordUserEventType,
            string instigatorId,
            string instigatorName,
            string channelName,
            string name,
            string message
        ) { }
    }
}
