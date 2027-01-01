using System.IO;
using System.Text.Json;

namespace DreamSpiral.Core;

public sealed class AbilityInfo
{
    public int Id { get; init; }
    public string NameJa { get; init; } = "";
    public string NameCn { get; init; } = "";
    public string Rank { get; init; } = "R";
    public int Pool { get; init; }
    public double BattleWeight { get; init; }
    public double ItemWeight { get; init; }
    public string? Chara { get; init; }
    public bool IsUnique { get; init; }
    public string Effect { get; init; } = "";
    public string EffectCn { get; init; } = "";

    public string RankDisplay => IsUnique ? "专属" : (Rank == "SSR" ? "SSR通用" : Rank);
}

public sealed class WalkMapInfo
{
    public string Label { get; init; } = "";
    public string Type { get; init; } = "";
    public double LMain { get; init; }
    public string LMainFrom { get; init; } = "main";
    public int NGates { get; init; }
    public int NSymbols { get; init; }
    public int NSymbolsOnPath { get; init; }
    public List<string> MainPath { get; init; } = [];
}

public sealed class FieldTypeText
{
    public string Type { get; init; } = "";
    public List<string> ForkEventTexts { get; init; } = [];
    public string? TransitionText { get; init; }
}

public sealed class EncounterModel
{
    public int Version { get; init; }
    public string Confidence { get; init; } = "placeholder";
    public string Source { get; init; } = "";
    public bool UniformRange { get; init; } = true;
    public Dictionary<string, (double A, double B)> Ranges { get; init; } = new();
    public Dictionary<string, int?> FloorMinSupply { get; init; } = new();
    public string MhExitRule { get; init; } = "reroll";
    public double OvershootPerGate { get; init; }
    public double OvershootEntry { get; init; }
    public double OvershootEntryLayer { get; init; }

    public static EncounterModel CreateDefaultPlaceholder() => new()
    {
        Version = 0,
        Confidence = "placeholder",
        Source = "default_placeholder",
        UniformRange = true,
        Ranges = new()
        {
            ["Normal"] = (100, 150),
            ["Enchant"] = (100, 150),
            ["Treasure"] = (100, 150),
            ["Gold"] = (100, 150),
        },
        FloorMinSupply = new()
        {
            ["Gold"] = 5,
            ["MonsterHouse"] = 3,
            ["Boss"] = 0,
        },
        MhExitRule = "reroll",
    };
}

public sealed class GameData
{
    public Dictionary<int, AbilityInfo> Abilities { get; } = new();
    public List<(int Id, double Weight)> GeneralWeights { get; } = [];
    public double GenTotal { get; private set; }
    public double OwnTotal { get; } = 2.5;
    public Dictionary<string, WalkMapInfo> WalkData { get; } = new();
    public Dictionary<string, List<double>> TypeLSpan { get; } = new();
    public Dictionary<int, string> MasterIdToLabel { get; } = new();
    public Dictionary<string, FieldTypeText> FieldTextCn { get; } = new();
    public Dictionary<string, FieldTypeText> FieldTextJa { get; } = new();
    public EncounterModel Model { get; private set; } = EncounterModel.CreateDefaultPlaceholder();
    public string DataDir { get; }
    public bool IsLoaded { get; private set; }
    public List<string> Warnings { get; } = [];

    public GameData(string? baseDir = null)
    {
        DataDir = Path.Combine(baseDir ?? AppContext.BaseDirectory, "data");
        Load();
    }

    private string? ResolveDataFile(string fileName)
    {
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
        string side = Path.Combine(exeDir, "data", fileName);
        if (File.Exists(side)) return side;
        string primary = Path.Combine(DataDir, fileName);
        if (File.Exists(primary)) return primary;
        return null;
    }

    private (string? Text, string Source) ReadDataText(string fileName)
    {
        string? path = ResolveDataFile(fileName);
        if (path != null) return (File.ReadAllText(path), path);
        using var stream = typeof(GameData).Assembly.GetManifestResourceStream($"data/{fileName}");
        if (stream == null) return (null, "");
        using var reader = new StreamReader(stream);
        return (reader.ReadToEnd(), $"embedded:data/{fileName}");
    }

