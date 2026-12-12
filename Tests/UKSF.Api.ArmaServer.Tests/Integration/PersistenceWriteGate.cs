using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models.Persistence;

namespace UKSF.Api.ArmaServer.Tests.Integration;

internal sealed class PersistenceWriteGate
{
    private readonly AsyncLocal<int> _slot = new();
    private readonly AsyncLocal<bool> _admitted = new();
    private readonly TaskCompletionSource _bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    public int Slot { get => _slot.Value; set => _slot.Value = value; }

    public void ReleaseSecond() => _releaseSecond.TrySetResult();

    public IMongoDatabase Wrap(IMongoDatabase database) => DatabaseGate.Wrap(database, this);

    public async Task Enter()
    {
        if (_admitted.Value || _slot.Value == 0)
        {
            return;
        }

        var slot = _slot.Value;
        _admitted.Value = true;
        if (Interlocked.Increment(ref _arrived) >= 2)
        {
            _bothArrived.TrySetResult();
        }

        if (slot == 1)
        {
            await _bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return;
        }

        await _releaseSecond.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private class DatabaseGate : DispatchProxy
    {
        private IMongoDatabase _inner;
        private PersistenceWriteGate _gate;

        public static IMongoDatabase Wrap(IMongoDatabase inner, PersistenceWriteGate gate)
        {
            var proxy = Create<IMongoDatabase, DatabaseGate>();
            ((DatabaseGate)(object)proxy).Init(inner, gate);
            return proxy;
        }

        private void Init(IMongoDatabase inner, PersistenceWriteGate gate)
        {
            _inner = inner;
            _gate = gate;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            var result = Forward(_inner, targetMethod, args);
            return targetMethod.Name == "GetCollection" && result is IMongoCollection<DomainPersistenceSession> sessions
                ? CollectionGate.Wrap(sessions, _gate)
                : result;
        }
    }

    private class CollectionGate : DispatchProxy
    {
        private static readonly string[] Writes = ["InsertOneAsync", "UpdateOneAsync", "FindOneAndUpdateAsync", "ReplaceOneAsync"];
        private IMongoCollection<DomainPersistenceSession> _inner;
        private PersistenceWriteGate _gate;

        public static IMongoCollection<DomainPersistenceSession> Wrap(IMongoCollection<DomainPersistenceSession> inner, PersistenceWriteGate gate)
        {
            var proxy = Create<IMongoCollection<DomainPersistenceSession>, CollectionGate>();
            ((CollectionGate)(object)proxy).Init(inner, gate);
            return proxy;
        }

        private void Init(IMongoCollection<DomainPersistenceSession> inner, PersistenceWriteGate gate)
        {
            _inner = inner;
            _gate = gate;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name is "WithWriteConcern" or "WithReadConcern" or "WithReadPreference")
            {
                return Wrap((IMongoCollection<DomainPersistenceSession>)Forward(_inner, targetMethod, args), _gate);
            }

            if (Array.IndexOf(Writes, targetMethod.Name) >= 0)
            {
                return Gate(targetMethod, args);
            }

            return Forward(_inner, targetMethod, args);
        }

        private object Gate(MethodInfo targetMethod, object[] args)
        {
            var returned = targetMethod.ReturnType;
            if (returned == typeof(Task))
            {
                return GateVoid(targetMethod, args);
            }

            var gateTyped = typeof(CollectionGate).GetMethod(nameof(GateTyped), BindingFlags.Instance | BindingFlags.NonPublic);
            return gateTyped!.MakeGenericMethod(returned.GetGenericArguments()[0]).Invoke(this, [targetMethod, args]);
        }

        private async Task GateVoid(MethodInfo targetMethod, object[] args)
        {
            await _gate.Enter();
            await (Task)Forward(_inner, targetMethod, args);
        }

        private async Task<T> GateTyped<T>(MethodInfo targetMethod, object[] args)
        {
            await _gate.Enter();
            return await (Task<T>)Forward(_inner, targetMethod, args);
        }
    }

    private static object Forward(object target, MethodInfo method, object[] args)
    {
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException exception)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException!).Throw();
            throw;
        }
    }
}
