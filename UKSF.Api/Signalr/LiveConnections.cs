using System.Collections.Concurrent;

namespace UKSF.Api.Signalr;

public sealed record LiveConnection(string Kind, string ConnectionId, string UserId, string ResourceId);

public sealed class LiveConnections
{
    private readonly ConcurrentDictionary<string, LiveConnection> _connections = new();

    public void Join(string kind, string connectionId, string userId, string resourceId)
    {
        if (string.IsNullOrEmpty(connectionId) || string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(resourceId))
        {
            return;
        }

        _connections[connectionId] = new LiveConnection(kind, connectionId, userId, resourceId);
    }

    public void Leave(string connectionId)
    {
        if (!string.IsNullOrEmpty(connectionId))
        {
            _connections.TryRemove(connectionId, out _);
        }
    }

    public IReadOnlyList<LiveConnection> For(string kind, string resourceId) =>
        _connections.Values.Where(x => x.Kind == kind && x.ResourceId == resourceId).ToList();
}