    private void Load()
    {
        // 1. latent_ability_cn.json & latent_ability_effect_cn.json
        var cnMap = new Dictionary<string, string>();
        var (cnText, _) = ReadDataText("latent_ability_cn.json");
        if (cnText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(cnText);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        cnMap[prop.Name] = prop.Value.GetString() ?? "";
                }
            }
            catch (Exception ex) { Warnings.Add($"latent_ability_cn.json: {ex.Message}"); }
        }

        var effCnMap = new Dictionary<string, string>();
        var (effCnText, _) = ReadDataText("latent_ability_effect_cn.json");
        if (effCnText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(effCnText);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        effCnMap[prop.Name] = prop.Value.GetString() ?? "";
                }
            }
            catch (Exception ex) { Warnings.Add($"latent_ability_effect_cn.json: {ex.Message}"); }
        }

        // 2. latent_ability_map.json
        var (mapText, _) = ReadDataText("latent_ability_map.json");
        if (mapText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(mapText);
                double genTotal = 0.0;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    try
                    {
                        var el = prop.Value;
                        if (el.ValueKind != JsonValueKind.Object) continue;
                        int id = el.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : int.Parse(prop.Name);
                        string nameJa = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? $"id{id}" : $"id{id}";
                        string rank = el.TryGetProperty("rank", out var rEl) ? rEl.GetString() ?? "R" : "R";
                        int pool = el.TryGetProperty("pool", out var pEl) ? pEl.GetInt32() : 0;
                        double bw = el.TryGetProperty("battle_w", out var bwEl) ? bwEl.GetDouble() : 0;
                        double iw = el.TryGetProperty("item_w", out var iwEl) ? iwEl.GetDouble() : 0;
                        string? chara = el.TryGetProperty("chara", out var cEl) && cEl.ValueKind == JsonValueKind.String
                            ? cEl.GetString()?.Trim().TrimEnd('—', ' ')
                            : null;
                        bool unique = el.TryGetProperty("unique", out var uEl) && uEl.ValueKind == JsonValueKind.True;
                        string eff = el.TryGetProperty("effect", out var eEl) && eEl.ValueKind == JsonValueKind.String
                            ? eEl.GetString() ?? ""
                            : "";
                        string nameCn = cnMap.GetValueOrDefault(prop.Name, "");
                        string effCn = effCnMap.GetValueOrDefault(prop.Name, "");

                        Abilities[id] = new AbilityInfo
                        {
                            Id = id,
                            NameJa = nameJa,
                            NameCn = nameCn,
                            Rank = rank,
                            Pool = pool,
                            BattleWeight = bw,
                            ItemWeight = iw,
                            Chara = string.IsNullOrWhiteSpace(chara) ? null : chara,
                            IsUnique = unique,
                            Effect = eff,
                            EffectCn = effCn,
                        };

                        if (!unique)
                        {
                            GeneralWeights.Add((id, bw));
                            genTotal += bw;
                        }
                    }
                    catch (Exception ex)
                    {
                        Warnings.Add($"latent_ability_map.json[{prop.Name}]: {ex.Message}");
                    }
                }
                GeneralWeights.Sort((a, b) => a.Id.CompareTo(b.Id));
                GenTotal = genTotal;
            }
            catch (Exception ex) { Warnings.Add($"latent_ability_map.json: {ex.Message}"); }
        }
        else
        {
            Warnings.Add("缺少 data/latent_ability_map.json");
        }

        // 3. ee_walk_length.json
        var (walkText, _) = ReadDataText("ee_walk_length.json");
        if (walkText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(walkText);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var el = prop.Value;
                    string type = el.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
                    double lMain = el.TryGetProperty("L_main", out var lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetDouble() : 0.0;
                    string lFrom = el.TryGetProperty("L_main_from", out var lfEl) && lfEl.ValueKind == JsonValueKind.String ? lfEl.GetString() ?? "main" : "main";
                    var mp = new List<string>();
                    if (el.TryGetProperty("main_path", out var mpEl) && mpEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in mpEl.EnumerateArray())
                            if (item.GetString() is string s) mp.Add(s);
                    }
                    int nGates = el.TryGetProperty("n_gates", out var ngEl) && ngEl.ValueKind == JsonValueKind.Number
                        ? ngEl.GetInt32()
                        : Math.Max(0, mp.Count - 1);
                    int nSym = el.TryGetProperty("n_symbols", out var nsEl) && nsEl.ValueKind == JsonValueKind.Number ? nsEl.GetInt32() : 0;
                    int nSymPath = el.TryGetProperty("n_symbols_on_path", out var nspEl) && nspEl.ValueKind == JsonValueKind.Number ? nspEl.GetInt32() : 0;

                    WalkData[prop.Name] = new WalkMapInfo
                    {
                        Label = prop.Name,
                        Type = type,
                        LMain = lMain,
                        LMainFrom = lFrom,
                        NGates = nGates,
                        NSymbols = nSym,
                        NSymbolsOnPath = nSymPath,
                        MainPath = mp,
                    };

                    if (!string.IsNullOrEmpty(type))
                    {
                        if (!TypeLSpan.TryGetValue(type, out var list))
                        {
                            list = [];
                            TypeLSpan[type] = list;
                        }
                        list.Add(lMain);
                    }
                }
            }
            catch (Exception ex) { Warnings.Add($"ee_walk_length.json: {ex.Message}"); }
        }
        else
        {
            Warnings.Add("缺少 data/ee_walk_length.json");
        }

        // 4. expeditionMaps.json
        var (mapsText, _) = ReadDataText("expeditionMaps.json");
        if (mapsText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(mapsText);
                var items = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Items", out var itEl)
                    ? itEl
                    : doc.RootElement;
                if (items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in items.EnumerateArray())
                    {
                        if (el.TryGetProperty("id", out var idEl) && el.TryGetProperty("label", out var lbEl) && lbEl.ValueKind == JsonValueKind.String)
                            MasterIdToLabel[idEl.GetInt32()] = lbEl.GetString()!;
                    }
                }
            }
            catch (Exception ex) { Warnings.Add($"expeditionMaps.json: {ex.Message}"); }
        }

        // 5. expedition_field_type_cn.json
        var (ftCnText, _) = ReadDataText("expedition_field_type_cn.json");
        if (ftCnText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(ftCnText);
                foreach (var prop in doc.RootElement.EnumerateObject())
                    FieldTextCn[prop.Name] = ParseFieldTypeText(prop.Name, prop.Value);
            }
            catch (Exception ex) { Warnings.Add($"expedition_field_type_cn.json: {ex.Message}"); }
        }

        // 6. expeditionFieldTypes.json
        var (ftJaText, _) = ReadDataText("expeditionFieldTypes.json");
        if (ftJaText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(ftJaText);
                var items = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Items", out var itEl)
                    ? itEl
                    : doc.RootElement;
                if (items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in items.EnumerateArray())
                    {
                        string t = el.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
                        if (!string.IsNullOrEmpty(t))
                            FieldTextJa[t] = ParseFieldTypeText(t, el);
                    }
                }
            }
            catch (Exception ex) { Warnings.Add($"expeditionFieldTypes.json: {ex.Message}"); }
        }

        // 7. encounter_model.json
        var (modelText, modelSrc) = ReadDataText("encounter_model.json");
        if (modelText != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(modelText);
                var root = doc.RootElement;
                var ranges = new Dictionary<string, (double A, double B)>();
                bool uniform = true;
                if (root.TryGetProperty("range", out var rEl) && rEl.ValueKind == JsonValueKind.Object)
                {
                    if (rEl.TryGetProperty("_uniform", out var uEl))
                        uniform = uEl.ValueKind == JsonValueKind.True;
                    foreach (var p in rEl.EnumerateObject())
                    {
                        if (p.Name.StartsWith('_')) continue;
                        if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() >= 2)
                            ranges[p.Name] = (p.Value[0].GetDouble(), p.Value[1].GetDouble());
                    }
                }
                var sup = new Dictionary<string, int?>();
                if (root.TryGetProperty("floor_min_supply", out var sEl) && sEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in sEl.EnumerateObject())
                    {
                        if (p.Name.StartsWith('_')) continue;
                        sup[p.Name] = p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetInt32() : null;
                    }
                }
                double perGate = 0, entry = 0, entryLayer = 0;
                if (root.TryGetProperty("overshoot", out var oEl) && oEl.ValueKind == JsonValueKind.Object)
                {
                    if (oEl.TryGetProperty("per_gate", out var pg) && pg.ValueKind == JsonValueKind.Number) perGate = pg.GetDouble();
                    if (oEl.TryGetProperty("entry", out var en) && en.ValueKind == JsonValueKind.Number) entry = en.GetDouble();
                    if (oEl.TryGetProperty("entry_layer", out var enl) && enl.ValueKind == JsonValueKind.Number) entryLayer = enl.GetDouble();
                }
                Model = new EncounterModel
                {
                    Version = root.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.Number ? vEl.GetInt32() : 0,
                    Confidence = root.TryGetProperty("confidence", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? "placeholder" : "placeholder",
                    Source = modelSrc,
                    UniformRange = uniform,
                    Ranges = ranges,
                    FloorMinSupply = sup,
                    MhExitRule = root.TryGetProperty("mh_exit_rule", out var mEl) && mEl.ValueKind == JsonValueKind.String ? mEl.GetString() ?? "reroll" : "reroll",
                    OvershootPerGate = perGate,
                    OvershootEntry = entry,
                    OvershootEntryLayer = entryLayer,
                };
            }
            catch (Exception ex) { Warnings.Add($"encounter_model.json: {ex.Message}"); }
        }

        IsLoaded = Abilities.Count > 0 && WalkData.Count > 0;
    }

    private static FieldTypeText ParseFieldTypeText(string type, JsonElement el)
    {
        var texts = new List<string>();
        if (el.TryGetProperty("forkEventTexts", out var feEl) && feEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in feEl.EnumerateArray())
                texts.Add(it.ValueKind == JsonValueKind.String ? it.GetString() ?? "" : "");
        }
        string? tr = el.TryGetProperty("transitionText", out var trEl) && trEl.ValueKind == JsonValueKind.String
            ? trEl.GetString()
            : null;
        return new FieldTypeText { Type = type, ForkEventTexts = texts, TransitionText = tr };
    }

    public string? NameJp(int? lid) => lid is int id && Abilities.TryGetValue(id, out var info) ? info.NameJa : null;
    public string? NameCn(int? lid) => lid is int id && Abilities.TryGetValue(id, out var info) && !string.IsNullOrEmpty(info.NameCn) ? info.NameCn : null;
    public string? EffectOf(int? lid, string lang = "cn")
    {
        if (lid is not int id || !Abilities.TryGetValue(id, out var info)) return null;
        if (lang == "cn" && !string.IsNullOrEmpty(info.EffectCn)) return info.EffectCn;
        return !string.IsNullOrEmpty(info.Effect) ? info.Effect : null;
    }

    public string? NameDisp(int? lid, string lang)
    {
        if (lid is null) return null;
        if (lang == "cn")
            return NameCn(lid) ?? NameJp(lid);
        return NameJp(lid);
    }

    public List<string> NamesAll(int? lid)
    {
        var list = new List<string>(2);
        var jp = NameJp(lid);
        var cn = NameCn(lid);
        if (!string.IsNullOrEmpty(jp)) list.Add(jp);
        if (!string.IsNullOrEmpty(cn) && !list.Contains(cn)) list.Add(cn);
        return list;
    }

    public (double MinL, double MaxL) GetTypeLSpan(string type)
    {
        if (TypeLSpan.TryGetValue(type, out var list) && list.Count > 0)
            return (list.Min(), list.Max());
        return (0.0, 0.0);
    }

    public double WalkL(string label)
    {
        if (WalkData.TryGetValue(label, out var info)) return info.LMain;
        throw new KeyNotFoundException($"ee_walk_length 缺少地图 {label}");
    }

    public int WalkGates(string label) => WalkData.TryGetValue(label, out var info) ? info.NGates : 0;

    public (int OnPath, int Total) SymbolsOf(string? label)
    {
        if (label != null && WalkData.TryGetValue(label, out var info))
            return (info.NSymbolsOnPath, info.NSymbols);
        return (0, 0);
    }

    public string? FieldEventText(string? type, int? branchIdx, string lang)
    {
        if (string.IsNullOrEmpty(type)) return null;
        var tbl = lang == "cn" ? FieldTextCn : FieldTextJa;
        if (!tbl.TryGetValue(type, out var rec)) return null;
        if (branchIdx is null) return rec.TransitionText;
        int idx = branchIdx.Value;
        if (idx >= 0 && idx < rec.ForkEventTexts.Count) return rec.ForkEventTexts[idx];
        return null;
    }

    public static string NormType(string t) => t == "Gold" ? "RareEnemy" : t;

    public static string MapTypeCn(string? type) => type switch
    {
        "Normal" => "普通图",
        "Treasure" => "宝物图",
        "RareEnemy" => "金怪图",
        "Gold" => "金怪图",
        "Enchant" => "附魔图",
        "MonsterHouse" => "怪屋",
        "Boss" => "BOSS",
        _ => type ?? "?",
    };

    public string MapDisplay(string? label)
    {
        if (string.IsNullOrEmpty(label)) return "?";
        if (WalkData.TryGetValue(label, out var info))
            return $"{MapTypeCn(info.Type)} · {label}";
        return label.Replace('_', ' ');
    }

    public int? FloorSupply(string ftype, EncounterModel? model = null)
    {
        model ??= Model;
        string nt = NormType(ftype);
        if (model.FloorMinSupply.TryGetValue(nt, out var sup) && sup.HasValue)
            return sup.Value;
        if (nt == "RareEnemy" && model.FloorMinSupply.TryGetValue("Gold", out var gSup) && gSup.HasValue)
            return gSup.Value;
        return null;
    }

    public int? FloorSupply(string ftype, string? mapLabel, EncounterModel? model = null)
    {
        if (NormType(ftype) == "MonsterHouse")
            return (!string.IsNullOrEmpty(mapLabel) && WalkData.TryGetValue(mapLabel, out var wl)) ? wl.NSymbols : null;
        return FloorSupply(ftype, model);
    }
}
