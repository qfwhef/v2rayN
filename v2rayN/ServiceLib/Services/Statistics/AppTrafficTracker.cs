namespace ServiceLib.Services.Statistics;

public enum EConnectionRouteCategory
{
    Proxy = 0,
    Direct = 1,
    Blocked = 2,
}

public record TrackedConnectionSnapshot(
    ConnectionItem Connection,
    string ProcessKey,
    string ProcessName,
    string ProcessPath,
    ulong UploadSpeed,
    ulong DownloadSpeed,
    EConnectionRouteCategory Category);

public record AppTrafficSnapshot(
    DateTime Timestamp,
    IReadOnlyList<TrackedConnectionSnapshot> Connections);

public class AppTrafficTracker
{
    public const string UnknownProcessKey = "__unknown__";

    private sealed class TrackedConnectionState
    {
        public string ProcessKey { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string ProcessPath { get; set; } = string.Empty;
        public EConnectionRouteCategory Category { get; set; }
        public ulong LastUpload { get; set; }
        public ulong LastDownload { get; set; }
    }

    private sealed class AppTrafficAccumulator
    {
        public string ProcessKey { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string ProcessPath { get; set; } = string.Empty;

        public ulong ProxyUploadTotal { get; set; }
        public ulong ProxyDownloadTotal { get; set; }
        public ulong DirectUploadTotal { get; set; }
        public ulong DirectDownloadTotal { get; set; }
        public ulong OtherUploadTotal { get; set; }
        public ulong OtherDownloadTotal { get; set; }

        public ulong ProxyUploadSpeed { get; set; }
        public ulong ProxyDownloadSpeed { get; set; }
        public ulong DirectUploadSpeed { get; set; }
        public ulong DirectDownloadSpeed { get; set; }
        public ulong OtherUploadSpeed { get; set; }
        public ulong OtherDownloadSpeed { get; set; }

        public int ActiveProxyConnections { get; set; }
        public int ActiveDirectConnections { get; set; }
        public int ActiveOtherConnections { get; set; }

        public DateTime LastActiveTime { get; set; }
    }

    private readonly object _syncLock = new();
    private readonly Dictionary<string, TrackedConnectionState> _activeConnections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AppTrafficAccumulator> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string> _unknownLabelProvider;
    private DateTime? _lastSnapshotTime;
    private AppTrafficSnapshot _latestSnapshot = new(DateTime.MinValue, []);

    public AppTrafficTracker(Func<string>? unknownLabelProvider = null)
    {
        _unknownLabelProvider = unknownLabelProvider ?? (() => ResUI.TbAppTrafficUnknown ?? "Unknown");
    }

    public AppTrafficSnapshot LatestSnapshot
    {
        get
        {
            lock (_syncLock)
            {
                return _latestSnapshot;
            }
        }
    }

