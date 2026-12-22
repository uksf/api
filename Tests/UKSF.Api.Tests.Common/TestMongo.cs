using System;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;

namespace UKSF.Api.Tests.Common;

public static class TestMongo
{
    private static readonly Lock StartLock = new();
    private static IMongoRunner _shared;

    static TestMongo()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            lock (StartLock)
            {
                _shared?.Dispose();
                _shared = null;
            }
        };
    }

    public static IMongoRunner Start()
    {
        lock (StartLock)
        {
            _shared ??= MongoRunner.Run(
                new MongoRunnerOptions
                {
                    Version = MongoVersion.V7,
                    AdditionalArguments = ["--quiet", "--wiredTigerCacheSizeGB", "0.25", "--setParameter", "diagnosticDataCollectionEnabled=false"]
                }
            );
            return new SharedMongoRunner(_shared);
        }
    }

    private sealed class SharedMongoRunner(IMongoRunner inner) : IMongoRunner
    {
        public string ConnectionString => inner.ConnectionString;

        public Task ImportAsync(
            string database,
            string collection,
            string inputFilePath,
            string[] additionalArguments = null,
            bool drop = false,
            CancellationToken cancellationToken = default
        ) =>
            inner.ImportAsync(database, collection, inputFilePath, additionalArguments, drop, cancellationToken);

        public void Import(
            string database,
            string collection,
            string inputFilePath,
            string[] additionalArguments = null,
            bool drop = false,
            CancellationToken cancellationToken = default
        ) =>
            inner.Import(database, collection, inputFilePath, additionalArguments, drop, cancellationToken);

        public Task ExportAsync(
            string database,
            string collection,
            string outputFilePath,
            string[] additionalArguments = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.ExportAsync(database, collection, outputFilePath, additionalArguments, cancellationToken);

        public void Export(
            string database,
            string collection,
            string outputFilePath,
            string[] additionalArguments = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.Export(database, collection, outputFilePath, additionalArguments, cancellationToken);

        public void Dispose() { }
    }
}
