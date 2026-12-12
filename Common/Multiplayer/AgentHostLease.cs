using System;

namespace TerrariaPlayerAgent.Common;

internal sealed class AgentHostLease
{
    private string? hostSession;
    private long lastHeartbeat;
    internal long Generation { get; private set; }

    internal string? Current(long now) => now - lastHeartbeat < 15000 ? hostSession : null;

    internal bool Renew(string? session, long now)
    {
        if (!Guid.TryParse(session, out _) || Current(now) is { } online && online != session) return false;
        if (Current(now) == null) Generation++;
        hostSession = session;
        lastHeartbeat = now;
        return true;
    }

    internal void Disconnect(string? session)
    {
        if (hostSession == session) Clear();
    }

    internal void Clear() => hostSession = null;
}
