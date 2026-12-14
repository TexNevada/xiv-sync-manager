using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace XivSyncManager;

public sealed partial class SyncCoordinator
{
    public void SetProviderConnected(SyncProvider provider, bool connected)
    {
        lock (SyncRoot)
        {
            if (stopping || connectionOperations.ContainsKey(provider)) return;
            try
            {
                var adapter = adapters.First(a => a.Provider == provider);
                if (connected ? !adapter.Status.CanReconnect : !adapter.Status.CanDisconnect)
                    throw new InvalidOperationException("Connection controls are unavailable for this sync's current state.");
                connectionOperations[provider] = new(adapter, adapter.SetConnected(connected), connected,
                    DateTime.UtcNow.AddSeconds(connected ? 30 : 20));
                connectionErrors.Remove(provider);
                Plugin.Log.Info("[Connections] {Action} requested for {Provider}.", connected ? "Reconnect" : "Disconnect", provider.DisplayName());
                LogAction(provider, connected ? "Reconnect" : "Disconnect", "Requested");
            }
            catch (Exception exception) { RecordConnectionError(provider, exception); }
            RefreshSoon();
        }
    }

    private void FinishConnections()
    {
        foreach (var (provider, operation) in connectionOperations.ToArray())
        {
            if (operation.Task.IsFaulted || operation.Task.IsCanceled)
            {
                connectionOperations.Remove(provider);
                RecordConnectionError(provider, operation.Task.Exception?.GetBaseException()
                    ?? new OperationCanceledException("The sync plugin canceled the connection request."));
                continue;
            }
            try
            {
                if (operation.Task.IsCompleted && operation.Adapter.IsConnectionOpen == operation.Connect)
                {
                    connectionOperations.Remove(provider);
                    connectionErrors.Remove(provider);
                    Plugin.Log.Info("[Connections] {Provider} confirmed {State}.", provider.DisplayName(), operation.Connect ? "reconnection" : "disconnection");
                    continue;
                }
                if (DateTime.UtcNow < operation.Deadline) continue;
                if (operation.Task.IsCompleted)
                {
                    connectionOperations.Remove(provider);
                    RecordConnectionError(provider, new TimeoutException(operation.Connect
                        ? "The sync plugin did not confirm reconnection. Check its server status and account setup."
                        : "The sync plugin did not confirm disconnection. Check its connection status."));
                }
                else if (!connectionErrors.ContainsKey(provider))
                    RecordConnectionError(provider, new TimeoutException("The connection request is still running. Further connection requests wait for it to finish."));
            }
            catch (Exception exception)
            {
                // A running native request must finish before another connection request can be submitted.
                if (operation.Task.IsCompleted) connectionOperations.Remove(provider);
                if (!connectionErrors.ContainsKey(provider)) RecordConnectionError(provider, exception);
            }
        }
    }

    private void RecordConnectionError(SyncProvider provider, Exception exception)
    {
        var cause = ReflectionAccess.Unwrap(exception);
        connectionErrors[provider] = cause.Message;
        Plugin.Log.Warning(cause, "[Connections] Could not change the connection for {Provider}.", provider.DisplayName());
    }
}
