using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public interface IFundingIndexes
{
    bool Ready { get; }

    Task<bool> EnsureAsync(CancellationToken cancellationToken = default);
}

public sealed class FundingIndexReadiness
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _ready;

    public bool Ready => Volatile.Read(ref _ready) == 1;

    public SemaphoreSlim Gate => _gate;

    public void MarkReady()
    {
        Volatile.Write(ref _ready, 1);
    }
}

public class FundingIndexes : IHostedService, IFundingIndexes
{
    public const string CreateFailed = "Failed to create funding indexes";

    private readonly IMongoDatabase _database;
    private readonly IUksfLogger _logger;
    private readonly FundingIndexReadiness _readiness;
    private readonly AppSettings _settings;

    public FundingIndexes(IMongoDatabase database, IUksfLogger logger, FundingIndexReadiness readiness, AppSettings settings)
    {
        _database = database;
        _logger = logger;
        _readiness = readiness;
        _settings = settings;
    }

    public bool Ready => _readiness.Ready;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return _settings.Funding?.HasReceiver() == true ? EnsureAsync(cancellationToken) : Task.CompletedTask;
    }

    public async Task<bool> EnsureAsync(CancellationToken cancellationToken = default)
    {
        if (_readiness.Ready)
        {
            return true;
        }

        await _readiness.Gate.WaitAsync(cancellationToken);
        try
        {
            if (_readiness.Ready)
            {
                return true;
            }

            await CreateAsync(cancellationToken);
            _readiness.MarkReady();
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogFundingFailure(CreateFailed, exception);
            return false;
        }
        finally
        {
            _readiness.Gate.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    protected virtual async Task CreateAsync(CancellationToken cancellationToken)
    {
        var collection = _database.GetCollection<DomainFundingTransaction>(FundingTransactionContext.CollectionName);
        await collection.Indexes.CreateOneAsync(
            new CreateIndexModel<DomainFundingTransaction>(
                Builders<DomainFundingTransaction>.IndexKeys.Ascending(x => x.TxnId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "ix_txnId_status", Unique = true }
            ),
            cancellationToken: cancellationToken
        );
        await collection.Indexes.CreateOneAsync(
            new CreateIndexModel<DomainFundingTransaction>(
                Builders<DomainFundingTransaction>.IndexKeys.Ascending(x => x.LondonMonth),
                new CreateIndexOptions { Name = "ix_londonMonth" }
            ),
            cancellationToken: cancellationToken
        );
    }
}
