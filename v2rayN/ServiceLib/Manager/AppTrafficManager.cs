using System.Net.WebSockets;

namespace ServiceLib.Manager;

public sealed class AppTrafficManager
{
    private const string _tag = "AppTrafficManager";
    private const int _wsBufferSize = 16384;
    private static readonly Lazy<AppTrafficManager> _instance = new(() => new());
    public static AppTrafficManager Instance => _instance.Value;

    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _cts;
    private bool _isRunning;

    public AppTrafficTracker Tracker { get; } = new();
    public EventChannel<AppTrafficSnapshot> SnapshotUpdated { get; } = new();

    private static string WsUrl => $"ws://{Global.Loopback}:{AppManager.Instance.StatePort2}/connections";

    public void Init()
    {
        lock (_lifecycleLock)
        {
            if (_isRunning)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _isRunning = true;
            var token = _cts.Token;
            Task.Run(() => RunAsync(token));
        }
    }

    public void Close()
    {
        lock (_lifecycleLock)
        {
            if (!_isRunning)
            {
                return;
            }

            _isRunning = false;
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }
    }

    public void Reset()
    {
        Tracker.Reset();
        SnapshotUpdated.Publish(Tracker.LatestSnapshot);
    }

    public async Task RefreshOnceAsync()
    {
        if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box))
        {
            return;
        }

        var connections = await ClashApiManager.Instance.GetConnections();
        if (connections != null)
        {
            var snapshot = Tracker.ProcessSnapshot(connections);
            SnapshotUpdated.Publish(snapshot);
        }
    }

    public async Task CloseAppConnectionsAsync(string processKey, EAppTrafficFilter filter)
    {
        var ids = Tracker.GetActiveConnectionIds(processKey, filter);
        foreach (var id in ids)
        {
            await ClashApiManager.Instance.CloseConnection(id);
        }

        await RefreshOnceAsync();
    }

    private async Task RunAsync(CancellationToken token)
    {
        var wsFailures = 0;
        var buffer = new byte[_wsBufferSize];

        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box))
                {
                    if (Tracker.ClearActiveState())
                    {
                        SnapshotUpdated.Publish(Tracker.LatestSnapshot);
                    }
                    wsFailures = 0;
                    await Task.Delay(1000, token).ConfigureAwait(false);
                    continue;
                }

                // Fallback to HTTP polling briefly if WebSocket endpoint is unavailable.
                if (wsFailures >= 2)
                {
                    await PollOnceLoopAsync(token).ConfigureAwait(false);
                    wsFailures = 0;
                    continue;
                }

                var connectedUrl = WsUrl;
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(connectedUrl), token).ConfigureAwait(false);
                wsFailures = 0;

                using var ms = new MemoryStream();
                while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    // Reconnect immediately if core changed or StatePort2 shifted (e.g. TUN toggled).
                    if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box)
                        || !string.Equals(WsUrl, connectedUrl, StringComparison.Ordinal))
                    {
                        break;
                    }

                    ms.SetLength(0);
                    WebSocketReceiveResult res;
                    do
                    {
                        res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }
                        if (res.Count > 0)
                        {
                            ms.Write(buffer, 0, res.Count);
                        }
                    }
                    while (!res.EndOfMessage && !token.IsCancellationRequested);

                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    if (ms.Length == 0)
                    {
                        continue;
                    }

                    var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    var connections = JsonUtils.Deserialize<ClashConnections>(json);
                    if (connections != null)
                    {
                        var snapshot = Tracker.ProcessSnapshot(connections);
                        SnapshotUpdated.Publish(snapshot);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                wsFailures++;
                if (Tracker.ClearActiveState())
                {
                    SnapshotUpdated.Publish(Tracker.LatestSnapshot);
                }
                try
                {
                    await Task.Delay(2000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task PollOnceLoopAsync(CancellationToken token)
    {
        for (var i = 0; i < 5 && !token.IsCancellationRequested; i++)
        {
            if (!AppManager.Instance.IsRunningCore(ECoreType.sing_box))
            {
                return;
            }

            var connections = await ClashApiManager.Instance.GetConnections().ConfigureAwait(false);
            if (connections != null)
            {
                var snapshot = Tracker.ProcessSnapshot(connections);
                SnapshotUpdated.Publish(snapshot);
            }

            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }
}
