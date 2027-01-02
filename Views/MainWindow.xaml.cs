using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DreamSpiral.Core;
using DreamSpiral.Models;
using Microsoft.Win32;

namespace DreamSpiral.Views;

public partial class MainWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly GameData _data;
    private readonly RouteEngine _engine;
    private readonly MapPredictor _mp;
    private readonly DispatcherTimer _watchTimer;
    private readonly ObservableCollection<ArPlanRow> _arPlanRows = [];
    private readonly LiveTrackerSession _tracker = new();
    private readonly AutoPauseService _autoPause = new();

    private MiniTrackerWindow? _miniWindow;
    private int _clearTurns = 1;
    private bool _syncingTurns;
    private string? _cachedWsPath;
    private string? _cachedMazePath;
    private string? _cachedHpPath;
    private string _lastLiveStamp = "";
    private LiveSnapshot? _lastLiveSnapshot;
    private LiveHudState? _lastLiveHud;
    private LiveSnapshot? _arPlanAnchorSnapshot;
    private bool _arPlanStartedInMaze;
    private LiveSnapshot? _pendingSnap;
    private DateTime _pendingStampUtc = DateTime.MinValue;
    private int _liveConsecutiveFailures;
    private bool _livePollInFlight;

    private AppSettings _settings = new();
    private bool _syncingSettings;
    private string _lang = "cn";
    private string? _seedPath;
    private DateTime _lastSeedWriteUtc = DateTime.MinValue;
    private FullAnchor? _lastAnchor;
    private int? _arFirstM;
    private int? _arFirstLen;

    private AutoRouteResult? _arResult;
    private WordQueryResult? _wqResult;
    private AutoPlanRecord? _selectedArPlan;
    private string _arSort1Prop = "Cost";
    private ListSortDirection _arSort1Dir = ListSortDirection.Ascending;
    private string _arSort2Prop = "Fields";
    private ListSortDirection _arSort2Dir = ListSortDirection.Ascending;

    private List<WqAbilityRow> _wqRows = [];
    private readonly HashSet<int> _wqSelectedIds = [];

    private CancellationTokenSource? _activeCts;
    private bool _isBusy;
    private bool _uiReady;

    public MainWindow()
    {
        _settings = AppConfigStore.Load();
        _lang = _settings.TermLanguage;
        App.ApplyTheme(AppConfigStore.ResolveIsDark(_settings.ThemeMode));

        InitializeComponent();

        // Clamp window gracefully to screen work area (DIPs) on smaller/high-DPI displays
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1320, wa.Width * 0.94);
        Height = Math.Min(820, wa.Height * 0.92);

        _data = new GameData();
        _engine = new RouteEngine(_data);
        _mp = new MapPredictor(_data);

        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(LiveSaveReader.PollIntervalMs) };
        _watchTimer.Tick += OnWatchTick;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _uiReady = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int pref = DwmwcpDoNotRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        SyncSettingsToUi();
        TxtSettingsDataDir.Text = AppDataPaths.RootDir;
        UpdateModelGateBadge();
        RefreshWqAbilityList();
        RenderArEmptyGuide();
        if (!_data.IsLoaded)
        {
            AppLogger.Warn($"数据加载警告：{string.Join("; ", _data.Warnings)}");
            SetArStatus($"数据加载警告：{string.Join("; ", _data.Warnings)}", "warn");
        }
        else
        {
            _ = CalibrateAsync(silentIfMissing: true);
        }

        BtnWatch.IsChecked = true;
        BtnMiniWindow.IsChecked = true;
    }

    private void RenderArEmptyGuide()
    {
        PanelArGuide.Children.Clear();
        var box = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(14, 12, 14, 12),
        };
        box.SetResourceReference(Border.BackgroundProperty, "BgSubtle");
        box.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        var sp = new StackPanel();
        var title = new TextBlock
        {
            Text = "快速上手",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        sp.Children.Add(title);
        string[] steps =
        [
            "1. 点击右上角「读档」自动读取本地存档",
            "2. 填写目标数量或筛选词（留空 = 任意 SSR/专属；填写筛选词时全部满足，支持 词条:数量，未写数量默认按目标数量计算）",
            "3. 点击「演算」，从左下角选方案，按本栏每层指引推进即可"
        ];
        foreach (var line in steps)
        {
            var tb = new TextBlock
            {
                Text = line,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5),
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            sp.Children.Add(tb);
        }
        box.Child = sp;
        PanelArGuide.Children.Add(box);
    }

    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs e) { }

    private void OnWindowStateChanged(object sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootBorder.Margin = maximized ? new Thickness(7) : new Thickness(0);
        if (IconMax != null)
        {
            IconMax.Data = Geometry.Parse(maximized
                ? "M2.5,0.5 H9.5 V7.5 H7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z"
                : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object sender, CancelEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _watchTimer.Stop();
        _activeCts?.Cancel();
        if (_miniWindow != null)
        {
            _miniWindow.IsVisibleChanged -= OnMiniWindowVisibilityChanged;
            _miniWindow.Close();
            _miniWindow = null;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (!_isBusy) _ = CalibrateAsync(false);
        }
        else if (e.Key == Key.Escape && _isBusy)
        {
            e.Handled = true;
            _activeCts?.Cancel();
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            if (_isBusy) return;
            if (MainTabs.SelectedIndex == 0) OnArRunClick(sender, e);
            else if (MainTabs.SelectedIndex == 1) OnWqRunClick(sender, e);
        }
    }

    // ─── Scoped Status & Busy Helpers (No cross-tab status leaks) ───
    private void SetArStatus(string msg, string level = "muted")
    {
        if (TxtArState == null) return;
        TxtArState.Text = msg;
        string fgKey = level switch
        {
            "err" => "DangerText",
            "warn" => "WarningText",
            "ok" => "SuccessText",
            "busy" => "AccentHover",
            _ => "TextMuted",
        };
        TxtArState.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
    }

    private void SetWqStatus(string msg, string level = "muted")
    {
        if (TxtWqMeta == null) return;
        TxtWqMeta.Text = msg;
        string fgKey = level switch
        {
            "err" => "DangerText",
            "warn" => "WarningText",
            "ok" => "SuccessText",
            "busy" => "AccentHover",
            _ => "TextMuted",
        };
        TxtWqMeta.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        PbBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BtnArRun.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        BtnCancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BtnCalibrate.IsEnabled = !busy;
        BtnWqRun.IsEnabled = !busy;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        if (MainTabs.SelectedIndex == 1) SetWqStatus("正在停止查询…", "warn");
        else SetArStatus("正在停止演算…", "warn");
    }

    // ─── Settings, Theme & Language ───
    private void SyncSettingsToUi()
    {
        _syncingSettings = true;
        try
        {
            RbSetPersistYes.IsChecked = _settings.PersistSettings;
            RbSetPersistNo.IsChecked = !_settings.PersistSettings;

            RbSetThemeSystem.IsChecked = _settings.ThemeMode == "system";
            RbSetThemeDark.IsChecked = _settings.ThemeMode == "dark";
            RbSetThemeLight.IsChecked = _settings.ThemeMode == "light";

            RbSetLangCn.IsChecked = _settings.TermLanguage != "ja";
            RbSetLangJa.IsChecked = _settings.TermLanguage == "ja";

            RbSetLogDebug.IsChecked = _settings.LogLevel == "DEBUG";
            RbSetLogInfo.IsChecked = _settings.LogLevel == "INFO";
            RbSetLogWarn.IsChecked = _settings.LogLevel == "WARN";
            RbSetLogError.IsChecked = _settings.LogLevel == "ERROR";

            RbSetExpYes.IsChecked = _settings.EnableExperimental;
            RbSetExpNo.IsChecked = !_settings.EnableExperimental;
            ChkExpPauseSsr.IsChecked = _settings.ExpPauseBeforeSsr;
            ChkExpPauseDetour.IsChecked = _settings.ExpPauseOnDetour;
            ChkExpPauseExit.IsChecked = _settings.ExpPauseOnExit;
            PanelExpOptions.Visibility = _settings.EnableExperimental ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _settings.ThemeMode != "system") return;
        Dispatcher.BeginInvoke(() =>
        {
            bool dark = AppConfigStore.ResolveIsDark("system");
            if (App.IsDark != dark)
            {
                App.ApplyTheme(dark);
                if (_selectedArPlan != null) RenderSelectedArPlan();
                if (_wqResult is { Ok: true }) PopulateWqResults(_wqResult);
            }
        });
    }

    private void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncingSettings) return;

        string prevLang = _lang;
        bool prevDark = App.IsDark;

        _settings.PersistSettings = RbSetPersistYes.IsChecked == true;
        _settings.ThemeMode = RbSetThemeDark.IsChecked == true ? "dark" : (RbSetThemeLight.IsChecked == true ? "light" : "system");
        _settings.TermLanguage = RbSetLangJa.IsChecked == true ? "ja" : "cn";
        _settings.LogLevel = RbSetLogDebug.IsChecked == true ? "DEBUG" : (RbSetLogInfo.IsChecked == true ? "INFO" : (RbSetLogError.IsChecked == true ? "ERROR" : "WARN"));
        _settings.EnableExperimental = RbSetExpYes.IsChecked == true;
        _settings.ExpPauseBeforeSsr = ChkExpPauseSsr.IsChecked == true;
        _settings.ExpPauseOnDetour = ChkExpPauseDetour.IsChecked == true;
        _settings.ExpPauseOnExit = ChkExpPauseExit.IsChecked == true;
        PanelExpOptions.Visibility = _settings.EnableExperimental ? Visibility.Visible : Visibility.Collapsed;

        AppConfigStore.Save(_settings);

        bool nextDark = AppConfigStore.ResolveIsDark(_settings.ThemeMode);
        if (nextDark != prevDark)
        {
            App.ApplyTheme(nextDark);
            if (_selectedArPlan != null) RenderSelectedArPlan();
            if (_wqResult is { Ok: true }) PopulateWqResults(_wqResult);
        }

        _lang = _settings.TermLanguage;
        if (_lang != prevLang)
        {
            RefreshWqAbilityList();
            if (_arResult is { Ok: true })
            {
                PopulateArPlans(_arResult);
                RenderSelectedArPlan();
            }
            RefreshLiveHud();
            if (_wqResult is { Ok: true })
                PopulateWqResults(_wqResult);
        }
    }

    // ─── Seed & Anchor Bar ───
    private void OnManualDrawerChanged(object sender, RoutedEventArgs e)
    {
        bool open = BtnManualDrawer.IsChecked == true;
        PanelManualDrawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TxtManualDrawer.Text = open ? "收起校准 ▴" : "手动校准 ▾";
    }

    private void OnWatchToggle(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (BtnWatch.IsChecked == true)
        {
            _liveConsecutiveFailures = 0;
            _pendingSnap = null;
            _watchTimer.Start();
            _miniWindow?.SetSyncStatus("追踪中", "ok");
            if (!_isBusy)
                _ = PollLiveOnceAsync(forceRead: _lastLiveSnapshot == null);
        }
        else
        {
            _watchTimer.Stop();
            _pendingSnap = null;
            _miniWindow?.SetSyncStatus("已暂停", "muted");
        }
    }

    private void OnMiniWindowToggle(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (BtnMiniWindow.IsChecked == true)
        {
            EnsureMiniWindow();
            if (BtnWatch.IsChecked != true)
                BtnWatch.IsChecked = true;
            _miniWindow!.Show();
            _miniWindow.Activate();
            RefreshLiveHud();
        }
        else
        {
            _miniWindow?.Hide();
        }
    }

    private void EnsureMiniWindow()
    {
        if (_miniWindow != null) return;
        _miniWindow = new MiniTrackerWindow();
        _miniWindow.SetTurns(_clearTurns);
        _miniWindow.TurnsChanged += t => SetClearTurns(t);
        _miniWindow.StepRoundRequested += delta =>
        {
            _tracker.StepRound(delta, _lastLiveSnapshot, _clearTurns);
            RefreshLiveHud();
        };
        _miniWindow.IsVisibleChanged += OnMiniWindowVisibilityChanged;
    }

    private void OnMiniWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_miniWindow != null && !_miniWindow.IsVisible && BtnMiniWindow.IsChecked == true)
            BtnMiniWindow.IsChecked = false;
    }

    private void OnMainTurnsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _syncingTurns || CmbClearTurns.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int t))
            SetClearTurns(t);
    }

    private void SetClearTurns(int turns)
    {
        int clamped = Math.Clamp(turns, 1, 4);
        if (_clearTurns == clamped) return;
        _clearTurns = clamped;
        _syncingTurns = true;
        try
        {
            if (CmbClearTurns != null && CmbClearTurns.SelectedIndex != clamped - 1)
                CmbClearTurns.SelectedIndex = clamped - 1;
            _miniWindow?.SetTurns(clamped);
        }
        finally
        {
            _syncingTurns = false;
        }
        if (_lastLiveSnapshot != null)
            _tracker.Advisor.ObserveRest(_lastLiveSnapshot, _clearTurns, _tracker.CurrentBossFloor());
        RefreshLiveHud();
    }

    private void OnWatchTick(object? sender, EventArgs e)
    {
        if (_settings.EnableExperimental && _autoPause.HasPendingTrigger && _lastLiveHud != null)
        {
            string? pauseReason = _autoPause.EvaluateAndPause(
                _settings, _lastLiveSnapshot, _lastLiveHud, _tracker.Plan, _tracker.RoundIndex, _tracker.RoundBaseFights, _engine, _data);
            if (!string.IsNullOrEmpty(pauseReason))
            {
                TxtLiveAlertInline.Text = $"已自动暂停 Auto：{pauseReason}";
                TxtLiveAlertInline.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
                TxtLiveAlertInline.Visibility = Visibility.Visible;
            }
        }
        if (_isBusy || _livePollInFlight) return;
        _ = PollLiveOnceAsync(forceRead: false);
    }

    private async Task PollLiveOnceAsync(bool forceRead)
    {
        if (_livePollInFlight) return;
        string? savePath = string.IsNullOrWhiteSpace(_seedPath) ? SeedReader.LocateSeedFile() : _seedPath;
        if (savePath == null || !File.Exists(savePath)) return;

        _cachedHpPath ??= LiveSaveReader.ResolveHpPath(savePath);

        // Pending debounce confirmation check
        if (_pendingSnap != null)
        {
            if ((DateTime.UtcNow - _pendingStampUtc).TotalMilliseconds < LiveSaveReader.DebounceConfirmMs)
                return;

            string currentStamp = LiveSaveReader.BuildLiveStamp(savePath, _cachedWsPath, _cachedMazePath, _cachedHpPath);
            if (string.Equals(currentStamp, _pendingSnap.Stamp, StringComparison.Ordinal))
            {
                var confirmed = _pendingSnap;
                _pendingSnap = null;
                CommitLiveSnapshot(confirmed, updateSeedBoxes: true);
                return;
            }
            // Stamp changed again during debounce window; fall through to re-read
            _pendingSnap = null;
            forceRead = true;
        }

        string stamp = LiveSaveReader.BuildLiveStamp(savePath, _cachedWsPath, _cachedMazePath, _cachedHpPath);
        if (!forceRead && !string.IsNullOrEmpty(_lastLiveStamp) && string.Equals(stamp, _lastLiveStamp, StringComparison.Ordinal))
            return;

        _livePollInFlight = true;
        try
        {
            string? wsPath = _cachedWsPath;
            string? mazePath = _cachedMazePath;
            string? hpPath = _cachedHpPath;
            bool needRediscover = string.IsNullOrEmpty(wsPath) || string.IsNullOrEmpty(mazePath);

            var (snap, newWs, newMaze) = await Task.Run(() =>
            {
                string? w = wsPath;
                string? m = mazePath;
                if (needRediscover)
                {
                    var fa = _mp.ReadFullAnchor(savePath);
                    if (fa != null)
                    {
                        w = LiveSaveReader.ResolveSiblingPath(savePath, fa.WsFile);
                        m = LiveSaveReader.ResolveSiblingPath(savePath, fa.MazeFile);
                    }
                }
                var s = LiveSaveReader.ReadFastSnapshot(_data, savePath, w, m, hpPath);
                return (s, w, m);
            });

            _cachedWsPath = newWs;
            _cachedMazePath = newMaze;
            _liveConsecutiveFailures = 0;
            _miniWindow?.SetSyncStatus("已同步", "ok");

            if (_lastLiveSnapshot != null && LiveTrackerSession.IsCriticalTransition(_lastLiveSnapshot, snap, _clearTurns))
            {
                _pendingSnap = snap;
                _pendingStampUtc = DateTime.UtcNow;
                _miniWindow?.SetSyncStatus("确认中…", "warn");
                return;
            }

            CommitLiveSnapshot(snap, updateSeedBoxes: true);
        }
        catch
        {
            _liveConsecutiveFailures++;
            if (_liveConsecutiveFailures >= 2)
                _miniWindow?.SetSyncStatus("正在核对存档", "warn");
            if (_liveConsecutiveFailures % 5 == 0)
            {
                _cachedWsPath = null;
                _cachedMazePath = null;
            }
        }
        finally
        {
            _livePollInFlight = false;
        }
    }

    private void CommitLiveSnapshot(LiveSnapshot snap, bool updateSeedBoxes)
    {
        _lastLiveSnapshot = snap;
        _lastLiveStamp = snap.Stamp;
        _lastAnchor = snap.Anchor;
        try { _lastSeedWriteUtc = File.GetLastWriteTimeUtc(snap.Anchor.Path); } catch { }

        if (updateSeedBoxes && snap.Anchor.S18 != null)
        {
            TxtS18X.Text = snap.Anchor.S18.State.X.ToString();
            TxtS18Y.Text = snap.Anchor.S18.State.Y.ToString();
            TxtS18Z.Text = snap.Anchor.S18.State.Z.ToString();
            TxtS18W.Text = snap.Anchor.S18.State.W.ToString();
            TxtS18Idx.Text = snap.Anchor.S18.Idx.ToString();
        }
        if (updateSeedBoxes && snap.Anchor.S14 != null)
        {
            TxtS14X.Text = snap.Anchor.S14.State.X.ToString();
            TxtS14Y.Text = snap.Anchor.S14.State.Y.ToString();
            TxtS14Z.Text = snap.Anchor.S14.State.Z.ToString();
            TxtS14W.Text = snap.Anchor.S14.State.W.ToString();
            TxtS14Idx.Text = snap.Anchor.S14.Idx.ToString();
        }

        RbArIn.IsEnabled = snap.Anchor.InMaze;
        if (snap.Anchor.InMaze) RbArIn.IsChecked = true;
        else RbArOut.IsChecked = true;
        BtnArFirstCfg.IsEnabled = snap.Anchor.InMaze && RbArIn.IsChecked == true;

        _tracker.ApplyConfirmedSnapshot(snap, _clearTurns);
        RefreshLiveHud();
    }

    private void RefreshLiveHud()
    {
        var allowedRarities = GetAllowedDropRarities();
        var hud = _tracker.BuildHud(_lastLiveSnapshot, _clearTurns, _engine, _data, _lang, allowedRarities);
        _lastLiveHud = hud;
        if (hud.HasSnapshot)
        {
            TxtAnchorLiveSummary.Text = string.IsNullOrWhiteSpace(hud.VitalLine)
                ? hud.AnchorLine
                : $"{hud.AnchorLine} · {hud.VitalLine}";
        }

        string? inlineMsg = null;
        string inlineColor = "WarningText";
        if (hud.Alert != null)
        {
            inlineMsg = hud.Alert.Text;
            inlineColor = hud.Alert.Severity == "err" ? "DangerText" : (hud.Alert.Severity == "ok" ? "SuccessText" : "WarningText");
        }
        else if (hud.BossAdvice != null)
        {
            inlineMsg = hud.BossAdvice.Headline;
            inlineColor = hud.BossAdvice.Severity == "warn" ? "WarningText" : (hud.BossAdvice.Severity == "ok" ? "SuccessText" : "Accent");
        }
        else if (hud.HasPlan && BtnWatch.IsChecked == true)
        {
            inlineMsg = hud.PlanCompleted
                ? hud.RoundTitle
                : $"第 {hud.RoundIndex + 1}/{hud.TotalRounds} 轮 · {hud.RemainingHeadline}";
            inlineColor = "Accent";
        }

        if (!string.IsNullOrWhiteSpace(inlineMsg))
        {
            TxtLiveAlertInline.Text = inlineMsg;
            TxtLiveAlertInline.SetResourceReference(TextBlock.ForegroundProperty, inlineColor);
            TxtLiveAlertInline.Visibility = Visibility.Visible;
        }
        else
        {
            TxtLiveAlertInline.Visibility = Visibility.Collapsed;
        }

        if (BtnWatch.IsChecked == true)
        {
            string? pauseReason = _autoPause.EvaluateAndPause(
                _settings, _lastLiveSnapshot, hud, _tracker.Plan, _tracker.RoundIndex, _tracker.RoundBaseFights, _engine, _data);
            if (!string.IsNullOrEmpty(pauseReason))
            {
                TxtLiveAlertInline.Text = $"已自动暂停 Auto：{pauseReason}";
                TxtLiveAlertInline.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
                TxtLiveAlertInline.Visibility = Visibility.Visible;
            }
        }

        _miniWindow?.UpdateHud(hud);
    }

    private void OnBrowseSeedClick(object sender, RoutedEventArgs e)
    {
        string initDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        var dlg = new OpenFileDialog
        {
            Title = "选择本地存档文件（_bcdb0_ 目录下的大写 hex 文件）",
            InitialDirectory = Directory.Exists(initDir) ? initDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Filter = "所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
        {
            _seedPath = dlg.FileName;
            _cachedWsPath = null;
            _cachedMazePath = null;
            _cachedHpPath = null;
            _lastLiveStamp = "";
            _pendingSnap = null;
            TxtSeedPath.Text = _seedPath;
            SetSeedBadge("已指定", "Accent", "AccentSoft", "AccentSoftBorder");
            _ = CalibrateAsync(false);
        }
    }

    private void OnCalibrateClick(object sender, RoutedEventArgs e) => _ = CalibrateAsync(false);

    private void SetSeedBadge(string text, string fgKey, string bgKey, string bdKey)
    {
        TxtSeedStatus.Text = text;
        TxtSeedStatus.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        BadgeSeed.SetResourceReference(Border.BackgroundProperty, bgKey);
        BadgeSeed.SetResourceReference(Border.BorderBrushProperty, bdKey);
    }

    private void UpdateModelGateBadge()
    {
        bool final = _data.Model.Confidence == "final";
        if (final)
        {
            TxtModelGate.Text = "数值已标定";
            TxtModelGate.SetResourceReference(TextBlock.ForegroundProperty, "SuccessText");
            BadgeModelGate.SetResourceReference(Border.BackgroundProperty, "SuccessBg");
            BadgeModelGate.SetResourceReference(Border.BorderBrushProperty, "SuccessBorder");
        }
        else
        {
            TxtModelGate.Text = $"未标定 ({_data.Model.Confidence})";
            TxtModelGate.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
            BadgeModelGate.SetResourceReference(Border.BackgroundProperty, "WarningBg");
            BadgeModelGate.SetResourceReference(Border.BorderBrushProperty, "WarningBorder");
        }
    }

    private async Task CalibrateAsync(bool silentIfMissing, bool isAutoWatch = false)
    {
        if (_isBusy) return;
        SetBusy(true);
        if (!silentIfMissing)
            SetArStatus(isAutoWatch ? "检测到存档变化，重新校准中…" : "正在读取本地存档…", "busy");
        string? sp = _seedPath;
        try
        {
            var (info18, info14, full, liveSnap, wsPath, mazePath, hpPath) = await Task.Run(() =>
            {
                var (i18, i14) = SeedReader.ReadStreams(sp);
                FullAnchor? fa = i18 != null ? _mp.ReadFullAnchor(i18.Path) : null;
                if (i18 != null) SeedReader.SaveSeedLog(i18, i14);
                string? wp = fa != null ? LiveSaveReader.ResolveSiblingPath(i18!.Path, fa.WsFile) : null;
                string? mp = fa != null ? LiveSaveReader.ResolveSiblingPath(i18!.Path, fa.MazeFile) : null;
                string? hp = i18 != null ? LiveSaveReader.ResolveHpPath(i18.Path) : null;
                LiveSnapshot? snap = null;
                if (i18 != null && fa != null)
                {
                    try
                    {
                        snap = LiveSaveReader.ReadFastSnapshot(_data, i18.Path, wp, mp, hp);
                    }
                    catch
                    {
                        int minHp = LiveSaveReader.ReadMinHpPermille(hp);
                        string st = LiveSaveReader.BuildLiveStamp(i18.Path, wp, mp, hp);
                        snap = new LiveSnapshot(fa, 0, 0, st, -1, minHp, 0);
                    }
                }
                return (i18, i14, fa, snap, wp, mp, hp);
            });

            if (info18 == null)
            {
                SetSeedBadge("未检测到", "WarningText", "WarningBg", "WarningBorder");
                TxtAnchorLiveSummary.Text = "未找到存档，可点击「浏览」指定或展开「手动校准」";
                if (!silentIfMissing) SetArStatus("未检测到存档", "warn");
                return;
            }

            _lastSeedWriteUtc = File.GetLastWriteTimeUtc(info18.Path);
            _cachedWsPath = wsPath;
            _cachedMazePath = mazePath;
            _cachedHpPath = hpPath;
            _lastAnchor = full;
            TxtSeedPath.Text = info18.Path;
            SetSeedBadge(string.IsNullOrWhiteSpace(_seedPath) ? "已检测" : "已指定", "SuccessText", "SuccessBg", "SuccessBorder");

            TxtS18X.Text = info18.State.X.ToString();
            TxtS18Y.Text = info18.State.Y.ToString();
            TxtS18Z.Text = info18.State.Z.ToString();
            TxtS18W.Text = info18.State.W.ToString();
            TxtS18Idx.Text = info18.Index.ToString();

            if (info14 != null)
            {
                TxtS14X.Text = info14.State.X.ToString();
                TxtS14Y.Text = info14.State.Y.ToString();
                TxtS14Z.Text = info14.State.Z.ToString();
                TxtS14W.Text = info14.State.W.ToString();
                TxtS14Idx.Text = info14.Index.ToString();
            }

            if (liveSnap != null)
            {
                CommitLiveSnapshot(liveSnap, updateSeedBoxes: false);
                string scopeTip = liveSnap.Anchor.InMaze ? $"从 {liveSnap.Anchor.FieldNum}F 续推" : "自 51F 入场规划";
                SetArStatus(scopeTip, "muted");
            }
            else if (full != null)
            {
                string floorTxt = full.InMaze ? $"{full.FieldNum}F（迷宫内）" : $"{(full.FieldNum > 0 ? full.FieldNum : 51)}F（迷宫外）";
                string encTxt = full.EncDist.HasValue
                    ? $" · 暗雷倒计时 {full.EncDist.Value:F1}/{(full.NextEnc.HasValue ? full.NextEnc.Value.ToString("F0") : "—")}"
                    : "";
                TxtAnchorLiveSummary.Text = $"{floorTxt}{encTxt}";

                RbArIn.IsEnabled = full.InMaze;
                if (full.InMaze) RbArIn.IsChecked = true;
                else RbArOut.IsChecked = true;
                BtnArFirstCfg.IsEnabled = full.InMaze && RbArIn.IsChecked == true;

                string scopeTip = full.InMaze ? $"从 {full.FieldNum}F 续推" : "自 51F 入场规划";
                SetArStatus(scopeTip, "muted");
            }
        }
        catch (Exception ex)
        {
            SetArStatus($"读档失败：{ex.Message}", "err");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnClearAnchors(object sender, RoutedEventArgs e)
    {
        TxtS18X.Text = TxtS18Y.Text = TxtS18Z.Text = TxtS18W.Text = TxtS18Idx.Text = "";
        TxtS14X.Text = TxtS14Y.Text = TxtS14Z.Text = TxtS14W.Text = TxtS14Idx.Text = "";
        _lastAnchor = null;
        _lastLiveSnapshot = null;
        _cachedWsPath = null;
        _cachedMazePath = null;
        _cachedHpPath = null;
        _lastLiveStamp = "";
        _pendingSnap = null;
        _tracker.AttachPlan(null, null, false, _clearTurns);
        TxtAnchorLiveSummary.Text = "锚点已清空";
        RefreshLiveHud();
    }

    private static bool TrySetClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    private void OnCopyAnchorState(object sender, RoutedEventArgs e)
    {
        string txt = $"s18=({TxtS18X.Text},{TxtS18Y.Text},{TxtS18Z.Text},{TxtS18W.Text}) idx={TxtS18Idx.Text} | s14=({TxtS14X.Text},{TxtS14Y.Text},{TxtS14Z.Text},{TxtS14W.Text}) idx={TxtS14Idx.Text}";
        bool copied = TrySetClipboard(txt);
        SetArStatus(copied ? "已复制校准状态" : "剪贴板正被占用，请重试", copied ? "ok" : "warn");
    }

    private (RngState State, int Idx)? TryReadS18FromUi()
    {
        if (uint.TryParse(TxtS18X.Text.Trim(), out uint x) &&
            uint.TryParse(TxtS18Y.Text.Trim(), out uint y) &&
            uint.TryParse(TxtS18Z.Text.Trim(), out uint z) &&
            uint.TryParse(TxtS18W.Text.Trim(), out uint w) &&
            int.TryParse(TxtS18Idx.Text.Trim(), out int idx))
        {
            return (new RngState(x, y, z, w), idx);
        }
        return null;
    }

    private (RngState State, int Idx)? TryReadS14FromUi()
    {
        if (uint.TryParse(TxtS14X.Text.Trim(), out uint x) &&
            uint.TryParse(TxtS14Y.Text.Trim(), out uint y) &&
            uint.TryParse(TxtS14Z.Text.Trim(), out uint z) &&
            uint.TryParse(TxtS14W.Text.Trim(), out uint w) &&
            int.TryParse(TxtS14Idx.Text.Trim(), out int idx))
        {
            return (new RngState(x, y, z, w), idx);
        }
        return null;
    }

    // ─── Tab 1: 全自动路线 ───
    private void OnArMultModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var pills = new[] { TgArM1, TgArM2, TgArM3, TgArM4, TgArM5 };
        if (RbArFixMult.IsChecked == true)
        {
            foreach (var p in pills)
                p.IsChecked = ReferenceEquals(p, TgArM5);
        }
        else if (RbArAutoMult.IsChecked == true)
        {
            if (pills.Count(p => p.IsChecked == true) <= 1)
                foreach (var p in pills) p.IsChecked = true;
        }
    }

    private void OnArMultPillClick(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || RbArFixMult.IsChecked != true || sender is not ToggleButton clicked) return;
        var pills = new[] { TgArM1, TgArM2, TgArM3, TgArM4, TgArM5 };
        foreach (var p in pills)
            p.IsChecked = ReferenceEquals(p, clicked);
    }

    private void OnArScopeChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        BtnArFirstCfg.IsEnabled = RbArIn.IsChecked == true;
    }

    private void OnArFirstSetupClick(object sender, RoutedEventArgs e)
    {
        var dlg = new FirstSegmentDialog(_arFirstM, _arFirstLen) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _arFirstM = dlg.FirstMult;
            _arFirstLen = dlg.FirstLen;
            BtnArFirstCfg.Content = _arFirstM.HasValue ? $"{_arFirstM}x/{_arFirstLen}场" : "首段";
        }
    }

    private HashSet<string> GetAllowedDropRarities()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (TgArDropR?.IsChecked == true) set.Add("R");
        if (TgArDropSr?.IsChecked == true) set.Add("SR");
        if (TgArDropSsr == null || TgArDropSsr.IsChecked == true) set.Add("SSR通用");
        if (TgArDropExcl == null || TgArDropExcl.IsChecked == true) set.Add("SSR专属");
        return set;
    }

    private void OnArDropRarityChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (_selectedArPlan != null)
            RenderArDrops();
        RefreshLiveHud();
    }

    private static List<int> GetSelectedMultipliers(params ToggleButton[] pills)
    {
        var list = new List<int>();
        for (int i = 0; i < pills.Length; i++)
            if (pills[i].IsChecked == true) list.Add(i + 1);
        return list;
    }

    private async void OnArRunClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!int.TryParse(TxtArN.Text.Trim(), out int targetN) || targetN <= 0)
        { SetArStatus("目标数量必须为 ≥ 1 的整数", "err"); return; }
        string fw = TxtArFilter.Text.Trim();
        if (!string.IsNullOrEmpty(fw) && RouteEngine.ParseQuotaItems(fw, targetN).Count == 0)
        { SetArStatus("筛选词格式无效，请检查输入", "err"); return; }
        if (!int.TryParse(TxtArBudget.Text.Trim(), out int budget) || budget <= 0)
        { SetArStatus("体力石上限必须为正整数", "err"); return; }
        if (!double.TryParse(TxtArPreNodes.Text.Trim(), out double preNodesWan) || preNodesWan < 0)
        { SetArStatus("预筛搜索数必须为 ≥ 0 的数字", "err"); return; }
        if (!double.TryParse(TxtArNodes.Text.Trim(), out double nodesWan) || nodesWan < 0)
        { SetArStatus("兜底精搜数必须为 ≥ 0 的数字", "err"); return; }
        int preNodeBudget = preNodesWan > 0 ? (int)Math.Clamp(preNodesWan * 10000.0, 1000.0, 500_000_000.0) : 0;
        int nodeBudget = nodesWan > 0 ? (int)Math.Clamp(nodesWan * 10000.0, 1000.0, 500_000_000.0) : 0;
        if (preNodeBudget == 0 && nodeBudget == 0)
        { SetArStatus("预筛搜索数与兜底精搜数不能同时为 0", "err"); return; }
        var mset = GetSelectedMultipliers(TgArM1, TgArM2, TgArM3, TgArM4, TgArM5);
        if (mset.Count == 0) { SetArStatus("请至少选择一个体力石倍率", "err"); return; }

        var ui18 = TryReadS18FromUi();
        var ui14 = TryReadS14FromUi();
        if (ui18 == null || ui14 == null) { SetArStatus("请先点击右上角「读档」", "err"); return; }

        bool inMaze = RbArIn.IsChecked == true && _lastAnchor is { InMaze: true };
        var ctx = new FullAnchor
        {
            S18 = new AnchorStream { State = ui18.Value.State, Idx = ui18.Value.Idx },
            S14 = new AnchorStream { State = ui14.Value.State, Idx = ui14.Value.Idx },
            FieldNum = inMaze ? _lastAnchor!.FieldNum : 0,
            MapId = inMaze ? _lastAnchor!.MapId : null,
            EncDist = inMaze ? _lastAnchor!.EncDist : null,
            NextEnc = inMaze ? _lastAnchor!.NextEnc : null,
        };
        int? fm = inMaze ? (_arFirstM ?? (_lastLiveSnapshot is { Rate: >= 1 and <= 5 } ? _lastLiveSnapshot.Rate : null)) : null;
        int? fl = inMaze ? _arFirstLen : null;
        int? fMaxCap = null;
        if (inMaze && !fl.HasValue && _lastLiveSnapshot != null)
        {
            int foughtCap = Math.Max(0, 20 - BossEnergyAdvisor.Fights(_lastLiveSnapshot.Anchor, _lastLiveSnapshot.Wins));
            fMaxCap = _lastLiveSnapshot.Energy >= 0
                ? Math.Min(foughtCap, BossEnergyAdvisor.VitalBattles(true, _lastLiveSnapshot.Energy, _lastLiveSnapshot.MinHpPermille, _clearTurns))
                : foughtCap;
        }

        _arPlanAnchorSnapshot = _lastLiveSnapshot;
        _arPlanStartedInMaze = inMaze;
        _arResult = null;
        _arPlanRows.Clear();
        DgArPlans.ItemsSource = _arPlanRows;
        ApplyArPlanSort();
        _selectedArPlan = null;
        _tracker.AttachPlan(null, null, false, _clearTurns);
        RefreshLiveHud();
        BtnArCopyPlan.Visibility = Visibility.Collapsed;
        PanelArGuide.Children.Clear();
        PanelArDrops.Children.Clear();
        TxtArPlansTitle.Text = "候选方案（0）";

        var activeFilterItems = GetActiveFilterItems();
        var pending = new ConcurrentQueue<AutoPlanRecord>();
        const int MaxDrainPerTick = 150;
        void DrainPending(bool drainAll)
        {
            if (pending.IsEmpty) return;
            bool detachForBulk = drainAll && pending.Count > 200;
            object? prevSelected = detachForBulk ? DgArPlans.SelectedItem : null;
            if (detachForBulk)
                DgArPlans.ItemsSource = null;

            int minChanged = int.MaxValue;
            int drained = 0;
            while ((drainAll || drained < MaxDrainPerTick) && pending.TryDequeue(out var pl))
            {
                drained++;
                int targets = CountPlanTargets(pl, activeFilterItems);
                var row = new ArPlanRow
                {
                    RouteSummary = FormatSegsSummary(pl.Segs),
                    Rounds = pl.Segs.Count,
                    Fields = pl.Fields,
                    Cost = pl.Cost,
                    TargetCount = targets,
                    Record = pl,
                };
                int pos = FindInsertPos(_arPlanRows, pl);
                _arPlanRows.Insert(pos, row);
                if (pos < minChanged) minChanged = pos;
            }

            if (minChanged < _arPlanRows.Count)
            {
                for (int i = minChanged; i < _arPlanRows.Count; i++)
                    _arPlanRows[i].Index = i + 1;
            }

            if (detachForBulk)
            {
                DgArPlans.ItemsSource = _arPlanRows;
                ApplyArPlanSort();
                if (prevSelected != null)
                    DgArPlans.SelectedItem = prevSelected;
            }

            TxtArPlansTitle.Text = $"候选方案（{_arPlanRows.Count}）";
            if (_arPlanRows.Count > 0)
            {
                BtnArExport.IsEnabled = true;
                if (DgArPlans.SelectedItem == null)
                    DgArPlans.SelectedIndex = 0;
            }
        }

        var streamTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        streamTimer.Tick += (_, _) => DrainPending(false);
        streamTimer.Start();

        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;
        var prog = new Progress<SearchProgress>(p =>
        {
            if (p.Phase == "phase1")
            {
                SetArStatus($"一阶段 1D 预筛 + 2D 校验中 · 已找到 {_arPlanRows.Count} 条…", "busy");
            }
            else if (p.Phase == "search")
            {
                string bestTxt = p.BestCost.HasValue ? $" · 当前最优 {p.BestCost} 体力石" : "";
                SetArStatus($"二阶段兜底 · {p.Pops / 10000.0:F1}万节点 · 已找到 {_arPlanRows.Count} 条{bestTxt}", "busy");
            }
        });

        SetBusy(true);
        SetArStatus("正在演算最优路线…", "busy");
        BtnArExport.IsEnabled = false;
        bool allowFinallyDrain = true;
        AppLogger.Info($"开始演算: targetN={targetN}, budget={budget}, fw='{fw}', pre={preNodeBudget}, fallback={nodeBudget}, inMaze={inMaze}, fm={fm}, fl={fl}, fMaxCap={fMaxCap}");
        try
        {
            var res = await Task.Run(() =>
                _engine.AutoRoutePlan(ctx, _data.Model, targetN, fw, budget, 20, mset, nodeBudget, 0, fm, fl, prog, ct, pl => pending.Enqueue(pl), preNodeBudget, null, fMaxCap));
            streamTimer.Stop();
            _arResult = res;

            if (!res.Ok)
            {
                allowFinallyDrain = false;
                while (pending.TryDequeue(out _)) { }
                if (res.Cancelled)
                {
                    AppLogger.Info("演算已取消");
                    SetArStatus("已取消演算", "warn");
                    return;
                }
                AppLogger.Warn($"未找到可行路线: {res.Msg}");
                _arPlanRows.Clear();
                _selectedArPlan = null;
                _tracker.AttachPlan(null, null, false, _clearTurns);
                RefreshLiveHud();
                BtnArCopyPlan.Visibility = Visibility.Collapsed;
                PanelArGuide.Children.Clear();
                PanelArDrops.Children.Clear();
                PanelArGuide.Children.Add(MakeAlertCard("未找到可行路线", $"{res.Msg}\n\n建议：调大「体力石上限」或「高级 → 搜索数」，或调整目标数量 / 筛选词。", "Warning"));
                SetArStatus("未找到可行路线", "err");
                return;
            }

            DrainPending(true);
            BtnArExport.IsEnabled = true;
            if (res.Cancelled)
            {
                SetArStatus($"已取消 · 已保留 {res.Plans.Count} 条 · 最优 {res.Cost} 体力石 / {res.Fields} 场", "warn");
                return;
            }
            string optTxt = res.Optimal ? "已搜完(最优)" : "预算内最优";
            AppLogger.Info($"演算完成: {optTxt}, plans={res.Plans.Count}, cost={res.Cost}, fields={res.Fields}, ms={res.ElapsedSeconds * 1000:F0}");
            SetArStatus($"{optTxt} · 共 {res.Plans.Count} 条 · {res.Cost} 体力石 / {res.Fields} 场 ({res.ElapsedSeconds * 1000:F0} ms)", "ok");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"演算异常: {ex}");
            SetArStatus($"演算异常：{ex.Message}", "err");
        }
        finally
        {
            streamTimer.Stop();
            if (allowFinallyDrain) DrainPending(true);
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
            MemoryTrimmer.TrimBackground();
        }
    }

    private static int FindInsertPos(ObservableCollection<ArPlanRow> rows, AutoPlanRecord pl)
    {
        int lo = 0, hi = rows.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            var cur = rows[mid].Record;
            int cmp = pl.Cost.CompareTo(cur.Cost);
            if (cmp == 0) cmp = pl.Fields.CompareTo(cur.Fields);
            if (cmp == 0) cmp = cur.EndIdx.CompareTo(pl.EndIdx);
            if (cmp < 0) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    private List<FilterItem> GetActiveFilterItems()
    {
        int defN = int.TryParse(TxtArN?.Text.Trim(), out int n) && n > 0 ? n : 1;
        var quotaItems = RouteEngine.ParseQuotaItems(TxtArFilter.Text.Trim(), defN);
        return quotaItems.Select(x => x.Item).ToList();
    }

    private int CountPlanTargets(AutoPlanRecord pl, List<FilterItem> filterItems)
    {
        int targets = 0;
        foreach (var h in pl.Hits)
        {
            if (filterItems.Count > 0)
            {
                if (_engine.DropFilterOk(h, filterItems)) targets++;
            }
            else
            {
                var (_, _, _, rk) = _engine.Resolve(h.Gv, h.Fv, _lang);
                if (rk == "SSR通用" || rk == "SSR专属") targets++;
            }
        }
        return targets;
    }

    private void PopulateArPlans(AutoRouteResult res)
    {
        _arPlanRows.Clear();
        var activeFilterItems = GetActiveFilterItems();
        for (int i = 0; i < res.Plans.Count; i++)
        {
            var pl = res.Plans[i];
            int targets = CountPlanTargets(pl, activeFilterItems);
            _arPlanRows.Add(new ArPlanRow
            {
                Index = i + 1,
                RouteSummary = FormatSegsSummary(pl.Segs),
                Rounds = pl.Segs.Count,
                Fields = pl.Fields,
                Cost = pl.Cost,
                TargetCount = targets,
                Record = pl,
            });
        }
        TxtArPlansTitle.Text = $"候选方案（{_arPlanRows.Count}）";
        DgArPlans.ItemsSource = _arPlanRows;
        ApplyArPlanSort();
        if (_arPlanRows.Count > 0) DgArPlans.SelectedIndex = 0;
    }

    private void OnArPlansSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        string prop = e.Column.SortMemberPath;
        if (string.IsNullOrWhiteSpace(prop)) return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        if (shift)
        {
            if (prop == _arSort1Prop)
                _arSort1Dir = FlipDir(_arSort1Dir);
            else if (prop == _arSort2Prop)
                _arSort2Dir = FlipDir(_arSort2Dir);
            else
            {
                _arSort2Prop = prop;
                _arSort2Dir = ListSortDirection.Ascending;
            }
        }
        else
        {
            if (prop == _arSort1Prop)
                _arSort1Dir = FlipDir(_arSort1Dir);
            else
            {
                _arSort2Prop = _arSort1Prop;
                _arSort2Dir = _arSort1Dir;
                _arSort1Prop = prop;
                _arSort1Dir = ListSortDirection.Ascending;
            }
        }

        ApplyArPlanSort();
    }

    private static ListSortDirection FlipDir(ListSortDirection d) =>
        d == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;

    private void ApplyArPlanSort()
    {
        var view = CollectionViewSource.GetDefaultView(_arPlanRows);
        if (view == null) return;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(_arSort1Prop, _arSort1Dir));
            if (!string.IsNullOrEmpty(_arSort2Prop) && _arSort2Prop != _arSort1Prop)
                view.SortDescriptions.Add(new SortDescription(_arSort2Prop, _arSort2Dir));
            if (_arSort1Prop != "Index" && _arSort2Prop != "Index")
                view.SortDescriptions.Add(new SortDescription("Index", ListSortDirection.Ascending));
        }
        foreach (var col in DgArPlans.Columns)
        {
            if (col.SortMemberPath == _arSort1Prop) col.SortDirection = _arSort1Dir;
            else if (col.SortMemberPath == _arSort2Prop) col.SortDirection = _arSort2Dir;
            else col.SortDirection = null;
        }
    }

    private static string FormatSegsSummary(List<SegSpec> segs) =>
        string.Join(" → ", segs.Select(s =>
            s.Q == -1 ? $"{s.P}退({s.M}x)" : (s.Q > 0 ? $"{s.P}+BOSS+{s.Q}({s.M}x)" : $"{s.P}+BOSS({s.M}x)")));

    private void OnArPlanSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DgArPlans.SelectedItem is ArPlanRow row)
        {
            _selectedArPlan = row.Record;
            BtnArCopyPlan.Visibility = Visibility.Visible;
            _autoPause.Reset();
            _tracker.AttachPlan(_selectedArPlan, _arPlanAnchorSnapshot ?? _lastLiveSnapshot, _arPlanStartedInMaze, _clearTurns);
            RenderSelectedArPlan();
            RefreshLiveHud();
        }
    }

    private void RenderSelectedArPlan()
    {
        RenderArGuide();
        RenderArDrops();
    }

    private void RenderArDrops()
    {
        PanelArDrops.Children.Clear();
        if (_selectedArPlan == null) return;
        var pl = _selectedArPlan;
        var fwItems = GetActiveFilterItems();
        var allowedRarities = GetAllowedDropRarities();

        var visibleHits = new List<(RawHit Hit, bool IsFw)>();
        foreach (var h in pl.Hits)
        {
            var (_, _, _, rk) = _engine.Resolve(h.Gv, h.Fv, _lang);
            bool isFw = fwItems.Count > 0 && _engine.DropFilterOk(h, fwItems);
            if (allowedRarities.Contains(rk))
                visibleHits.Add((h, isFw));
        }

        TxtArDropsTitle.Text = $"目标掉落（{visibleHits.Count}/{pl.Hits.Count}）";

        // Filter & Swallowed Alerts (Zero @idx)
        if (pl.FwOk.Count > 0)
        {
            var hitAll = pl.FwOk.All(x => x.Hit);
            string txt = string.Join("，", pl.FwOk.Select(x => $"{(x.Hit ? "✔" : "✘")} {StripIdxToken(x.Label)}"));
            PanelArDrops.Children.Add(MakeAlertCard(hitAll ? "筛选词全部命中" : "部分筛选词未命中", txt, hitAll ? "Success" : "Danger"));
        }
        if (pl.SwallowedPts.Count > 0)
        {
            string swn = string.Join("，", pl.SwallowedPts
                .Select(p => p.Lid.HasValue ? (_data.NameDisp(p.Lid, _lang) ?? p.NameJa) : "专属")
                .GroupBy(name => name)
                .OrderByDescending(g => g.Count())
                .Select(g => $"{g.Key} ×{g.Count()}"));
            PanelArDrops.Children.Add(MakeAlertCard($"互斥跳过 {pl.SwallowedPts.Count} 个候选点", swn, "Danger"));
        }

        if (visibleHits.Count == 0)
        {
            var emptyTb = new TextBlock { Text = pl.Hits.Count > 0 ? "当前稀有度筛选下无掉落（可切换右上角按钮查看其他稀有度）" : "本方案无掉落记录", FontSize = 11.5, Margin = new Thickness(2, 4, 2, 4), TextWrapping = TextWrapping.Wrap };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            PanelArDrops.Children.Add(emptyTb);
            return;
        }

        foreach (var (hit, isFw) in visibleHits)
            PanelArDrops.Children.Add(MakeDropCard(hit, isFw));
    }

    private void RenderArGuide()
    {
        PanelArGuide.Children.Clear();
        if (_selectedArPlan == null) return;
        var pl = _selectedArPlan;

        var (aEff, bEff) = EncounterBudget.RangeParams(_data.Model, ["Normal"]);
        int anchorFloor = _arResult?.AnchorFloor ?? (RbArIn.IsChecked == true && _lastAnchor is { InMaze: true } ? _lastAnchor.FieldNum : 0);
        var encAnchor = _arPlanAnchorSnapshot?.Anchor ?? _lastAnchor;
        double? enc0 = (anchorFloor > 0 && encAnchor is { NextEnc: double ne, EncDist: double ed }) ? Math.Max(0.0, ne - ed) : null;

        for (int i = 0; i < pl.Segs.Count; i++)
        {
            var sg = pl.Segs[i];
            var meta = i < pl.MapMeta.Count ? pl.MapMeta[i] : null;
            var card = new Border { Margin = new Thickness(0, 0, 0, 8) };
            card.SetResourceReference(StyleProperty, "SubCard");

            var sp = new StackPanel();

            FloorBattlePlan? prePlan = null;
            if (meta != null && meta.Floors.Count > 0)
            {
                var preFl = new List<FloorInfo>();
                foreach (var f in meta.Floors)
                {
                    if (f.Type == "Boss") break;
                    preFl.Add(f);
                }
                prePlan = _engine.ComputeFloorBattlePlan(preFl, sg.P, aEff, bEff, i == 0 ? enc0 : null);
            }

            string actionSummary = sg.Q == -1
                ? $"道中 {sg.P} 战 → 撤退"
                : (sg.Q > 0 ? $"道中 {sg.P} 战 → BOSS → 补 {sg.Q} 战" : $"道中 {sg.P} 战 → BOSS");

            bool isExitOnly = sg.Q == -1;
            var hdr = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            var tbRound = new TextBlock { Text = $"第 {i + 1} 轮", FontWeight = FontWeights.Bold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            tbRound.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            hdr.Children.Add(tbRound);
            hdr.Children.Add(MakePill($"{sg.M} 倍体力石", "AccentHover", "AccentSoft", "AccentSoftBorder"));

            var tbAct = new TextBlock { Text = actionSummary, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
            tbAct.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            hdr.Children.Add(tbAct);

            if (meta?.ExitFloor is int ef)
                hdr.Children.Add(MakePill($"{ef}F 撤退", "TextPrimary", "BgElevated", "BorderDefault"));
            if (isExitOnly)
                hdr.Children.Add(MakePill($"首领前共用掉落流 · 任意层打满 {sg.P} 战即撤", "SuccessText", "SuccessBg", "SuccessBorder"));
            else if (prePlan is { TopupN: > 0, TopupFloor: int tf })
            {
                var tfRow = prePlan.Rows.FirstOrDefault(r => r.Floor == tf);
                string tfTxt = tfRow != null
                    ? (tfRow.TargetLo == tfRow.TargetHi ? $"{tf}F 补到 {tfRow.TargetHi} 战" : $"{tf}F 补到 {tfRow.TargetLo}~{tfRow.TargetHi} 战")
                    : $"{tf}F 绕路补约 {prePlan.TopupN} 战";
                hdr.Children.Add(MakePill(tfTxt, "WarningText", "WarningBg", "WarningBorder"));
            }
            sp.Children.Add(hdr);

            if (meta != null && meta.Floors.Count > 0)
            {
                bool passedBoss = false;
                for (int fi = 0; fi < meta.Floors.Count; fi++)
                {
                    var fl = meta.Floors[fi];
                    var flRow = prePlan?.Rows.FirstOrDefault(r => r.Floor == fl.Floor);
                    bool isTopupFloor = !isExitOnly && prePlan is { TopupN: > 0 } && prePlan.TopupFloor == fl.Floor;
                    bool isPostTopupPause = !isExitOnly && !passedBoss && prePlan is { TopupN: > 0 } && !isTopupFloor && prePlan.DetourPauseFloors.Contains(fl.Floor);
                    bool isExitFloor = meta.ExitFloor == fl.Floor && fi == meta.Floors.Count - 1;

                    var rowBd = new Border
                    {
                        BorderThickness = new Thickness(0, fi == 0 ? 1 : 0, 0, 1),
                        Padding = new Thickness(6, 4.5, 6, 4.5),
                    };
                    rowBd.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
                    if (fl.IsFork)
                        rowBd.SetResourceReference(Border.BackgroundProperty, "MapForkBg");
                    else if (isTopupFloor || isPostTopupPause)
                        rowBd.SetResourceReference(Border.BackgroundProperty, "WarningBg");
                    else if (fl.Type == "Boss")
                        rowBd.SetResourceReference(Border.BackgroundProperty, "MapBossBg");

                    var frow = new Grid();
                    frow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                    frow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
                    frow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var fNum = new TextBlock { Text = $"{fl.Floor}F", FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    fNum.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    Grid.SetColumn(fNum, 0);
                    frow.Children.Add(fNum);

                    var (fgK, bgK) = GetMapTypeColors(fl.Type);
                    string shortType = GameData.MapTypeCn(fl.Type).Replace("图", "");
                    var pill = MakePill(shortType, fgK, bgK, "BorderSubtle");
                    pill.HorizontalAlignment = HorizontalAlignment.Left;
                    Grid.SetColumn(pill, 1);
                    frow.Children.Add(pill);

                    // Actionable-only instructions (zero JEE01_*, zero 绕路≈m, zero 明雷/暗雷/期望/累计 clutter)
                    var actions = new List<string>();
                    if (fl.IsFork)
                    {
                        var selCand = fl.SelIdx >= 0 && fl.SelIdx < fl.Candidates.Count ? fl.Candidates[fl.SelIdx] : null;
                        string? ev = selCand != null ? _data.FieldEventText(selCand.Type, fl.SelIdx, _lang) : null;
                        string forkTxt = $"分岔选第 {fl.SelIdx + 1} 项({GameData.MapTypeCn(selCand?.Type)})" + (!string.IsNullOrEmpty(ev) ? $"「{ev}」" : "");
                        actions.Add(forkTxt);
                    }

                    if (fl.Type == "Boss")
                    {
                        passedBoss = true;
                        actions.Add("休息点回 5 EN · 换战力卡打 BOSS");
                    }
                    else if (fl.Type == "MonsterHouse")
                    {
                        var (sOn, sTot) = _data.SymbolsOf(fl.Map);
                        actions.Add(sTot > 0 ? $"怪屋（无暗雷，最少 {sOn} 战 / 最多 {sTot} 战）" : "怪屋（无暗雷）");
                    }
                    else
                    {
                        var (cap, capKind) = _engine.FloorCap(fl);
                        if (cap.HasValue) actions.Add($"本层上限 {cap} 战({capKind})");
                        if (passedBoss && sg.Q > 0) actions.Add($"BOSS 后补足 {sg.Q} 战");
                    }

                    if (isTopupFloor && prePlan != null)
                    {
                        if (flRow != null)
                        {
                            string rng = flRow.TargetLo == flRow.TargetHi ? $"{flRow.TargetHi}" : $"{flRow.TargetLo}~{flRow.TargetHi}";
                            int est = flRow.ExpTopup > 0 ? flRow.ExpTopup : prePlan.TopupN;
                            actions.Add($"★ 本层补到 {rng} 战（预计补约 {est} 战）");
                        }
                        else
                        {
                            actions.Add($"★ 本层绕路补约 {prePlan.TopupN} 战（凑满 {sg.P} 战）");
                        }
                    }
                    else if (!isExitOnly && !passedBoss && prePlan is { TopupN: > 0, TopupFloor: int tf2 } && fl.Floor > tf2 && fl.Type != "Boss" && flRow != null)
                    {
                        string rng = flRow.TargetLo == flRow.TargetHi ? $"{flRow.TargetHi}" : $"{flRow.TargetLo}~{flRow.TargetHi}";
                        actions.Add(isPostTopupPause ? $"★ 本层补到 {rng} 战" : $"本层补到 {rng} 战");
                    }

                    if (isExitFloor)
                        actions.Add(fl.Type == "Boss" ? "打完撤退" : "打满后菜单撤退");

                    bool isPlainPass = actions.Count == 0;
                    string actionText = isPlainPass ? "正常推进" : string.Join(" · ", actions);

                    var noteTb = new TextBlock { Text = actionText, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                    string noteFg = fl.IsFork
                        ? "MapForkText"
                        : ((isTopupFloor || isPostTopupPause) ? "WarningText" : (fl.Type == "Boss" ? "MapBossText" : (isPlainPass ? "TextMuted" : "TextPrimary")));
                    noteTb.SetResourceReference(TextBlock.ForegroundProperty, noteFg);
                    Grid.SetColumn(noteTb, 2);
                    frow.Children.Add(noteTb);

                    rowBd.Child = frow;
                    sp.Children.Add(rowBd);
                }
            }

            card.Child = sp;
            PanelArGuide.Children.Add(card);
        }
    }

    private void OnArCopyPlanClick(object sender, RoutedEventArgs e)
    {
        if (_selectedArPlan == null) return;
        var sb = new StringBuilder();
        var pl = _selectedArPlan;
        var allowedRarities = GetAllowedDropRarities();
        sb.AppendLine($"方案：消耗 {pl.Cost} 体力石 / 共 {pl.Fields} 场");
        sb.AppendLine($"路线：{FormatSegsSummary(pl.Segs)}");
        foreach (var h in pl.Hits)
        {
            var (_, nm, _, rk) = _engine.Resolve(h.Gv, h.Fv, _lang);
            if (!allowedRarities.Contains(rk)) continue;
            string loc = h.Tag is "b" or "B" or "BOSS"
                ? $"第{h.SegIdx}轮·BOSS·编队第{h.Pos + 1}位"
                : (h.Tag is "q" or "N后" ? $"第{h.SegIdx}轮·BOSS后第{h.Battle}场·编队第{h.Pos + 1}位" : $"第{h.SegIdx}轮·小怪第{h.Battle}场·编队第{h.Pos + 1}位");
            sb.AppendLine($"  {loc} → {nm}[{rk}]");
        }
        bool copied = TrySetClipboard(sb.ToString());
        SetArStatus(copied ? "已复制路线到剪贴板" : "剪贴板正被占用，请重试", copied ? "ok" : "warn");
    }

    private void OnArExportClick(object sender, RoutedEventArgs e)
    {
        if (_arResult is not { Ok: true }) return;
        var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "auto_route.json", DefaultExt = ".json" };
        if (dlg.ShowDialog(this) == true)
        {
            string json = JsonSerializer.Serialize(_arResult, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dlg.FileName, json, Encoding.UTF8);
            SetArStatus("已导出 JSON", "ok");
        }
    }

    // ─── Tab 2: 词条查询 ───
    private void OnWqRarityChanged(object sender, RoutedEventArgs e) { if (_uiReady) RefreshWqAbilityList(); }
    private void OnWqFilterChanged(object sender, TextChangedEventArgs e) { if (_uiReady) RefreshWqAbilityList(); }

    private void RefreshWqAbilityList()
    {
        var allowed = new HashSet<string>();
        if (TgWqR.IsChecked == true) allowed.Add("R");
        if (TgWqSr.IsChecked == true) allowed.Add("SR");
        if (TgWqSsr.IsChecked == true) allowed.Add("SSR通用");
        if (TgWqExcl.IsChecked == true) allowed.Add("专属");

        string kw = TxtWqFilter.Text.Trim();
        var rows = new List<WqAbilityRow>();

        // 1. Consolidate ALL character exclusives into ONE single row pinned at Row 1
        if (allowed.Contains("专属"))
        {
            const string exclSearch = "专属|SSR专属|全角色|所有角色专属潜在特性|専用";
            if (string.IsNullOrEmpty(kw) || exclSearch.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                var exclRow = new WqAbilityRow
                {
                    Id = -1,
                    DisplayName = "专属",
                    SubName = "専用",
                    RankDisplay = "专属",
                    Effect = "合并所有角色专属潜在特性（按编队对应站位掉落）",
                    SearchKey = exclSearch,
                    IsSelected = _wqSelectedIds.Contains(-1),
                };
                exclRow.PropertyChanged += OnWqRowPropertyChanged;
                rows.Add(exclRow);
            }
        }

        // 2. Non-exclusive abilities ordered by SSR通用 -> SR -> R
        foreach (var ab in _data.Abilities.Values
            .Where(a => !a.IsUnique)
            .OrderBy(a => a.RankDisplay switch { "SSR通用" => 0, "SR" => 1, _ => 2 })
            .ThenBy(a => a.Id))
        {
            if (!allowed.Contains(ab.RankDisplay)) continue;
            string disp = _lang == "cn" && !string.IsNullOrEmpty(ab.NameCn) ? ab.NameCn : ab.NameJa;
            string sub = _lang == "cn" ? ab.NameJa : ab.NameCn;
            string eff = _lang == "cn" && !string.IsNullOrEmpty(ab.EffectCn) ? ab.EffectCn : ab.Effect;
            string sk = $"{ab.NameCn}|{ab.NameJa}|{ab.EffectCn}|{ab.Effect}";
            if (!string.IsNullOrEmpty(kw) && !sk.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
            var row = new WqAbilityRow
            {
                Id = ab.Id,
                DisplayName = disp,
                SubName = sub,
                RankDisplay = ab.RankDisplay,
                Effect = eff,
                SearchKey = sk,
                IsSelected = _wqSelectedIds.Contains(ab.Id),
            };
            row.PropertyChanged += OnWqRowPropertyChanged;
            rows.Add(row);
        }

        _wqRows = rows;
        DgWqAbilities.ItemsSource = rows;
        UpdateWqCount();
    }

    private void OnWqRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WqAbilityRow.IsSelected) || sender is not WqAbilityRow row) return;
        if (row.IsSelected) _wqSelectedIds.Add(row.Id);
        else _wqSelectedIds.Remove(row.Id);
        UpdateWqCount();
    }

    private List<string> ResolveSelectedWqWords()
    {
        var list = new List<string>(_wqSelectedIds.Count);
        if (_wqSelectedIds.Contains(-1)) list.Add("专属");
        foreach (int id in _wqSelectedIds)
        {
            if (id < 0) continue;
            if (_data.Abilities.TryGetValue(id, out var ab))
            {
                string disp = _lang == "cn" && !string.IsNullOrEmpty(ab.NameCn) ? ab.NameCn : ab.NameJa;
                if (!string.IsNullOrEmpty(disp)) list.Add(disp);
            }
        }
        return list;
    }

    private void OnWqAbilityRowClick(object sender, MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        // Let the CheckBox itself handle clicks directly on the checkbox
        if (FindVisualAncestor<CheckBox>(dep) != null) return;
        var rowContainer = FindVisualAncestor<DataGridRow>(dep);
        if (rowContainer?.Item is WqAbilityRow row)
        {
            row.IsSelected = !row.IsSelected;
            e.Handled = true;
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void UpdateWqCount() => TxtWqSelCount.Text = $"已选 {_wqSelectedIds.Count} 个";

    private void OnWqSelAllClick(object sender, RoutedEventArgs e)
    {
        foreach (var r in _wqRows) r.IsSelected = true;
        UpdateWqCount();
    }

    private void OnWqSelNoneClick(object sender, RoutedEventArgs e)
    {
        _wqSelectedIds.Clear();
        foreach (var r in _wqRows) r.IsSelected = false;
        UpdateWqCount();
    }

    private void OnWqViewChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        bool tl = RbWqTimeline.IsChecked == true;
        DgWqTimeline.Visibility = tl ? Visibility.Visible : Visibility.Collapsed;
        SvWqGrouped.Visibility = tl ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnWqRunClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var ui18 = TryReadS18FromUi();
        if (ui18 == null) { SetWqStatus("请先点击右上角「读档」", "err"); return; }
        var words = ResolveSelectedWqWords();
        if (words.Count == 0) { SetWqStatus("请先单击左侧词条勾选要查询的项", "warn"); return; }
        if (!int.TryParse(TxtWqCount.Text.Trim(), out int cnt) || cnt < 1) cnt = 1;

        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;
        SetBusy(true);
        SetWqStatus($"查询中（{words.Count} 个词条 × 后 {cnt} 次）…", "busy");
        try
        {
            var res = await Task.Run(() => _engine.WordQuery(ui18.Value.State, ui18.Value.Idx, words, 20000, cnt, ct));
            _wqResult = res;
            if (res.Cancelled) { SetWqStatus("已取消查询", "warn"); return; }
            if (!res.Ok) { SetWqStatus($"查询失败：{res.Msg}", "err"); return; }
            PopulateWqResults(res);
            BtnWqExport.IsEnabled = true;
            BtnWqSendFilter.IsEnabled = true;
        }
        catch (Exception ex) { SetWqStatus($"查询异常：{ex.Message}", "err"); }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private void PopulateWqResults(WordQueryResult res)
    {
        var flat = new List<WqTimelineRow>();
        foreach (var entry in res.Entries)
        {
            foreach (var h in entry.Hits)
            {
                var (_, _, _, rk) = _engine.Resolve(h.Gv, h.Fv, _lang);
                flat.Add(new WqTimelineRow
                {
                    AbilityName = entry.QueryWord,
                    RankDisplay = rk,
                    Jpos = h.Jpos,
                    DistDraws = h.DistDraws,
                    ApproxStamina = h.ApproxStamina,
                    RateHint = h.V < 100 ? "必中(1%)" : "仅BOSS(5%)",
                });
            }
        }
        flat.Sort((a, b) => a.Jpos.CompareTo(b.Jpos));
        for (int i = 0; i < flat.Count; i++)
        {
            var f = flat[i];
            flat[i] = new WqTimelineRow
            {
                Order = i + 1,
                AbilityName = f.AbilityName,
                RankDisplay = f.RankDisplay,
                Jpos = f.Jpos,
                DistDraws = f.DistDraws,
                ApproxStamina = f.ApproxStamina,
                RateHint = f.RateHint,
            };
        }
        DgWqTimeline.ItemsSource = flat;
        SetWqStatus($"共 {flat.Count} 处 · 每体力石约推进 {res.AvgNet:F0} 抽 ({res.ElapsedSeconds * 1000:F0} ms)", "muted");

        PanelWqGrouped.Children.Clear();
        foreach (var entry in res.Entries)
        {
            var card = new Border { Margin = new Thickness(0, 0, 0, 8) };
            card.SetResourceReference(StyleProperty, "SubCard");
            var sp = new StackPanel();
            var title = new TextBlock { Text = $"{entry.QueryWord}（{entry.Hits.Count} 处）", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AccentHover");
            sp.Children.Add(title);
            if (entry.Hits.Count == 0)
            {
                var none = new TextBlock { Text = "预测窗口内（20000 体力石）未出现", FontSize = 11.5 };
                none.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                sp.Children.Add(none);
            }
            else
            {
                for (int i = 0; i < entry.Hits.Count; i++)
                {
                    var h = entry.Hits[i];
                    var tb = new TextBlock
                    {
                        Text = $"{i + 1}) 距当前 {h.DistDraws} 抽 · ≈{h.ApproxStamina} 体力石 · {(h.V < 100 ? "小怪/BOSS皆可" : "仅BOSS")}",
                        FontFamily = (FontFamily)FindResource("MonoFont"),
                        FontSize = 11.5,
                        Margin = new Thickness(0, 1.5, 0, 1.5),
                    };
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    sp.Children.Add(tb);
                }
            }
            card.Child = sp;
            PanelWqGrouped.Children.Add(card);
        }
    }

    private void OnWqSendToFilter(object sender, RoutedEventArgs e)
    {
        var sel = DgWqTimeline.SelectedItems.Cast<WqTimelineRow>().Select(s => s.AbilityName).Distinct().ToList();
        if (sel.Count == 0 && _wqSelectedIds.Count > 0)
            sel = ResolveSelectedWqWords();
        if (sel.Count == 0) return;
        TxtArFilter.Text = string.Join(", ", sel);
        MainTabs.SelectedIndex = 0;
        SetArStatus($"已填入 {sel.Count} 个筛选词", "ok");
    }

    private static string CsvEscape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }

    private void OnWqExportClick(object sender, RoutedEventArgs e)
    {
        if (DgWqTimeline.ItemsSource is not List<WqTimelineRow> rows || rows.Count == 0) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "词条时序表.csv", DefaultExt = ".csv" };
        if (dlg.ShowDialog(this) == true)
        {
            var sb = new StringBuilder();
            sb.AppendLine("序号,潜在特性,稀有度,距当前抽数,预计体力石,判定率");
            foreach (var r in rows)
                sb.AppendLine($"{r.Order},{CsvEscape(r.AbilityName)},{CsvEscape(r.RankDisplay)},{r.DistDraws},{r.ApproxStamina},{CsvEscape(r.RateHint)}");
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetWqStatus($"已导出 {rows.Count} 条记录", "ok");
        }
    }

    // ─── Dynamic Theme-Safe UI Factories (Zero CornerRadius, Zero @idx) ───
    private static string StripIdxToken(string label)
    {
        int at = label.IndexOf('@');
        return at > 0 ? label[..at] : label;
    }

    private Border MakePill(string text, string fgKey, string bgKey, string bdKey)
    {
        var bd = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        bd.SetResourceReference(Border.BackgroundProperty, bgKey);
        bd.SetResourceReference(Border.BorderBrushProperty, bdKey);
        var tb = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        bd.Child = tb;
        return bd;
    }

    private Border MakeAlertCard(string title, string body, string kind)
    {
        string fgKey = kind switch { "Success" => "SuccessText", "Danger" => "DangerText", _ => "WarningText" };
        string bgKey = kind switch { "Success" => "SuccessBg", "Danger" => "DangerBg", _ => "WarningBg" };
        string bdKey = kind switch { "Success" => "SuccessBorder", "Danger" => "DangerBorder", _ => "WarningBorder" };
        var bd = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 6),
        };
        bd.SetResourceReference(Border.BackgroundProperty, bgKey);
        bd.SetResourceReference(Border.BorderBrushProperty, bdKey);
        var sp = new StackPanel();
        var t = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 11.5 };
        t.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        var b = new TextBlock { Text = body, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        b.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        sp.Children.Add(t);
        sp.Children.Add(b);
        bd.Child = sp;
        return bd;
    }

    private Border MakeDropCard(RawHit h, bool isFilterMatch)
    {
        var (lid, nm, _, rk) = _engine.Resolve(h.Gv, h.Fv, _lang);
        var (rFg, rBg, rBd) = rk switch
        {
            "SSR专属" => ("RarityExclText", "RarityExclBg", "RarityExclBorder"),
            "SSR通用" => ("RaritySsrText", "RaritySsrBg", "RaritySsrBorder"),
            "SR" => ("RaritySrText", "RaritySrBg", "RaritySrBorder"),
            _ => ("RarityRText", "RarityRBg", "RarityRBorder"),
        };
        string timing = h.Tag switch
        {
            "b" or "B" or "BOSS" => $"第{h.SegIdx}轮 · BOSS",
            "q" or "N后" => $"第{h.SegIdx}轮 · BOSS后第{h.Battle}场",
            _ => $"第{h.SegIdx}轮 · 小怪第{h.Battle}场",
        };
        string slotLabel = $"编队第 {h.Pos + 1} 位";
        string? effect = _data.EffectOf(lid, _lang);

        var bd = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 5),
        };
        bd.SetResourceReference(Border.BackgroundProperty, isFilterMatch ? "SuccessBg" : "BgSubtle");
        bd.SetResourceReference(Border.BorderBrushProperty, isFilterMatch ? "SuccessBorder" : "BorderSubtle");

        var root = new StackPanel();

        // Line 1: Rarity Pill + Ability Name + Slot Badge (Zero @idx)
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var pill = MakePill(rk, rFg, rBg, rBd);
        Grid.SetColumn(pill, 0);
        topGrid.Children.Add(pill);

        var namePanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var nmTb = new TextBlock { Text = nm, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        nmTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        namePanel.Children.Add(nmTb);
        if (isFilterMatch)
            namePanel.Children.Add(MakePill("命中", "SuccessText", "SuccessBg", "SuccessBorder"));
        Grid.SetColumn(namePanel, 1);
        topGrid.Children.Add(namePanel);

        var slotPill = MakePill(slotLabel, "AccentHover", "AccentSoft", "AccentSoftBorder");
        slotPill.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(slotPill, 2);
        topGrid.Children.Add(slotPill);

        root.Children.Add(topGrid);

        // Line 2: Timing + Effect
        var metaTb = new TextBlock { Text = timing, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
        metaTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        root.Children.Add(metaTb);

        if (!string.IsNullOrEmpty(effect))
        {
            var effTb = new TextBlock { Text = effect, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            effTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            root.Children.Add(effTb);
        }

        bd.Child = root;
        return bd;
    }

    private static (string FgKey, string BgKey) GetMapTypeColors(string type) => type switch
    {
        "Boss" => ("MapBossText", "MapBossBg"),
        "RareEnemy" or "Gold" => ("MapGoldText", "MapGoldBg"),
        "MonsterHouse" => ("MapMhText", "MapMhBg"),
        "Enchant" => ("MapEnchantText", "MapEnchantBg"),
        "Treasure" => ("MapTreasureText", "MapTreasureBg"),
        _ => ("TextSecondary", "BgChip"),
    };
}
