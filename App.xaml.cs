using System.Windows;

namespace DreamSpiral;

public partial class App : Application
{
    public static bool IsDark { get; private set; } = true;

    public static void ApplyTheme(bool dark)
    {
        IsDark = dark;
        var dicts = Current.Resources.MergedDictionaries;
        if (dicts.Count > 0)
        {
            string asm = typeof(App).Assembly.GetName().Name!;
            string path = dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";
            dicts[0] = new ResourceDictionary
            {
                Source = new Uri($"/{asm};component/{path}", UriKind.Relative),
            };
        }
    }
}
