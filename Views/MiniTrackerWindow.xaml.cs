using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using DreamSpiral.Core;

namespace DreamSpiral.Views;

public partial class MiniTrackerWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public event Action<int>? TurnsChanged;
    public event Action<int>? StepRoundRequested;

    private bool _syncingTurns;

    public MiniTrackerWindow()
    {
        InitializeComponent();
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 16;
        Top = wa.Top + 48;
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

    public void SetTurns(int turns)
    {
        _syncingTurns = true;
        try
        {
            int idx = Math.Clamp(turns, 1, 4) - 1;
            if (CmbTurns.SelectedIndex != idx)
                CmbTurns.SelectedIndex = idx;
        }
        finally
        {
            _syncingTurns = false;
        }
    }

    public void SetSyncStatus(string text, string severity = "muted")
    {
        TxtSyncState.Text = $" · {text}";
        string fgKey = severity switch
        {
            "ok" => "SuccessText",
            "warn" => "WarningText",
            "err" => "DangerText",
            _ => "TextMuted",
        };
        TxtSyncState.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
    }

    public void UpdateHud(LiveHudState hud)
    {
        TxtAnchorLine.Text = hud.AnchorLine;
        TxtVitalLine.Text = hud.VitalLine;
        TxtVitalLine.Visibility = string.IsNullOrWhiteSpace(hud.VitalLine) ? Visibility.Collapsed : Visibility.Visible;

        TxtRoundTitle.Text = hud.RoundTitle;
        TxtRemainingHeadline.Text = hud.RemainingHeadline;
        TxtRemainingHeadline.SetResourceReference(TextBlock.ForegroundProperty,
            hud.IsDrifted ? "DangerText" : (hud.PlanCompleted ? "SuccessText" : "Accent"));

        BtnPrevRound.IsEnabled = hud.HasPlan && hud.TotalRounds > 1 && hud.RoundIndex > 0;
        BtnNextRound.IsEnabled = hud.HasPlan && hud.TotalRounds > 1 && hud.RoundIndex + 1 < hud.TotalRounds;

        if (!string.IsNullOrWhiteSpace(hud.CurrentFloorAction))
        {
            TxtCurrentAction.Text = hud.CurrentFloorAction;
            TxtCurrentAction.Visibility = Visibility.Visible;
        }
        else
        {
            TxtCurrentAction.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(hud.NextFloorHint))
        {
            TxtNextHint.Text = hud.NextFloorHint;
            TxtNextHint.Visibility = Visibility.Visible;
        }
        else
        {
            TxtNextHint.Visibility = Visibility.Collapsed;
        }

        if (hud.NextDrop != null)
        {
            var d = hud.NextDrop;
            var (rFg, rBg, rBd) = d.RarityKey switch
            {
                "SSR专属" => ("RarityExclText", "RarityExclBg", "RarityExclBorder"),
                "SSR通用" => ("RaritySsrText", "RaritySsrBg", "RaritySsrBorder"),
                "SR" => ("RaritySrText", "RaritySrBg", "RaritySrBorder"),
                _ => ("RarityRText", "RarityRBg", "RarityRBorder"),
            };
            TxtDropRarity.Text = d.RarityKey;
            TxtDropRarity.SetResourceReference(TextBlock.ForegroundProperty, rFg);
            BadgeDropRarity.SetResourceReference(Border.BackgroundProperty, rBg);
            BadgeDropRarity.SetResourceReference(Border.BorderBrushProperty, rBd);
            TxtDropSlot.Text = d.SlotLabel;
            TxtDropName.Text = d.Name;
            TxtDropTiming.Text = d.Timing;
            TxtDropTiming.SetResourceReference(TextBlock.ForegroundProperty, d.IsImminent ? "WarningText" : "TextSecondary");
            BoxNextDrop.SetResourceReference(Border.BorderBrushProperty, d.IsImminent ? "WarningBorder" : "BorderDefault");
            BoxNextDrop.Visibility = Visibility.Visible;
        }
        else
        {
            BoxNextDrop.Visibility = Visibility.Collapsed;
        }

        if (hud.BossAdvice != null)
        {
            TxtBossHeadline.Text = hud.BossAdvice.Headline;
            TxtBossDetail.Text = hud.BossAdvice.Detail;
            ApplyBannerTheme(BoxBossTip, TxtBossHeadline, hud.BossAdvice.Severity);
            BoxBossTip.Visibility = Visibility.Visible;
        }
        else
        {
            BoxBossTip.Visibility = Visibility.Collapsed;
        }

        if (hud.Alert != null)
        {
            TxtAlert.Text = hud.Alert.Text;
            ApplyBannerTheme(BoxAlert, TxtAlert, hud.Alert.Severity);
            BoxAlert.Visibility = Visibility.Visible;
        }
        else
        {
            BoxAlert.Visibility = Visibility.Collapsed;
        }
    }

    private static void ApplyBannerTheme(Border box, TextBlock title, string severity)
    {
        var (bg, bd, fg) = severity switch
        {
            "err" => ("DangerBg", "DangerBorder", "DangerText"),
            "warn" => ("WarningBg", "WarningBorder", "WarningText"),
            "ok" => ("SuccessBg", "SuccessBorder", "SuccessText"),
            _ => ("AccentSoft", "AccentSoftBorder", "Accent"),
        };
        box.SetResourceReference(Border.BackgroundProperty, bg);
        box.SetResourceReference(Border.BorderBrushProperty, bd);
        title.SetResourceReference(TextBlock.ForegroundProperty, fg);
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnTurnsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTurns || CmbTurns.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int t))
            TurnsChanged?.Invoke(Math.Clamp(t, 1, 4));
    }

    private void OnPinChanged(object sender, RoutedEventArgs e) =>
        Topmost = BtnPin.IsChecked == true;

    private void OnPrevRoundClick(object sender, RoutedEventArgs e) =>
        StepRoundRequested?.Invoke(-1);

    private void OnNextRoundClick(object sender, RoutedEventArgs e) =>
        StepRoundRequested?.Invoke(1);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
