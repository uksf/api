using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Tests.Services;

public sealed class FundingTestHost : IDisposable
{
    public const string Receiver = "donate@uksf.uk";
    public const string DonateUrl = "https://www.paypal.com/donate/?hosted_button_id=TEST";
    public const string DecemberDate = "12:00:00 Dec 13, 2024 PST";

    public readonly PaypalPostbackHandler Handler = new();
    public readonly Mock<UKSF.Api.Core.IUksfLogger> Logger = new();
    public readonly FixedClock Clock = new(new DateTime(2024, 12, 13, 12, 0, 0, DateTimeKind.Utc));
    public readonly AppSettings Settings;
    public readonly FundingTransactionContext Context;
    public readonly FundingController Controller;

    private readonly IMongoRunner _runner;
    private readonly IMongoDatabase _database;

    public FundingTestHost(TimeSpan? verifierTimeout = null, bool addThrowsConnection = false)
    {
        _runner = TestMongo.Start();
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"funding-{ObjectId.GenerateNewId()}");
        var factory = new MongoCollectionFactory(_database);
        var bus = new Mock<IEventBus>().Object;
        Context = addThrowsConnection ? new ConnectionFailureContext(factory, bus, _database) : new FundingTransactionContext(factory, bus, _database);
        var indexes = new FundingIndexes(_database, Logger.Object, new FundingIndexReadiness());
        indexes.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Settings = new AppSettings
        {
            Funding = new AppSettings.FundingConfig
            {
                MonthlyTargetPence = 10000,
                Receiver = Receiver,
                Sandbox = false,
                DonateUrl = DonateUrl,
                PayerKey = "test-payer-key"
            }
        };
        var service = new FundingService(Context, new PaypalIpnVerifier(Handler, verifierTimeout), indexes, Settings, Clock, Logger.Object);
        Controller = new FundingController(service, Logger.Object);
    }

    public Task<IActionResult> Post(string body)
    {
        return Post(Encoding.Latin1.GetBytes(body));
    }

    public async Task<IActionResult> Post(byte[] body)
    {
        var http = new DefaultHttpContext();
        http.Request.Body = new System.IO.MemoryStream(body);
        http.Request.ContentType = "application/x-www-form-urlencoded";
        Controller.ControllerContext = new ControllerContext { HttpContext = http };
        return await Controller.ReceiveIpn();
    }

    public FundingMonthResponse Month()
    {
        return Controller.GetMonth();
    }

    public List<DomainFundingTransaction> Stored()
    {
        return Context.Get().ToList();
    }

    public List<BsonDocument> Raw()
    {
        return _database.GetCollection<BsonDocument>(FundingTransactionContext.CollectionName).Find(FilterDefinition<BsonDocument>.Empty).ToList();
    }

    public void Dispose()
    {
        _runner.Dispose();
    }

    public static string Txn(string label)
    {
        var id = label.ToUpperInvariant().PadRight(17, '0');
        if (id.Length != 17 || id.Any(ch => ch is (< '0' or > '9') and (< 'A' or > 'Z')))
        {
            throw new ArgumentOutOfRangeException(nameof(label), label, null);
        }

        return id;
    }

    public static string Form(params (string Key, string Value)[] fields)
    {
        return string.Join("&", fields.Select(field => $"{Uri.EscapeDataString(field.Key)}={Uri.EscapeDataString(field.Value)}"));
    }

    public static string Payment(
        string txnId,
        string status,
        string gross,
        string fee,
        string currency,
        string payerId,
        string paymentDate,
        string parentTxnId = null,
        string receiverEmail = Receiver,
        string receiverId = null,
        bool omitFee = false,
        bool omitPayer = false
    )
    {
        var fields = new List<(string Key, string Value)>
        {
            ("txn_type", "web_accept"),
            ("txn_id", txnId),
            ("payment_status", status),
            ("mc_gross", gross)
        };
        if (!omitFee)
        {
            fields.Add(("mc_fee", fee));
        }

        fields.Add(("mc_currency", currency));
        if (!omitPayer)
        {
            fields.Add(("payer_id", payerId));
        }

        fields.Add(("receiver_email", receiverEmail));
        fields.Add(("payment_date", paymentDate));
        if (parentTxnId is not null)
        {
            fields.Add(("parent_txn_id", parentTxnId));
        }

        if (receiverId is not null)
        {
            fields.Add(("receiver_id", receiverId));
        }

        return Form(fields.ToArray());
    }

    private sealed class ConnectionFailureContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database)
        : FundingTransactionContext(mongoCollectionFactory, eventBus, database)
    {
        public override Task Add(DomainFundingTransaction item)
        {
            throw new MongoConnectionException(new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("127.0.0.1", 27017))), "down");
        }
    }
}

public sealed class FixedClock(DateTime utc) : IClock
{
    public DateTime Utc { get; set; } = utc;

    public DateTime Now()
    {
        return Utc;
    }

    public DateTime Today()
    {
        return Utc.Date;
    }

    public DateTime UtcNow()
    {
        return DateTime.SpecifyKind(Utc, DateTimeKind.Utc);
    }

    public DateTime UkNow()
    {
        return TimeZoneInfo.ConvertTimeFromUtc(UtcNow(), TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time"));
    }

    public DateTime UkToday()
    {
        return UkNow().Date;
    }

    public DateTime NextUkHourUtc(DateTime previous, params int[] ukHours)
    {
        throw new NotSupportedException();
    }
}

public sealed class PaypalPostbackHandler : HttpMessageHandler
{
    public string ResponseText { get; set; } = "VERIFIED";
    public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;
    public TimeSpan Delay { get; set; }
    public Exception Exception { get; set; }
    public TaskCompletionSource Gate { get; set; }
    public Uri RedirectLocation { get; set; }
    public Uri RequestUri { get; private set; }
    public string RequestBody { get; private set; }
    public byte[] RequestBytes { get; private set; } = [];
    public int Calls { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        if (Exception is not null)
        {
            throw Exception;
        }

        RequestUri = request.RequestUri;
        RequestBytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        RequestBody = Encoding.Latin1.GetString(RequestBytes);
        var response = new HttpResponseMessage(StatusCode) { Content = new StringContent(ResponseText, Encoding.ASCII) };
        if (RedirectLocation is not null)
        {
            response.Headers.Location = RedirectLocation;
        }

        return response;
    }
}
