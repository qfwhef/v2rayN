namespace ServiceLib.ViewModels;

public partial class ClashConnectionsViewModel : MyReactiveObject
{
    private int _tickCounter;

    public ClashConnectionsViewModel()
    {
        _config = ConfigTextHandler.Config;
        AutoRefresh = _config.ClashUIItem.ConnectionsAutoRefresh;

        var canEditRemove = this.WhenAnyValue(
            x => x.SelectedSource,
            selectedSource => selectedSource?.Id?.IsNotEmpty() == true);

        this.WhenAnyValue(
                x => x.AutoRefresh)
            .Subscribe(_ => { _config.ClashUIItem.ConnectionsAutoRefresh = AutoRefresh; });

        this.WhenAnyValue(x => x.HostFilter)
            .Subscribe(_ => RefreshFromLatestSnapshot());

        ConnectionCloseCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(false);
        }, canEditRemove);

        ConnectionCloseAllCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(true);
        });

        AppEvents.ViewAppConnectionsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(processFilter =>
            {
                HostFilter = processFilter;
                RefreshFromLatestSnapshot();
            });

        this.WhenActivated(disposables =>
        {
            RefreshFromLatestSnapshot();

            AppTrafficManager.Instance.SnapshotUpdated
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(snapshot =>
                {
                    if (!(AutoRefresh && AppManager.Instance.ShowInTaskbar &&
                          AppManager.Instance.IsRunningCore(ECoreType.sing_box)))
                    {
                        return;
                    }

                    var interval = _config.ClashUIItem.ConnectionsRefreshInterval;
                    if (interval <= 0)
                    {
                        return;
                    }

                    _tickCounter++;
                    if (_tickCounter % interval != 0)
                    {
                        return;
                    }

                    _ = RefreshTrackedConnections(snapshot.Connections);
                })
                .DisposeWith(disposables);
        });
    }

    public BulkObservableCollection<ClashConnectionModel> ConnectionItems { get; } = [];

    [Reactive] public partial ClashConnectionModel? SelectedSource { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseAllCmd { get; }

    [Reactive] public partial string HostFilter { get; set; }

    [Reactive] public partial bool AutoRefresh { get; set; }

    private void RefreshFromLatestSnapshot()
    {
        var snapshot = AppTrafficManager.Instance.Tracker.LatestSnapshot;
        _ = RefreshTrackedConnections(snapshot.Connections);
    }

    private async Task GetClashConnections()
    {
        var ret = await ClashApiManager.Instance.GetConnections();
        if (ret == null)
        {
            return;
        }

        var snapshot = AppTrafficManager.Instance.Tracker.ProcessSnapshot(ret);
        AppTrafficManager.Instance.SnapshotUpdated.Publish(snapshot);

        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            _ = RefreshTrackedConnections(snapshot.Connections);
        });
    }

    public async Task RefreshConnections(List<ConnectionItem>? connections)
    {
        var unknownLabel = ResUI.TbAppTrafficUnknown ?? "Unknown";
        var tracked = new List<TrackedConnectionSnapshot>();
        foreach (var item in connections ?? [])
        {
            if (item.metadata == null)
            {
                continue;
            }

            var (key, name, path) = AppTrafficTracker.ResolveProcessIdentity(item.metadata, unknownLabel);
            var category = AppTrafficTracker.ClassifyConnection(item);
            tracked.Add(new TrackedConnectionSnapshot(item, key, name, path, 0, 0, category));
        }

        await RefreshTrackedConnections(tracked);
    }

    public async Task RefreshTrackedConnections(IReadOnlyList<TrackedConnectionSnapshot>? connections)
    {
        var dtNow = DateTime.Now;
        var filter = HostFilter?.Trim();
        var selectedId = SelectedSource?.Id;
        var lstModel = new List<ClashConnectionModel>();

        foreach (var tracked in connections ?? [])
        {
            var item = tracked.Connection;
            if (item.metadata == null)
            {
                continue;
            }

            var dest = item.metadata.host.IsNullOrEmpty() ? item.metadata.destinationIP : item.metadata.host;
            var hostSb = new StringBuilder();
            hostSb.Append(dest);
            hostSb.Append($":{item.metadata.destinationPort}");
            if (!string.IsNullOrEmpty(item.metadata.sniffHost) &&
                dest?.Equals(item.metadata.sniffHost, StringComparison.OrdinalIgnoreCase) == false)
            {
                hostSb.Append($" ({item.metadata.sniffHost})");
            }
            var host = hostSb.ToString();
            var chain = $"{item.rule} , {string.Join("->", item.chains ?? [])}";

            if (!string.IsNullOrEmpty(filter)
                && !host.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !tracked.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !tracked.ProcessPath.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !chain.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var elapsed = dtNow - item.start;
            var totalSeconds = elapsed.TotalSeconds < 0 ? 1 : elapsed.TotalSeconds;
            var elapsedText = elapsed < TimeSpan.Zero ? "00:00:00" : elapsed.ToString(@"hh\:mm\:ss");

            var model = new ClashConnectionModel
            {
                Id = item.id,
                Network = item.metadata.network,
                Type = item.metadata.type,
                Host = host,
                Upload = item.upload,
                Download = item.download,
                UploadSpeed = tracked.UploadSpeed,
                DownloadSpeed = tracked.DownloadSpeed,
                UploadTraffic = Utils.HumanFyBytes(item.upload),
                DownloadTraffic = Utils.HumanFyBytes(item.download),
                UploadSpeedDisplay = Utils.HumanFySpeed(tracked.UploadSpeed),
                DownloadSpeedDisplay = Utils.HumanFySpeed(tracked.DownloadSpeed),
                Time = totalSeconds,
                Elapsed = elapsedText,
                Chain = chain,
                ProcessName = tracked.ProcessName,
                ProcessPath = tracked.ProcessPath,
            };

            lstModel.Add(model);
        }

        ConnectionItems.ReplaceRange(lstModel);

        if (!string.IsNullOrEmpty(selectedId))
        {
            SelectedSource = lstModel.FirstOrDefault(x => string.Equals(x.Id, selectedId, StringComparison.Ordinal));
        }

        await Task.CompletedTask;
    }

    public async Task ClashConnectionClose(bool all)
    {
        var id = string.Empty;
        if (!all)
        {
            var item = SelectedSource;
            if (string.IsNullOrEmpty(item?.Id))
            {
                return;
            }
            id = item.Id;
        }
        await ClashApiManager.Instance.CloseConnection(id);
        await GetClashConnections();
    }
}
