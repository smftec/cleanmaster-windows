using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CleanMaster.Core.Models;
using CleanMaster.Core.Rules;
using CleanMaster.Core.Utils;

namespace CleanMaster.App.Pages;

public partial class CleanSpacePage : Page, IParamPage
{
    private readonly MainWindow _main;
    private readonly ScannerService _scanner = new();
    private readonly CleanService _cleaner = new();
    private Controls.RingGauge? _groupScanRing;
    private int _tab;
    private CancellationTokenSource? _scanCts;

    /// <summary>tab -> 已扫描的行。</summary>
    private readonly Dictionary<int, List<ScanRowVM>> _tabRows = new();
    private readonly Dictionary<int, List<(IScanRule rule, RuleResult res)>> _tabResults = new();

    private static string[] TabNotes() => new[]
    {
        Services.Loc.T("clean.tabnote.0"),
        Services.Loc.T("clean.tabnote.1"),
        Services.Loc.T("clean.tabnote.2"),
        Services.Loc.T("clean.tabnote.3"),
        Services.Loc.T("clean.tabnote.4"),
    };

    public CleanSpacePage(MainWindow main)
    {
        InitializeComponent();
        _main = main;
        // 横幅高度随换行变化,同步规则区偏移
        PrivacyBanner.SizeChanged += (s, e) => UpdateRulesOffset();
    }

