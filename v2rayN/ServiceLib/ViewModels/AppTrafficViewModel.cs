namespace ServiceLib.ViewModels;

public partial class AppTrafficViewModel : MyReactiveObject
{
    public AppTrafficViewModel()
    {
        _config = ConfigTextHandler.Config;
        AutoRefresh = _config.ClashUIItem.AppTrafficAutoRefresh;
        TrafficFilterSelected = Math.Clamp(_config.ClashUIItem.AppTrafficFilter, 0, 2);
        SortingSelected = Math.Clamp(_config.ClashUIItem.AppTrafficSorting, 0, 6);
        SummaryText = FormatSummary(new AppTrafficSummary(0, 0, 0, 0, 0, 0));

        var canSelect = this.WhenAnyValue(
            x => x.SelectedSource,
            selected => selected?.ProcessKey?.IsNotEmpty() == true);

        var canCloseAppConnections = this.WhenAnyValue(
            x => x.SelectedSource,
            selected => selected?.ProcessKey?.IsNotEmpty() == true && selected.ActiveConnections > 0);

        this.WhenAnyValue(x => x.AutoRefresh)
            .Subscribe(val => _config.ClashUIItem.AppTrafficAutoRefresh = val);

        this.WhenAnyValue(x => x.TrafficFilterSelected)
            .Where(val => val >= 0)
            .Subscribe(val =>
            {
                _config.ClashUIItem.AppTrafficFilter = val;
                RefreshAppTraffic();
            });

        this.WhenAnyValue(x => x.SortingSelected)
            .Where(val => val >= 0)
            .Subscribe(val =>
            {
                _config.ClashUIItem.AppTrafficSorting = val;
                RefreshAppTraffic();
            });

        this.WhenAnyValue(x => x.ProcessFilter)
            .Subscribe(_ => RefreshAppTraffic());

        ResetTrafficCmd = ReactiveCommand.Create(() =>
        {
            AppTrafficManager.Instance.Reset();
            RefreshAppTraffic();
        });

        ViewAppConnectionsCmd = ReactiveCommand.Create(() =>
        {
            ViewSelectedAppConnections();
        }, canSelect);

        CloseAppConnectionsCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await CloseSelectedAppConnectionsAsync();
        }, canCloseAppConnections);

        var canSwitchToSingbox = this.WhenAnyValue(x => x.CanSwitchToSingbox);
        SwitchToSingboxCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SwitchToSingboxAsync();
        }, canSwitchToSingbox);

        _ = UpdateCoreSupportStatusAsync();

        this.WhenActivated(disposables =>
        {
            RefreshAppTraffic();
            _ = UpdateCoreSupportStatusAsync();

            AppEvents.ClashUIVisibilityChanged
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .SubscribeAsync(async _ => await UpdateCoreSupportStatusAsync())
                .DisposeWith(disposables);

            AppTrafficManager.Instance.SnapshotUpdated
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    if (ShowCoreNotice && AppManager.Instance.IsRunningCore(ECoreType.sing_box))
                    {
                        ClearCoreNotice();
                    }
                    if (AutoRefresh && AppManager.Instance.ShowInTaskbar &&
                        AppManager.Instance.IsRunningCore(ECoreType.sing_box))
                    {
                        RefreshAppTraffic();
                    }
                })
                .DisposeWith(disposables);
        });
    }

    public BulkObservableCollection<AppTrafficModel> AppTrafficItems { get; } = [];

    [Reactive] public partial AppTrafficModel? SelectedSource { get; set; }

    [Reactive] public partial string ProcessFilter { get; set; }

    [Reactive] public partial int TrafficFilterSelected { get; set; }

    [Reactive] public partial int SortingSelected { get; set; }

    [Reactive] public partial bool AutoRefresh { get; set; }

    [Reactive] public partial string SummaryText { get; set; }

    [Reactive] public partial bool ShowCoreNotice { get; set; }

    [Reactive] public partial bool CanSwitchToSingbox { get; set; }

    [Reactive] public partial string CoreNoticeText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ResetTrafficCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ViewAppConnectionsCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseAppConnectionsCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SwitchToSingboxCmd { get; }

    public void RefreshAppTraffic()
    {
        var filter = Enum.IsDefined(typeof(EAppTrafficFilter), TrafficFilterSelected)
            ? (EAppTrafficFilter)TrafficFilterSelected
            : EAppTrafficFilter.All;

        var report = AppTrafficManager.Instance.Tracker.GetReport(filter, ProcessFilter, SortingSelected);
        var selectedKey = SelectedSource?.ProcessKey;

        AppTrafficItems.ReplaceRange(report.Items);
        SummaryText = FormatSummary(report.Summary);

        if (!string.IsNullOrEmpty(selectedKey))
        {
            SelectedSource = report.Items.FirstOrDefault(x =>
                string.Equals(x.ProcessKey, selectedKey, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void ViewSelectedAppConnections()
    {
        if (SelectedSource == null)
        {
            return;
        }

        var filterText = SelectedSource.ProcessKey == AppTrafficTracker.UnknownProcessKey
            ? string.Empty
            : SelectedSource.ProcessName;

        AppEvents.ViewAppConnectionsRequested.Publish(filterText);
    }

    private async Task CloseSelectedAppConnectionsAsync()
    {
        var selected = SelectedSource;
        if (selected == null || string.IsNullOrEmpty(selected.ProcessKey))
        {
            return;
        }

        var filter = Enum.IsDefined(typeof(EAppTrafficFilter), TrafficFilterSelected)
            ? (EAppTrafficFilter)TrafficFilterSelected
            : EAppTrafficFilter.All;

        await AppTrafficManager.Instance.CloseAppConnectionsAsync(selected.ProcessKey, filter);
        RxSchedulers.MainThreadScheduler.Schedule(RefreshAppTraffic);
    }

    private async Task UpdateCoreSupportStatusAsync()
    {
        if (AppManager.Instance.IsRunningCore(ECoreType.sing_box))
        {
            ClearCoreNotice();
            return;
        }

        var node = await ConfigTextHandler.GetDefaultServer();
        var canSwitch = CanUseSingbox(node);
        ShowCoreNotice = true;
        CanSwitchToSingbox = canSwitch;
        CoreNoticeText = canSwitch
            ? ResUI.AppTrafficRequiresSingboxHint
            : ResUI.AppTrafficRequiresTunOnlyHint;
    }

    private void ClearCoreNotice()
    {
        ShowCoreNotice = false;
        CanSwitchToSingbox = false;
        CoreNoticeText = string.Empty;
    }

    private async Task SwitchToSingboxAsync()
    {
        var node = await ConfigTextHandler.GetDefaultServer();
        if (!CanUseSingbox(node) || node == null)
        {
            NoticeManager.Instance.Enqueue(ResUI.AppTrafficRequiresTunOnlyHint);
            return;
        }

        _config.CoreTypeItem ??= [];
        var item = _config.CoreTypeItem.FirstOrDefault(t => t.ConfigType == node.ConfigType);
        if (item == null)
        {
            _config.CoreTypeItem.Add(new CoreTypeItem
            {
                ConfigType = node.ConfigType,
                CoreType = ECoreType.sing_box,
            });
        }
        else
        {
            item.CoreType = ECoreType.sing_box;
        }

        if (node.CoreType != null && node.CoreType != ECoreType.sing_box)
        {
            node.CoreType = null;
            await SQLiteHelper.Instance.UpdateAsync(node);
        }

        await ConfigTextHandler.SaveConfig();
        AppEvents.ReloadRequested.Publish(RxVoid.Default);
    }

    private static bool CanUseSingbox(ProfileItem? node)
    {
        if (node == null)
        {
            return false;
        }

        if (node.ConfigType is not (EConfigType.VMess or EConfigType.Shadowsocks or EConfigType.SOCKS
            or EConfigType.VLESS or EConfigType.Trojan or EConfigType.HTTP))
        {
            return false;
        }

        return node.GetNetwork() is not (nameof(ETransport.kcp) or nameof(ETransport.xhttp));
    }

    private static string FormatSummary(AppTrafficSummary summary)
    {
        return string.Format(
            ResUI.AppTrafficSummaryFormat ?? "Apps: {0} | Connections: {1} | ↑ {2} ({3}) | ↓ {4} ({5})",
            summary.AppCount,
            summary.ActiveConnections,
            Utils.HumanFySpeed(summary.UploadSpeed),
            Utils.HumanFyBytes(summary.UploadTotal),
            Utils.HumanFySpeed(summary.DownloadSpeed),
            Utils.HumanFyBytes(summary.DownloadTotal));
    }
}
