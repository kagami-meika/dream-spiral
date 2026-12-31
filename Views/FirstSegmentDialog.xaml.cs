using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DreamSpiral.Views;

public partial class FirstSegmentDialog : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public int? FirstMult { get; private set; }
    public int? FirstLen { get; private set; }

    public FirstSegmentDialog(int? curMult, int? curLen)
    {
        InitializeComponent();
        FirstMult = curMult;
        FirstLen = curLen;
        if (curMult.HasValue) TxtMult.Text = curMult.Value.ToString();
        if (curLen.HasValue) TxtLen.Text = curLen.Value.ToString();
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

    private void OnClear(object sender, RoutedEventArgs e)
    {
        FirstMult = null;
        FirstLen = null;
        DialogResult = true;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        string sm = TxtMult.Text.Trim();
        string sl = TxtLen.Text.Trim();
        if (string.IsNullOrEmpty(sm) && string.IsNullOrEmpty(sl))
        {
            FirstMult = null;
            FirstLen = null;
            DialogResult = true;
            return;
        }
        if (!int.TryParse(sm, out int m) || m < 1 || m > 5)
        {
            MessageBox.Show(this, "体力倍率必须是 1~5 的整数。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(sl, out int len) || len < 1)
        {
            MessageBox.Show(this, "剩余总场数（含BOSS）必须是 ≥ 1 的整数。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        FirstMult = m;
        FirstLen = len;
        DialogResult = true;
    }
}
