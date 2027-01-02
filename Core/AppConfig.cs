using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DreamSpiral.Core;

public enum AppLogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public sealed class AppSettings
{
    public bool PersistSettings { get; set; } = false;
    public string ThemeMode { get; set; } = "system"; // "system" | "dark" | "light"
    public string TermLanguage { get; set; } = "cn";  // "cn" | "ja"
    public string LogLevel { get; set; } = "WARN";    // "DEBUG" | "INFO" | "WARN" | "ERROR"
    public bool EnableExperimental { get; set; } = false;
    public bool ExpPauseBeforeSsr { get; set; } = true;
    public bool ExpPauseOnDetour { get; set; } = true;
    public bool ExpPauseOnExit { get; set; } = true;
}

public static class AppDataPaths
{
    public static string RootDir => Path.Combine(AppContext.BaseDirectory, ".dreamspiral");
    public static string ConfigFile => Path.Combine(RootDir, "config.json");
    public static string LogsDir => Path.Combine(RootDir, "logs");
    public static string SeedsLogDir => Path.Combine(RootDir, "seeds_log");

    public static void EnsureDirectories()
    {
        try
        {
            Directory.CreateDirectory(RootDir);
            Directory.CreateDirectory(LogsDir);
            Directory.CreateDirectory(SeedsLogDir);
        }
        catch
        {
            // ignore directory creation failures on read-only paths
        }
    }
}

public static class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = new();

    public static AppSettings Load()
    {
        AppDataPaths.EnsureDirectories();
        var defaults = new AppSettings();
        try
        {
            if (File.Exists(AppDataPaths.ConfigFile))
            {
                string json = File.ReadAllText(AppDataPaths.ConfigFile, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null && loaded.PersistSettings)
                {
                    loaded.ThemeMode = NormalizeTheme(loaded.ThemeMode);
                    loaded.TermLanguage = NormalizeLang(loaded.TermLanguage);
                    loaded.LogLevel = NormalizeLogLevel(loaded.LogLevel);
                    Current = loaded;
                    AppLogger.SetLevel(Current.LogLevel);
                    AppLogger.Info($"已加载持久化配置: theme={Current.ThemeMode}, lang={Current.TermLanguage}, log={Current.LogLevel}, exp={Current.EnableExperimental}");
                    return Current;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"读取配置失败，回退默认配置: {ex.Message}");
        }

        Current = defaults;
        AppLogger.SetLevel(Current.LogLevel);
        return Current;
    }

    public static void Save(AppSettings settings)
    {
        settings.ThemeMode = NormalizeTheme(settings.ThemeMode);
        settings.TermLanguage = NormalizeLang(settings.TermLanguage);
        settings.LogLevel = NormalizeLogLevel(settings.LogLevel);
        Current = settings;
        AppLogger.SetLevel(settings.LogLevel);

        try
        {
            AppDataPaths.EnsureDirectories();
            if (settings.PersistSettings)
            {
                string json = JsonSerializer.Serialize(settings, JsonOpts);
                File.WriteAllText(AppDataPaths.ConfigFile, json, Encoding.UTF8);
                AppLogger.Debug("配置已持久化写入 .dreamspiral/config.json");
            }
            else if (File.Exists(AppDataPaths.ConfigFile))
            {
                File.Delete(AppDataPaths.ConfigFile);
                AppLogger.Debug("已关闭持久化，移除 .dreamspiral/config.json");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"保存配置失败: {ex.Message}");
        }
    }

    public static bool ResolveIsDark(string themeMode)
    {
        return NormalizeTheme(themeMode) switch
        {
            "dark" => true,
            "light" => false,
            _ => IsWindowsDarkTheme(),
        };
    }

    public static bool IsWindowsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val == 0;
        }
        catch
        {
            // fallback to dark
        }
        return true;
    }

    private static string NormalizeTheme(string? v) => v?.Trim().ToLowerInvariant() switch
    {
        "dark" => "dark",
        "light" => "light",
        _ => "system",
    };

    private static string NormalizeLang(string? v) => v?.Trim().ToLowerInvariant() == "ja" ? "ja" : "cn";

    private static string NormalizeLogLevel(string? v) => v?.Trim().ToUpperInvariant() switch
    {
        "DEBUG" => "DEBUG",
        "INFO" => "INFO",
        "ERROR" => "ERROR",
        _ => "WARN",
    };
}

public static class AppLogger
{
    private static readonly object LockObj = new();
    private static AppLogLevel _minLevel = AppLogLevel.Warn;

    public static AppLogLevel MinLevel => _minLevel;

    public static void SetLevel(string? level)
    {
        _minLevel = level?.Trim().ToUpperInvariant() switch
        {
            "DEBUG" => AppLogLevel.Debug,
            "INFO" => AppLogLevel.Info,
            "ERROR" => AppLogLevel.Error,
            _ => AppLogLevel.Warn,
        };
    }

    public static void Debug(string msg) => Write(AppLogLevel.Debug, "DEBUG", msg);
    public static void Info(string msg) => Write(AppLogLevel.Info, "INFO", msg);
    public static void Warn(string msg) => Write(AppLogLevel.Warn, "WARN", msg);
    public static void Error(string msg) => Write(AppLogLevel.Error, "ERROR", msg);

    private static void Write(AppLogLevel level, string tag, string msg)
    {
        if (level < _minLevel) return;
        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{tag}] {msg}{Environment.NewLine}";
            lock (LockObj)
            {
                Directory.CreateDirectory(AppDataPaths.LogsDir);
                string file = Path.Combine(AppDataPaths.LogsDir, $"app_{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, line, Encoding.UTF8);
            }
        }
        catch
        {
            // never crash app due to logging
        }
    }
}
