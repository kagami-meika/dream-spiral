using System.IO;
using System.Text;
using System.Text.Json;

namespace DreamSpiral.Core;

public sealed class StreamInfo
{
    public string Path { get; init; } = "";
    public string Mtime { get; init; } = "";
    public long? Seed { get; init; }
    public int Index { get; init; }
    public RngState State { get; init; }
    public Dictionary<int, int> Lots { get; init; } = new();
}

public static class SeedReader
{
    public const int FilenameMagic = 492;
    public static readonly int[] FileDataMagics = [235, 142];
    public static readonly byte[] SeedKey = Encoding.ASCII.GetBytes("888888muser_random888888");
    public const int DefaultLotteryType = 18;

    public static byte[] LcgEncrypt(byte[] data, int init)
    {
        byte last = 0;
        uint t = unchecked((uint)init);
        var res = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            res[i] = (byte)((t ^ last ^ data[i]) & 0xFF);
            last = res[i];
            t = unchecked(22695477u * t + 1u);
        }
        return res;
    }

    public static byte[] LcgDecrypt(byte[] data, int init)
    {
        byte last = 0;
        uint t = unchecked((uint)init);
        var res = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            res[i] = (byte)((t ^ last ^ data[i]) & 0xFF);
            last = data[i];
            t = unchecked(22695477u * t + 1u);
        }
        return res;
    }

    public static string SeedFileName()
    {
        return Convert.ToHexString(LcgEncrypt(SeedKey, FilenameMagic));
    }

    public static List<string> CandidatePaths()
    {
        string fn = SeedFileName();
        var cands = new List<string>();

        string? localApp = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string localLow = !string.IsNullOrEmpty(localApp)
            ? localApp + "Low"
            : Path.Combine(
                Environment.GetEnvironmentVariable("USERPROFILE")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow");

        string[] apps =
        [
            "bilibili/HeavenBurnsRed",
            "wfs/HeavenBurnsRed",
            "wfs/HeavenBurnsRed_CN",
            "wfs/HeavenBurnsRed_cn",
            "wfs/Heaven Burns Red",
            "wfs/HBR",
            "HeavenBurnsRed/HeavenBurnsRed",
        ];
        foreach (string app in apps)
            cands.Add(Path.Combine(localLow, app.Replace('/', Path.DirectorySeparatorChar), "_bcdb0_", fn));
        return cands;
    }

    public static string? LocateSeedFile(IEnumerable<string>? candidates = null)
    {
        foreach (string p in candidates ?? CandidatePaths())
        {
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static JsonDocument DecryptFile(string path)
    {
        byte[]? raw = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                raw = ms.ToArray();
                break;
            }
            catch (IOException)
            {
                if (attempt < 3) Thread.Sleep(200);
            }
        }
        if (raw == null)
            throw new IOException($"无法读取种子文件: {path}");
        if (raw.Length == 0)
            throw new InvalidDataException($"种子文件为空: {path}");

        int[] magics = [(byte)'[' ^ raw[0], .. FileDataMagics];
        foreach (int magic in magics)
        {
            try
            {
                byte[] dec = LcgDecrypt(raw, magic);
                return JsonDocument.Parse(dec);
            }
            catch
            {
                // try next magic
            }
        }
        throw new InvalidDataException($"全部 magic 解密失败, 文件可能损坏或版本不匹配: {path}");
    }

    public static JsonElement? ExtractStream(JsonElement root, int lotteryType)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        foreach (var it in root.EnumerateArray())
        {
            if (it.ValueKind == JsonValueKind.Object &&
                it.TryGetProperty("_lotteryType", out var lt) &&
                lt.ValueKind == JsonValueKind.Number &&
                lt.GetInt32() == lotteryType)
            {
                return it;
            }
        }
        return null;
    }

    public static StreamInfo? ReadStream(int lotteryType, string? path = null)
    {
        string? p = string.IsNullOrWhiteSpace(path) ? LocateSeedFile() : path;
        if (p == null || !File.Exists(p)) return null;

        using var doc = DecryptFile(p);
        return BuildStreamInfo(doc.RootElement, lotteryType, p, File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss"), ReadLots(doc.RootElement));
    }

    public static (StreamInfo? Info18, StreamInfo? Info14) ReadStreams(string? path = null)
    {
        string? p = string.IsNullOrWhiteSpace(path) ? LocateSeedFile() : path;
        if (p == null || !File.Exists(p)) return (null, null);

        using var doc = DecryptFile(p);
        string mtime = File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss");
        var lots = ReadLots(doc.RootElement);
        var i18 = BuildStreamInfo(doc.RootElement, 18, p, mtime, lots);
        var i14 = BuildStreamInfo(doc.RootElement, 14, p, mtime, lots);
        return (i18, i14);
    }

    private static Dictionary<int, int> ReadLots(JsonElement root)
    {
        var lots = new Dictionary<int, int>();
        if (root.ValueKind != JsonValueKind.Array) return lots;
        foreach (var it in root.EnumerateArray())
        {
            if (it.ValueKind != JsonValueKind.Object) continue;
            if (it.TryGetProperty("_lotteryType", out var ltEl) && ltEl.ValueKind == JsonValueKind.Number &&
                it.TryGetProperty("_index", out var ixEl) && ixEl.ValueKind == JsonValueKind.Number)
            {
                lots[ltEl.GetInt32()] = ixEl.GetInt32();
            }
        }
        return lots;
    }

    private static StreamInfo? BuildStreamInfo(JsonElement root, int lotteryType, string path, string mtime, Dictionary<int, int> lots)
    {
        var st = ExtractStream(root, lotteryType);
        if (st == null) return null;
        var el = st.Value;
        return new StreamInfo
        {
            Path = path,
            Mtime = mtime,
            Seed = el.TryGetProperty("_seed", out var sd) && sd.ValueKind == JsonValueKind.Number ? sd.GetInt64() : null,
            Index = el.TryGetProperty("_index", out var ix) && ix.ValueKind == JsonValueKind.Number ? ix.GetInt32() : 0,
            State = new RngState(
                ReadUInt(el, "_x"),
                ReadUInt(el, "_y"),
                ReadUInt(el, "_z"),
                ReadUInt(el, "_w")),
            Lots = lots,
        };
    }

    private static uint ReadUInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number) return 0;
        if (el.TryGetUInt32(out uint u)) return u;
        return unchecked((uint)el.GetInt64());
    }

    private static string? _lastLoggedSeedKey;

    public static string? SaveSeedLog(StreamInfo info18, StreamInfo? info14, string? appVersion = null)
    {
        try
        {
            string dedupKey = $"{info18.Path}|{info18.Mtime}|{info18.Index}|{info14?.Index}";
            if (string.Equals(_lastLoggedSeedKey, dedupKey, StringComparison.Ordinal))
                return null;

            if (string.IsNullOrWhiteSpace(appVersion))
            {
                var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                appVersion = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v0.3.8";
            }
            string logDir = Path.Combine(AppContext.BaseDirectory, "seeds_log");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "seed_history.jsonl");
            var rec = new Dictionary<string, object?>
            {
                ["ts"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["app"] = appVersion,
                ["path"] = info18.Path,
                ["mtime"] = info18.Mtime,
                ["seed"] = info18.Seed,
                ["state"] = new uint[] { info18.State.X, info18.State.Y, info18.State.Z, info18.State.W },
                ["idx"] = info18.Index,
                ["lots"] = info18.Lots,
            };
            if (info14 != null)
            {
                rec["s14"] = new Dictionary<string, object?>
                {
                    ["seed"] = info14.Seed,
                    ["state"] = new uint[] { info14.State.X, info14.State.Y, info14.State.Z, info14.State.W },
                    ["idx"] = info14.Index,
                };
            }
            string json = JsonSerializer.Serialize(rec);
            File.AppendAllText(logFile, json + Environment.NewLine, Encoding.UTF8);
            _lastLoggedSeedKey = dedupKey;
            return logFile;
        }
        catch
        {
            return null;
        }
    }
}