    public AppTrafficSnapshot ProcessSnapshot(ClashConnections? payload, DateTime? timestamp = null)
    {
        var now = timestamp ?? DateTime.Now;
        var unknownLabel = _unknownLabelProvider();

        lock (_syncLock)
        {
            var elapsedSeconds = 1.0;
            if (_lastSnapshotTime.HasValue)
            {
                var diff = (now - _lastSnapshotTime.Value).TotalSeconds;
                elapsedSeconds = diff <= 0 ? 1.0 : Math.Max(0.25, diff);
            }
            _lastSnapshotTime = now;

            // Reset per-tick speed & active connection counters before processing current snapshot.
            foreach (var app in _apps.Values)
            {
                app.ProxyUploadSpeed = 0;
                app.ProxyDownloadSpeed = 0;
                app.DirectUploadSpeed = 0;
                app.DirectDownloadSpeed = 0;
                app.OtherUploadSpeed = 0;
                app.OtherDownloadSpeed = 0;
                app.ActiveProxyConnections = 0;
                app.ActiveDirectConnections = 0;
                app.ActiveOtherConnections = 0;
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var tickDeltaByApp = new Dictionary<string, (ulong ProxyUp, ulong ProxyDown, ulong DirectUp, ulong DirectDown, ulong OtherUp, ulong OtherDown)>(StringComparer.OrdinalIgnoreCase);
            var trackedSnapshots = new List<TrackedConnectionSnapshot>();

            foreach (var item in payload?.connections ?? [])
            {
                if (string.IsNullOrEmpty(item.id) || item.metadata == null)
                {
                    continue;
                }

                if (!seenIds.Add(item.id))
                {
                    continue;
                }

                var (processKey, processName, processPath) = ResolveProcessIdentity(item.metadata, unknownLabel);
                var category = ClassifyConnection(item);

                ulong deltaUp;
                ulong deltaDown;

                if (_activeConnections.TryGetValue(item.id, out var existing))
                {
                    deltaUp = item.upload >= existing.LastUpload ? item.upload - existing.LastUpload : item.upload;
                    deltaDown = item.download >= existing.LastDownload ? item.download - existing.LastDownload : item.download;

                    existing.LastUpload = item.upload;
                    existing.LastDownload = item.download;
                    existing.Category = category;

                    // Keep more specific process identity if it became known on a later tick.
                    if (existing.ProcessKey == UnknownProcessKey && processKey != UnknownProcessKey)
                    {
                        existing.ProcessKey = processKey;
                        existing.ProcessName = processName;
                        existing.ProcessPath = processPath;
                    }
                    else
                    {
                        processKey = existing.ProcessKey;
                        processName = existing.ProcessName;
                        processPath = existing.ProcessPath;
                    }
                }
                else
                {
                    deltaUp = item.upload;
                    deltaDown = item.download;

                    _activeConnections[item.id] = new TrackedConnectionState
                    {
                        ProcessKey = processKey,
                        ProcessName = processName,
                        ProcessPath = processPath,
                        Category = category,
                        LastUpload = item.upload,
                        LastDownload = item.download,
                    };
                }

                if (!_apps.TryGetValue(processKey, out var app))
                {
                    app = new AppTrafficAccumulator
                    {
                        ProcessKey = processKey,
                        ProcessName = processName,
                        ProcessPath = processPath,
                        LastActiveTime = now,
                    };
                    _apps[processKey] = app;
                }
                else
                {
                    if (app.ProcessPath.IsNullOrEmpty() && processPath.IsNotEmpty())
                    {
                        app.ProcessPath = processPath;
                    }
                    if (app.ProcessName.IsNullOrEmpty() && processName.IsNotEmpty())
                    {
                        app.ProcessName = processName;
                    }
                    app.LastActiveTime = now;
                }

                tickDeltaByApp.TryGetValue(processKey, out var tickDelta);
                switch (category)
                {
                    case EConnectionRouteCategory.Proxy:
                        app.ProxyUploadTotal += deltaUp;
                        app.ProxyDownloadTotal += deltaDown;
                        app.ActiveProxyConnections++;
                        tickDelta.ProxyUp += deltaUp;
                        tickDelta.ProxyDown += deltaDown;
                        break;

                    case EConnectionRouteCategory.Direct:
                        app.DirectUploadTotal += deltaUp;
                        app.DirectDownloadTotal += deltaDown;
                        app.ActiveDirectConnections++;
                        tickDelta.DirectUp += deltaUp;
                        tickDelta.DirectDown += deltaDown;
                        break;

                    default:
                        app.OtherUploadTotal += deltaUp;
                        app.OtherDownloadTotal += deltaDown;
                        app.ActiveOtherConnections++;
                        tickDelta.OtherUp += deltaUp;
                        tickDelta.OtherDown += deltaDown;
                        break;
                }
                tickDeltaByApp[processKey] = tickDelta;

                var connUpSpeed = ToBytesPerSecond(deltaUp, elapsedSeconds);
                var connDownSpeed = ToBytesPerSecond(deltaDown, elapsedSeconds);

                trackedSnapshots.Add(new TrackedConnectionSnapshot(
                    item,
                    processKey,
                    processName,
                    processPath,
                    connUpSpeed,
                    connDownSpeed,
                    category));
            }

            // Remove closed connections while preserving their already accumulated app totals.
            if (_activeConnections.Count > seenIds.Count)
            {
                var closedIds = _activeConnections.Keys.Where(id => !seenIds.Contains(id)).ToList();
                foreach (var closedId in closedIds)
                {
                    _activeConnections.Remove(closedId);
                }
            }

            foreach (var (processKey, tickDelta) in tickDeltaByApp)
            {
                if (_apps.TryGetValue(processKey, out var app))
                {
                    app.ProxyUploadSpeed = ToBytesPerSecond(tickDelta.ProxyUp, elapsedSeconds);
                    app.ProxyDownloadSpeed = ToBytesPerSecond(tickDelta.ProxyDown, elapsedSeconds);
                    app.DirectUploadSpeed = ToBytesPerSecond(tickDelta.DirectUp, elapsedSeconds);
                    app.DirectDownloadSpeed = ToBytesPerSecond(tickDelta.DirectDown, elapsedSeconds);
                    app.OtherUploadSpeed = ToBytesPerSecond(tickDelta.OtherUp, elapsedSeconds);
                    app.OtherDownloadSpeed = ToBytesPerSecond(tickDelta.OtherDown, elapsedSeconds);
                }
            }

            _latestSnapshot = new AppTrafficSnapshot(now, trackedSnapshots);
            return _latestSnapshot;
        }
    }

    /// <summary>
    /// Clears all accumulated per-app statistics while retaining current active connection byte baselines
    /// so open long-lived connections do not cause a fake spike on the next snapshot.
    /// </summary>
    public void Reset()
    {
        lock (_syncLock)
        {
            _apps.Clear();
            _latestSnapshot = new AppTrafficSnapshot(DateTime.Now, []);
        }
    }

    /// <summary>
    /// Resets live speed and active connection counts (e.g. when core stops or disconnects)
    /// while preserving accumulated session totals and connection byte baselines so transient
    /// WebSocket reconnects never double-count open connections.
    /// </summary>
    public bool ClearActiveState()
    {
        lock (_syncLock)
        {
            var hadActive = _latestSnapshot.Connections.Count > 0;
            _lastSnapshotTime = null;

            foreach (var app in _apps.Values)
            {
                if (app.ProxyUploadSpeed > 0 || app.ProxyDownloadSpeed > 0
                    || app.DirectUploadSpeed > 0 || app.DirectDownloadSpeed > 0
                    || app.OtherUploadSpeed > 0 || app.OtherDownloadSpeed > 0
                    || app.ActiveProxyConnections > 0 || app.ActiveDirectConnections > 0 || app.ActiveOtherConnections > 0)
                {
                    hadActive = true;
                }

                app.ProxyUploadSpeed = 0;
                app.ProxyDownloadSpeed = 0;
                app.DirectUploadSpeed = 0;
                app.DirectDownloadSpeed = 0;
                app.OtherUploadSpeed = 0;
                app.OtherDownloadSpeed = 0;
                app.ActiveProxyConnections = 0;
                app.ActiveDirectConnections = 0;
                app.ActiveOtherConnections = 0;
            }

            _latestSnapshot = new AppTrafficSnapshot(DateTime.Now, []);
            return hadActive;
        }
    }

    public List<string> GetActiveConnectionIds(string processKey, EAppTrafficFilter filter)
    {
        if (string.IsNullOrEmpty(processKey))
        {
            return [];
        }

        lock (_syncLock)
        {
            var result = new List<string>();
            foreach (var (connId, state) in _activeConnections)
            {
                if (!string.Equals(state.ProcessKey, processKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var matchesFilter = filter switch
                {
                    EAppTrafficFilter.Proxy => state.Category == EConnectionRouteCategory.Proxy,
                    EAppTrafficFilter.Direct => state.Category == EConnectionRouteCategory.Direct,
                    _ => true,
                };

                if (matchesFilter)
                {
                    result.Add(connId);
                }
            }
            return result;
        }
    }

    public AppTrafficReport GetReport(EAppTrafficFilter filter, string? searchFilter = null, int sortMode = 0)
    {
        var trimmedSearch = searchFilter?.Trim();

        lock (_syncLock)
        {
            var models = new List<AppTrafficModel>(_apps.Count);
            var totalActiveConnections = 0;
            ulong totalUpSpeed = 0;
            ulong totalDownSpeed = 0;
            ulong totalUp = 0;
            ulong totalDown = 0;

            foreach (var app in _apps.Values)
            {
                ulong upTotal;
                ulong downTotal;
                ulong upSpeed;
                ulong downSpeed;
                int activeConns;

                switch (filter)
                {
                    case EAppTrafficFilter.Proxy:
                        upTotal = app.ProxyUploadTotal;
                        downTotal = app.ProxyDownloadTotal;
                        upSpeed = app.ProxyUploadSpeed;
                        downSpeed = app.ProxyDownloadSpeed;
                        activeConns = app.ActiveProxyConnections;
                        if (upTotal == 0 && downTotal == 0 && activeConns == 0)
                        {
                            continue;
                        }
                        break;

                    case EAppTrafficFilter.Direct:
                        upTotal = app.DirectUploadTotal;
                        downTotal = app.DirectDownloadTotal;
                        upSpeed = app.DirectUploadSpeed;
                        downSpeed = app.DirectDownloadSpeed;
                        activeConns = app.ActiveDirectConnections;
                        if (upTotal == 0 && downTotal == 0 && activeConns == 0)
                        {
                            continue;
                        }
                        break;

                    default:
                        upTotal = app.ProxyUploadTotal + app.DirectUploadTotal + app.OtherUploadTotal;
                        downTotal = app.ProxyDownloadTotal + app.DirectDownloadTotal + app.OtherDownloadTotal;
                        upSpeed = app.ProxyUploadSpeed + app.DirectUploadSpeed + app.OtherUploadSpeed;
                        downSpeed = app.ProxyDownloadSpeed + app.DirectDownloadSpeed + app.OtherDownloadSpeed;
                        activeConns = app.ActiveProxyConnections + app.ActiveDirectConnections + app.ActiveOtherConnections;
                        break;
                }

                if (!string.IsNullOrEmpty(trimmedSearch)
                    && !app.ProcessName.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase)
                    && !app.ProcessPath.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var model = new AppTrafficModel
                {
                    ProcessKey = app.ProcessKey,
                    ProcessName = app.ProcessName,
                    ProcessPath = app.ProcessPath,
                    ActiveConnections = activeConns,
                    UploadSpeed = upSpeed,
                    DownloadSpeed = downSpeed,
                    UploadTotal = upTotal,
                    DownloadTotal = downTotal,
                    UploadSpeedDisplay = Utils.HumanFySpeed(upSpeed),
                    DownloadSpeedDisplay = Utils.HumanFySpeed(downSpeed),
                    UploadTrafficDisplay = Utils.HumanFyBytes(upTotal),
                    DownloadTrafficDisplay = Utils.HumanFyBytes(downTotal),
                    TotalTrafficDisplay = Utils.HumanFyBytes(upTotal + downTotal),
                    LastActiveTime = app.LastActiveTime,
                    LastActiveDisplay = app.LastActiveTime == DateTime.MinValue
                        ? string.Empty
                        : app.LastActiveTime.ToString("HH:mm:ss"),
                };

                models.Add(model);
                totalActiveConnections += activeConns;
                totalUpSpeed += upSpeed;
                totalDownSpeed += downSpeed;
                totalUp += upTotal;
                totalDown += downTotal;
            }

            var sorted = SortModels(models, sortMode);
            var summary = new AppTrafficSummary(
                sorted.Count,
                totalActiveConnections,
                totalUpSpeed,
                totalDownSpeed,
                totalUp,
                totalDown);

            return new AppTrafficReport(sorted, summary);
        }
    }

    public static EConnectionRouteCategory ClassifyConnection(ConnectionItem item)
    {
        var firstChain = item.chains?.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();
        if (!string.IsNullOrEmpty(firstChain))
        {
            if (firstChain.Equals(Global.DirectTag, StringComparison.OrdinalIgnoreCase))
            {
                return EConnectionRouteCategory.Direct;
            }

            if (firstChain.Equals(Global.BlockTag, StringComparison.OrdinalIgnoreCase)
                || firstChain.Equals("reject", StringComparison.OrdinalIgnoreCase)
                || firstChain.Equals("reject-drop", StringComparison.OrdinalIgnoreCase))
            {
                return EConnectionRouteCategory.Blocked;
            }

            return EConnectionRouteCategory.Proxy;
        }

        if (!string.IsNullOrWhiteSpace(item.rule))
        {
            if (item.rule.Contains(Global.DirectTag, StringComparison.OrdinalIgnoreCase))
            {
                return EConnectionRouteCategory.Direct;
            }

            if (item.rule.Contains(Global.BlockTag, StringComparison.OrdinalIgnoreCase)
                || item.rule.Contains("reject", StringComparison.OrdinalIgnoreCase))
            {
                return EConnectionRouteCategory.Blocked;
            }
        }

        return EConnectionRouteCategory.Proxy;
    }

    public static (string Key, string Name, string Path) ResolveProcessIdentity(MetadataItem? metadata, string unknownLabel)
    {
        var processPath = metadata?.processPath?.Trim();
        var process = metadata?.process?.Trim();

        if (!string.IsNullOrEmpty(processPath))
        {
            var name = !string.IsNullOrEmpty(process) ? ExtractFileName(process) : ExtractFileName(processPath);
            return (processPath, name, processPath);
        }

        if (!string.IsNullOrEmpty(process))
        {
            return (process, ExtractFileName(process), process);
        }

        var sourceIp = metadata?.sourceIP?.Trim();
        if (!IsTunInbound(metadata?.type) && IsRemoteLanAddress(sourceIp))
        {
            return ($"lan:{sourceIp}", $"LAN ({sourceIp})", sourceIp!);
        }

        return (UnknownProcessKey, unknownLabel, string.Empty);
    }

    public static string ExtractFileName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim().TrimEnd('\\', '/');
        var lastSep = trimmed.LastIndexOfAny(['\\', '/']);
        return lastSep >= 0 && lastSep < trimmed.Length - 1
            ? trimmed[(lastSep + 1)..]
            : trimmed;
    }

    private static bool IsTunInbound(string? inboundType)
    {
        return !string.IsNullOrWhiteSpace(inboundType)
            && inboundType.Contains("tun", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRemoteLanAddress(string? sourceIp)
    {
        if (string.IsNullOrWhiteSpace(sourceIp))
        {
            return false;
        }

        if (!IPAddress.TryParse(sourceIp, out var ip))
        {
            return false;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any);
    }

    private static ulong ToBytesPerSecond(ulong deltaBytes, double elapsedSeconds)
    {
        if (deltaBytes == 0 || elapsedSeconds <= 0)
        {
            return 0;
        }

        var speed = Math.Round(deltaBytes / elapsedSeconds);
        return speed <= 0 ? 0 : (ulong)speed;
    }

    private static List<AppTrafficModel> SortModels(List<AppTrafficModel> models, int sortMode)
    {
        return sortMode switch
        {
            1 => models
                .OrderByDescending(m => m.UploadSpeed)
                .ThenByDescending(m => m.TotalTraffic)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            2 => models
                .OrderByDescending(m => m.DownloadTotal)
                .ThenByDescending(m => m.DownloadSpeed)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            3 => models
                .OrderByDescending(m => m.UploadTotal)
                .ThenByDescending(m => m.UploadSpeed)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            4 => models
                .OrderByDescending(m => m.TotalTraffic)
                .ThenByDescending(m => m.DownloadSpeed + m.UploadSpeed)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            5 => models
                .OrderByDescending(m => m.ActiveConnections)
                .ThenByDescending(m => m.TotalTraffic)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            6 => models
                .OrderBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(m => m.TotalTraffic)
                .ToList(),
            _ => models
                .OrderByDescending(m => m.DownloadSpeed)
                .ThenByDescending(m => m.UploadSpeed)
                .ThenByDescending(m => m.TotalTraffic)
                .ThenBy(m => m.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };
    }
}
