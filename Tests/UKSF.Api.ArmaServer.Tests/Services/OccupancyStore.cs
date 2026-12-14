using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class OccupancyStore
{
    private readonly List<DomainSyntheticOccupancy> _records = [];

    private int _failingReads;
    private int _reads;

    public ManualResetEventSlim ReadsOpen { get; } = new(true);

    public int Reads => Volatile.Read(ref _reads);

    public int FailingReads { set => Interlocked.Exchange(ref _failingReads, value); }

    public IReadOnlyList<DomainSyntheticOccupancy> Records
    {
        get
        {
            lock (_records) return _records.Select(Copy).ToList();
        }
    }

    public OccupancyView View() => new(this);

    private static DomainSyntheticOccupancy Copy(DomainSyntheticOccupancy record) =>
        new()
        {
            Id = record.Id,
            RunId = record.RunId,
            Marker = record.Marker,
            Processes = [.. record.Processes],
            Units = [.. record.Units]
        };

    public sealed class OccupancyView
    {
        private readonly OccupancyStore _store;
        private bool _stopped;

        internal OccupancyView(OccupancyStore store)
        {
            _store = store;
            var mock = new Mock<ISyntheticOccupancyContext>();
            mock.Setup(x => x.Add(It.IsAny<DomainSyntheticOccupancy>()))
                .Returns((DomainSyntheticOccupancy record) => Write(records => records.Add(Copy(record))));
            mock.Setup(x => x.Update(
                           It.IsAny<string>(),
                           It.IsAny<Expression<Func<DomainSyntheticOccupancy, List<TrackedProcess>>>>(),
                           It.IsAny<List<TrackedProcess>>()
                       )
                )
                .Returns((string id, Expression<Func<DomainSyntheticOccupancy, List<TrackedProcess>>> _, List<TrackedProcess> processes) =>
                             Write(records => records.Single(x => x.Id == id).Processes = [.. processes])
                );
            mock.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainSyntheticOccupancy, List<string>>>>(), It.IsAny<List<string>>()))
                .Returns((string id, Expression<Func<DomainSyntheticOccupancy, List<string>>> _, List<string> units) =>
                             Write(records => records.Single(x => x.Id == id).Units = [.. units])
                );
            mock.Setup(x => x.DeleteMany(It.IsAny<Expression<Func<DomainSyntheticOccupancy, bool>>>()))
                .Returns((Expression<Func<DomainSyntheticOccupancy, bool>> filter) =>
                             _stopped ? new TaskCompletionSource().Task : Write(records => records.RemoveAll(x => filter.Compile()(x)))
                );
            mock.Setup(x => x.Get()).Returns(Read);
            Context = mock.Object;
        }

        public ISyntheticOccupancyContext Context { get; }

        public void Stop() => _stopped = true;

        private IEnumerable<DomainSyntheticOccupancy> Read()
        {
            Interlocked.Increment(ref _store._reads);
            if (_stopped || Interlocked.Decrement(ref _store._failingReads) >= 0) throw new TimeoutException("occupancy unreachable");
            Interlocked.Exchange(ref _store._failingReads, 0);
            _store.ReadsOpen.Wait();
            return _store.Records;
        }

        private Task Write(Action<List<DomainSyntheticOccupancy>> write)
        {
            if (_stopped) return Task.FromException(new TimeoutException("API stopped"));
            lock (_store._records) write(_store._records);
            return Task.CompletedTask;
        }
    }
}