    public void OnNavigated(object? param)
    {
        // 深链参数为字符串("3"),UI 内部调用为 int——两种都接受
        if (param is int t) SetTab(t);
        else if (int.TryParse(param?.ToString(), out var t2)) SetTab(t2);
        else if (!_tabResults.ContainsKey(_tab) || !_tabRows.ContainsKey(_tab)) SetTab(_tab);
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && int.TryParse((string)rb.Tag, out var t) && IsLoaded)
            SetTab(t);
    }

    private int _settingsRevision;

    private async void SetTab(int tab)
    {
        _tab = tab;
        // 设置在扫描后发生过变化(如新增自定义目录)→ 已缓存结果作废,重扫当前组
        if (_settingsRevision != 0 && _settingsRevision != CleanMaster.Core.Store.SettingsService.Revision)
        {
            _tabRows.Clear();
            _tabResults.Clear();
        }
        _settingsRevision = CleanMaster.Core.Store.SettingsService.Revision;
        PrivacyBanner.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
        RecycleCard.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;
        RulesHost.Visibility = tab == 4 ? Visibility.Collapsed : Visibility.Visible;
        FooterBar.Visibility = tab == 4 ? Visibility.Collapsed : Visibility.Visible;
        TabNoteText.Text = TabNotes()[tab];
        UpdateRulesOffset();

        if (tab == 4)
        {
            await RefreshRecycleAsync();
            return;
        }
        if (!_tabRows.ContainsKey(tab))
        {
            await ScanGroupAsync(tab);
        }
        else
        {
            RenderRows(tab);
        }
    }

    /// <summary>隐私警告横幅可见时,把规则区下推到横幅下方(两者同单元格叠加)。</summary>
    private void UpdateRulesOffset()
    {
        double top = PrivacyBanner.Visibility == Visibility.Visible
            ? PrivacyBanner.ActualHeight + 26
            : 14;
        RulesHost.Margin = new Thickness(2, top, 2, 0);
    }

    private IEnumerable<IScanRule> RulesOfTab(int tab) => tab switch
    {
        0 => _scanner.Rules.Where(r => r.Group == RuleGroup.SystemJunk),
        1 => _scanner.Rules.Where(r => r.Group == RuleGroup.AppCache),
        2 => _scanner.Rules.Where(r => r.Group == RuleGroup.BrowserCache),
        3 => _scanner.Rules.Where(r => r.Group == RuleGroup.Privacy),
        _ => Enumerable.Empty<IScanRule>(),
    };

    private async Task ScanGroupAsync(int tab)
    {
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        GroupScanPanel.Visibility = Visibility.Visible;
        RulesHost.Visibility = Visibility.Collapsed;
        _groupScanRing = GroupScanPanel.Children.OfType<Controls.RingGauge>().FirstOrDefault();
        _groupScanRing?.SetPercent(0);
        GroupScanText.Text = Services.Loc.T("common.scanning");
        GroupScanDetailText.Text = "";
        try
        {
            var rules = RulesOfTab(tab).ToList();
            var ctx = _scanner.BuildContext(ct);
            var lastBytes = -1L;
            var progress = new Progress<ScanProgress>(p =>
            {
                _groupScanRing?.SetPercent(p.RuleTotal > 0 ? p.RuleIndex * 100.0 / p.RuleTotal : 0);
                GroupScanText.Text = string.Format(Services.Loc.T("clean.scan.detail"), p.RuleIndex, p.RuleTotal);
                if (p.FoundBytes != lastBytes)
                {
                    lastBytes = p.FoundBytes;
                    GroupScanDetailText.Text = string.Format(Services.Loc.T("clean.scan.detail.f"),
                        string.IsNullOrEmpty(p.Detail) ? "" : p.Detail + " · ", CleanMaster.Core.Utils.SizeText.OfBytes(p.FoundBytes));
                }
            });
            var results = await _scanner.ScanAsync(rules, ctx, progress);
            ct.ThrowIfCancellationRequested();
            var pairs = rules.Zip(results, (rule, res) => (rule, res))
                             .Where(p => p.res.Error == null && p.res.TotalSize > 0)
                             .ToList();
            _tabResults[tab] = pairs;
            _tabRows[tab] = pairs.Select(p => new ScanRowVM(p.res, p.rule)).ToList();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _main.ShowToast(Services.Loc.T("toast.scanfailed") + ex.Message, ToastType.Warning);
        }
        GroupScanPanel.Visibility = Visibility.Collapsed;
        RulesHost.Visibility = Visibility.Visible;
        if (_tab == tab) RenderRows(tab);
    }

    /// <summary>全局 Esc:取消进行中的分组扫描。</summary>
    public void TryCancelCurrent() => _scanCts?.Cancel();

    private void BtnStopGroupScan_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void RenderRows(int tab)
    {
        RuleList.Children.Clear();
        var rows = _tabRows.GetValueOrDefault(tab) ?? new();
        bool found = rows.Count > 0;
        foreach (var vm in rows)
        {
            var handle = RuleRowFactory.Create(vm, this, UpdateSelectionSummary);
            RuleList.Children.Add(handle.Row);
        }
        EmptyGroupText.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
        EmptyGroupText.Text = _tabResults.ContainsKey(tab)
            ? Services.Loc.T("clean.empty.clean")
            : Services.Loc.T("clean.empty.group");
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var rows = _tabRows.GetValueOrDefault(_tab) ?? new();
        int count = rows.Count(r => r.Selected);
        long bytes = rows.Where(r => r.Selected).Sum(r => r.Res.TotalSize);
        SelCountText.Text = count.ToString();
        SelSizeText.Text = SizeText.OfBytes(bytes);
    }

    private async void BtnScanGroup_Click(object sender, RoutedEventArgs e)
    {
        await ScanGroupAsync(_tab);
    }

    private async void BtnCleanSel_Click(object sender, RoutedEventArgs e)
    {
        var rows = (_tabRows.GetValueOrDefault(_tab) ?? new()).Where(r => r.Selected).ToList();
        if (rows.Count == 0)
        {
            _main.ShowToast(Services.Loc.T("toast.noselect"), ToastType.Info);
            return;
        }
        string confirmMsg = string.Format(Services.Loc.T("dlg.clean.nrules"), rows.Count, SizeText.OfBytes(rows.Sum(r => r.Res.TotalSize)));
        if (_tab == 3) confirmMsg += "\n\n" + Services.Loc.T("clean.privacy.warn");
        confirmMsg += "\n" + Services.Loc.T("dlg.clean.quarantinehint");
        if (!Services.DialogService.Confirm(_main, Services.Loc.T("dlg.clean.selected.title"), confirmMsg, Services.Loc.T("btn.clean.start")))
            return;

        BtnCleanSel.IsEnabled = false;
        try
        {
            var svc = new CleanService();
            var requests = rows.Select(r => new CleanRequestRule
            {
                Rule = r.Rule,
                Result = r.Res,
                Selected = r.Res.Items.ToList(),
            }).ToList();
            var summary = await svc.CleanAsync(requests, CancellationToken.None, null);
            _main.ShowToast(string.Format(Services.Loc.T("toast.cleandone"), SizeText.OfBytes(summary.FreedBytes)) +
                            (summary.SkipCount > 0 ? string.Format(Services.Loc.T("toast.skipped"), summary.SkipCount) : ""),
                            summary.FailCount > 0 ? ToastType.Warning : ToastType.Success);
            _tabRows.Remove(_tab);
            _tabResults.Remove(_tab);
            await ScanGroupAsync(_tab);
        }
        catch (Exception ex)
        {
            _main.ShowToast(Services.Loc.T("toast.cleanfailed") + ex.Message, ToastType.Warning);
        }
        finally
        {
            BtnCleanSel.IsEnabled = true;
        }
    }

    private async Task RefreshRecycleAsync()
    {
        RecycleInfoText.Text = Services.Loc.T("common.loading");
        var (size, count) = await Task.Run(() => Core.Utils.ShellUtil.QueryRecycleBin());
        RecycleInfoText.Text = count > 0
            ? string.Format(Services.Loc.T("recycle.info"), count, SizeText.OfBytes(size))
            : Services.Loc.T("recycle.empty");
        BtnEmptyBin.IsEnabled = count > 0;
    }

    private async void BtnEmptyBin_Click(object sender, RoutedEventArgs e)
    {
        var (size, count) = Core.Utils.ShellUtil.QueryRecycleBin();
        if (count == 0) return;
        if (!Services.DialogService.Confirm(_main, Services.Loc.T("recycle.confirm.title"),
            string.Format(Services.Loc.T("recycle.confirm.msg"), count, SizeText.OfBytes(size)), Services.Loc.T("btn.deleteperm"), Services.Loc.T("btn.cancel"), danger: true))
            return;
        BtnEmptyBin.IsEnabled = false;
        var ok = await Task.Run(() => Core.Utils.ShellUtil.EmptyRecycleBin());
        Core.Store.HistoryService.Add("Clean", string.Format(Services.Loc.T("clean.recyclebin.cleared"), count), "", size);
        _main.ShowToast(ok ? Services.Loc.T("toast.binemptied") : Services.Loc.T("toast.failed"), ok ? ToastType.Success : ToastType.Warning);
        await RefreshRecycleAsync();
    }

    private void BtnOpenBin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start("explorer.exe", "shell:RecycleBinFolder");
        }
        catch { }
    }
}
