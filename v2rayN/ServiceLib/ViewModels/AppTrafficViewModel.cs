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

        this.WhenActivated(disposables =>
        {
            RefreshAppTraffic();

            AppTrafficManager.Instance.SnapshotUpdated
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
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

    public ReactiveCommand<RxVoid, RxVoid> ResetTrafficCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ViewAppConnectionsCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseAppConnectionsCmd { get; }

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
