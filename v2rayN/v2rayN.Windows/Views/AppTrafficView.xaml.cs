using System.Windows.Controls;
using v2rayN.Base;

namespace v2rayN.Views;

/// <summary>
/// Interaction logic for AppTrafficView.xaml
/// </summary>
public partial class AppTrafficView
{
    private static Config _config;
    private static readonly string _tag = "AppTrafficView";

    public AppTrafficView()
    {
        InitializeComponent();
        _config = ConfigTextHandler.Config;

        btnAutofitColumnWidth.Click += BtnAutofitColumnWidth_Click;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.AppTrafficItems, v => v.lstAppTraffic.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSource, v => v.lstAppTraffic.SelectedItem).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.ProcessFilter, v => v.txtProcessFilter.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.TrafficFilterSelected, v => v.cmbTrafficFilter.SelectedIndex).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SortingSelected, v => v.cmbSorting.SelectedIndex).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRefresh, v => v.togAutoRefresh.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SummaryText, v => v.txtSummary.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ShowCoreNotice, v => v.borderCoreNotice.Visibility).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CoreNoticeText, v => v.txtCoreNotice.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CanSwitchToSingbox, v => v.btnSwitchToSingbox.Visibility).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.ResetTrafficCmd, v => v.btnResetTraffic).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ResetTrafficCmd, v => v.menuResetTraffic).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ViewAppConnectionsCmd, v => v.menuViewAppConnections).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CloseAppConnectionsCmd, v => v.menuCloseAppConnections).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SwitchToSingboxCmd, v => v.btnSwitchToSingbox).DisposeWith(disposables);

            AppEvents.AppExitRequested
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => StorageUI())
                .DisposeWith(disposables);
        });

        RestoreUI();
    }

    private void BtnAutofitColumnWidth_Click(object sender, RoutedEventArgs e)
    {
        AutofitColumnWidth();
    }

    private void LstAppTraffic_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ViewModel?.ViewSelectedAppConnections();
    }

    private void AutofitColumnWidth()
    {
        try
        {
            foreach (var it in lstAppTraffic.Columns)
            {
                it.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #region UI

    private void RestoreUI()
    {
        try
        {
            var lvColumnItem = _config.ClashUIItem?.AppTrafficColumnItem?.OrderBy(t => t.Index).ToList();
            if (lvColumnItem == null || lvColumnItem.Count == 0)
            {
                return;
            }

            var displayIndex = 0;
            foreach (var item in lvColumnItem)
            {
                foreach (var col in lstAppTraffic.Columns.Cast<MyDGTextColumn>())
                {
                    if (col.ExName == item.Name)
                    {
                        if (item.Width > 0)
                        {
                            col.Width = item.Width;
                        }

                        col.DisplayIndex = displayIndex++;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void StorageUI()
    {
        try
        {
            List<ColumnItem> lvColumnItem = [];
            foreach (var col in lstAppTraffic.Columns.Cast<MyDGTextColumn>())
            {
                var name = col.ExName;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                lvColumnItem.Add(new()
                {
                    Name = name,
                    Width = (int)col.ActualWidth,
                    Index = col.DisplayIndex
                });
            }

            _config.ClashUIItem.AppTrafficColumnItem = lvColumnItem;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #endregion UI
}
