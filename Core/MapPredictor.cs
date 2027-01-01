using System.IO;
using System.Text.Json;

namespace DreamSpiral.Core;

public sealed record FieldTypeDef(string Type, int DrawWeight, int? ForkLow, int? ForkHigh);

public sealed class AnchorStream
{
    public RngState State { get; init; }
    public int Idx { get; init; }
    public long? Seed { get; init; }
}

public sealed class FullAnchor
{
    public string Path { get; init; } = "";
    public string? Mtime { get; set; }
    public AnchorStream? S18 { get; set; }
    public AnchorStream? S14 { get; set; }
    public int FieldNum { get; set; }
    public int MasterFieldId { get; set; }
    public string? MapId { get; set; }
    public double? EncDist { get; set; }
    public double? NextEnc { get; set; }
    public (double X, double Z)? Pos { get; set; }
    public int? Rc { get; set; }
    public int? Sc { get; set; }
    public bool InMaze { get; set; }
    public string? CurLabel { get; set; }
    public string? CurArea { get; set; }
    public string? WsFile { get; set; }
    public string? WsMtime { get; set; }
    public int WsCands { get; set; }
    public int? WsScore { get; set; }
    public string? MazeFile { get; set; }
    public string? MazeMtime { get; set; }
    public int MazeCands { get; set; }
}

public sealed class FloorCandidate
{
    public string Type { get; init; } = "";
    public string Map { get; init; } = "";
    public int? V { get; init; }
    public double L { get; init; }
}

public sealed class FloorInfo
{
    public int Floor { get; init; }
    public string Type { get; init; } = "";
    public string Map { get; init; } = "";
    public bool IsFork { get; init; }
    public List<FloorCandidate> Candidates { get; init; } = [];
    public double L { get; init; }
    public int SelIdx { get; init; }
    public int NGates { get; init; }
    public bool IsEntry { get; init; }
    public int Consumed { get; init; }
    public List<string> Detail { get; init; } = [];
}

public sealed class SegmentChain
{
    public string Kind { get; init; } = "boss";
    public int P { get; init; }
    public int Q { get; init; }
    public List<FloorInfo> Floors { get; init; } = [];
    public int? ExitFloor { get; init; }
    public RngState S14 { get; init; }
    public int Idx14 { get; init; }
    public int Consumed { get; init; }
    public string? Infeasible { get; init; }
}

public sealed class FloorPredictResult
{
    public int Floor { get; init; }
    public string Type { get; init; } = "";
    public List<string> Candidates { get; init; } = [];
    public string MapSingle { get; init; } = "";
    public Dictionary<string, string>? MapsByCand { get; init; }
    public int? MapV { get; init; }
    public int SelIdx { get; init; }
    public int ConsumedHint { get; init; }
    public RngState S { get; init; }
    public int Idx { get; init; }
    public List<string> Detail { get; init; } = [];
}

public sealed class MapPredictor
{
    public const int ForkRateDefault = 1000;
    public const int BlockGroupBucket = 30;
    public const int AnchorScanLimit = 48;

    public static readonly FieldTypeDef[] FieldTypes =
    [
        new("Normal", 8600, 100, 100),
        new("Boss", 0, null, null),
        new("Treasure", 300, 100, 100),
        new("RareEnemy", 300, 100, 100),
        new("Enchant", 500, 200, 200),
        new("MonsterHouse", 300, null, 100),
    ];

    public static readonly Dictionary<string, string[]> Maps = new()
    {
        ["Normal"] = Enumerable.Range(1, 30).Select(i => $"JEE01_Normal_{i:D3}").ToArray(),
        ["Boss"] = ["JEE02_Boss_001"],
        ["Treasure"] = Enumerable.Range(1, 10).Select(i => $"JEE03_Treasure_{i:D3}").ToArray(),
        ["RareEnemy"] = Enumerable.Range(1, 5).Select(i => $"JEE04_Gold_{i:D3}").ToArray(),
        ["Enchant"] = Enumerable.Range(1, 5).Select(i => $"JEE05_Enchant_{i:D3}").ToArray(),
        ["MonsterHouse"] = Enumerable.Range(1, 5).Select(i => $"JEE06_Monster_{i:D3}").ToArray(),
    };

    private readonly GameData _data;

    private static readonly (string T, int W)[] DrawWeights =
    [
        ("Normal", 8600), ("Treasure", 300), ("RareEnemy", 300), ("Enchant", 500), ("MonsterHouse", 300),
    ];
    private static readonly (string T, int W)[] ForkLowWeights =
    [
        ("Normal", 100), ("Treasure", 100), ("RareEnemy", 100), ("Enchant", 200),
    ];
    private static readonly (string T, int W)[] ForkHighWeights =
    [
        ("Normal", 100), ("Treasure", 100), ("RareEnemy", 100), ("Enchant", 200), ("MonsterHouse", 100),
    ];
    private static readonly List<string> EmptyDetail = [];

    public MapPredictor(GameData data)
    {
        _data = data;
    }

    public static (string Type, int RawValue, RngState S, int Idx) DrawWeighted(RngState s, int idx, int floor, string key)
    {
        (string T, int W)[] pairs;
        int total;
        if (key == "draw")
        {
            pairs = DrawWeights;
            total = 10000;
        }
        else if (floor <= BlockGroupBucket)
        {
            pairs = ForkLowWeights;
            total = 500;
        }
        else
        {
            pairs = ForkHighWeights;
            total = 600;
        }
        idx += 1;
        s = s.Fwd();
        int v = RngState.Range(s.W, 1, total + 1);
        int acc = 0;
        for (int i = 0; i < pairs.Length; i++)
        {
            acc += pairs[i].W;
            if (v <= acc) return (pairs[i].T, v, s, idx);
        }
        return (pairs[^1].T, v, s, idx);
    }

    public static (string Label, int V, RngState S, int Idx) DrawMap(RngState s, int idx, string ftype)
    {
        string[] maps = Maps[ftype];
        idx += 1;
        s = s.Fwd();
        int v = RngState.Range(s.W, 0, maps.Length);
        return (maps[v], v, s, idx);
    }

    public static FloorPredictResult PredictEntry51(RngState s, int idx, bool includeDetail = true)
    {
        var (t1, v1, s1, idx1) = DrawWeighted(s, idx, 51, "draw");
        var (label, v, s2, idx2) = DrawMap(s1, idx1, t1);
        List<string> detail = includeDetail
            ? ["迷宫外→51F 入口: 无分岔判定, 字段抽×1 + 地图抽×1", $"字段抽 Range(14,1,10001)={v1} → {t1}", $"地图实例 Range(14,0,{Maps[t1].Length})={v} → {label}"]
            : EmptyDetail;
        return new FloorPredictResult
        {
            Floor = 51,
            Type = t1,
            Candidates = [t1],
            MapSingle = label,
            MapV = v,
            SelIdx = 0,
            ConsumedHint = 2,
            S = s2,
            Idx = idx2,
            Detail = detail,
        };
    }

    private int PickByDrawnMaps(List<string> candMaps, string policy, Dictionary<int, int>? bind, int floor)
    {
        if (bind != null)
        {
            int i = bind.GetValueOrDefault(floor, 0);
            return (i >= 0 && i < candMaps.Count) ? i : 0;
        }
        bool isMax = policy == "max";
        int bestIdx = 0;
        double bestVal = _data.WalkL(candMaps[0]);
        for (int i = 1; i < candMaps.Count; i++)
        {
            double val = _data.WalkL(candMaps[i]);
            if (isMax ? val > bestVal : val < bestVal)
            {
                bestVal = val;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    public FloorPredictResult PredictFloor(
        RngState s,
        int idx,
        int floor,
        int forkRate = ForkRateDefault,
        int? curFloor = null,
        string forkPolicy = "min",
        Dictionary<int, int>? forkBind = null,
        bool includeDetail = true)
    {
        int startIdx = idx;
        List<string> detail = includeDetail ? new List<string>(4) : EmptyDetail;
        bool isBoss = (floor % 5) == 0;
        bool fromBoss = curFloor.HasValue && curFloor.Value > 0 && (curFloor.Value % 5) == 0;

        if (isBoss)
        {
            var (label, v, s1, idx1) = DrawMap(s, idx, "Boss");
            if (includeDetail) detail.Add($"Boss层(组尾): 仅地图抽 Range(14,0,1)={v} → {label} (消耗×1)");
            return new FloorPredictResult
            {
                Floor = floor,
                Type = "Boss",
                Candidates = ["Boss"],
                MapSingle = label,
                MapV = v,
                SelIdx = 0,
                ConsumedHint = 1,
                S = s1,
                Idx = idx1,
                Detail = detail,
            };
        }

        bool fork = false;
        if (fromBoss)
        {
            if (includeDetail) detail.Add("从Boss层出发: 分岔判定跳过(组尾不判定) (消耗0)");
        }
        else
        {
            idx += 1;
            s = s.Fwd();
            int vf = RngState.Range10000(s.W);
            fork = vf < forkRate;
            if (includeDetail) detail.Add($"分岔判定 Range(14,0,10000)={vf} (阈值{forkRate}) → {(fork ? "分岔" : "普通")}");
        }

        var cands = new List<string>(2);
        int selIdx = 0;
        string t1 = "", t2 = "";

        if (fork)
        {
            int v1, v2;
            (t1, v1, s, idx) = DrawWeighted(s, idx, floor, "fork");
            (t2, v2, s, idx) = DrawWeighted(s, idx, floor, "fork");
            cands.Add(t1);
            cands.Add(t2);
            if (includeDetail) detail.Add($"两选 Range(14,1,Σfork+1): {v1}→{t1}, {v2}→{t2}");
            if (t1 == t2)
            {
                var (t3, v3, s3, idx3) = DrawWeighted(s, idx, floor, "fork");
                s = s3;
                idx = idx3;
                cands = [t1, t3];
                if (includeDetail) detail.Add($"撞车({t1}) 补抽: {v3}→{t3}");
            }
        }
        else
        {
            int v1;
            (t1, v1, s, idx) = DrawWeighted(s, idx, floor, "draw");
            cands.Add(t1);
            if (includeDetail) detail.Add($"字段抽 Range(14,1,10001)={v1} → {t1}");
        }

        string mapLabel;
        int mapV;
        Dictionary<string, string>? mapsByCand = null;
        if (cands.Count > 1)
        {
            idx += 1;
            s = s.Fwd();
            uint mapWord = s.W;
            var candMaps = new List<string>(cands.Count);
            var candVs = new List<int>(cands.Count);
            mapsByCand = new Dictionary<string, string>(cands.Count);
            foreach (string t in cands)
            {
                var arr = Maps[t];
                int v = RngState.Range(mapWord, 0, arr.Length);
                string mp = arr[v];
                candMaps.Add(mp);
                candVs.Add(v);
                mapsByCand[t] = mp;
            }
            selIdx = PickByDrawnMaps(candMaps, forkPolicy, forkBind, floor);
            string selType = cands[selIdx];
            mapLabel = candMaps[selIdx];
            mapV = candVs[selIdx];
            if (includeDetail)
            {
                detail.Add($"分岔选支(策略 {(forkBind != null ? "dict" : forkPolicy)}): 选项{selIdx + 1} {selType}");
                string joined = string.Join(" / ", Enumerable.Range(0, cands.Count).Select(i => $"{cands[i]}→{candMaps[i]}"));
                detail.Add($"地图实例 Range(14,0,{Maps[selType].Length})={mapV} (选定{selType} → {mapLabel}): {joined}");
            }
        }
        else
        {
            var (lbl, v, sEnd, idxEnd) = DrawMap(s, idx, cands[0]);
            s = sEnd;
            idx = idxEnd;
            mapLabel = lbl;
            mapV = v;
            if (includeDetail)
                detail.Add($"地图实例 Range(14,0,{Maps[cands[0]].Length})={mapV} → {mapLabel}");
        }

        int consumedHint = idx - startIdx;
        return new FloorPredictResult
        {
            Floor = floor,
            Type = cands.Count == 1 ? cands[0] : "FORK",
            Candidates = cands,
            MapSingle = mapLabel,
            MapsByCand = mapsByCand,
            MapV = mapV,
            SelIdx = selIdx,
            ConsumedHint = consumedHint,
            S = s,
            Idx = idx,
            Detail = detail,
        };
    }

    public SegmentChain AdvanceSegment(
        RngState s14,
        int idx14,
        int curFloor,
        string kind,
        int p,
        int q,
        EncounterModel? model = null,
        string forkPolicy = "min",
        string? curMap = null,
        bool includeDetail = true)
    {
        model ??= _data.Model;
        RngState s = s14;
        int idx = idx14;
        p = Math.Max(0, p);
        q = Math.Max(0, q);
        var floors = new List<FloorInfo>(8);
        string? infeasible = null;

        void Emit(int fl, int beforeIdx, FloorPredictResult r, bool isEntry = false)
        {
            List<FloorCandidate> cands;
            bool isFork;
            FloorCandidate sel;
            int si;

            if (r.Type == "FORK" || r.MapsByCand != null)
            {
                isFork = true;
                cands = new List<FloorCandidate>(r.Candidates.Count);
                foreach (string t in r.Candidates)
                {
                    string mp = r.MapsByCand != null && r.MapsByCand.TryGetValue(t, out var mapped) ? mapped : r.MapSingle;
                    cands.Add(new FloorCandidate
                    {
                        Type = t,
                        Map = mp,
                        V = r.MapV,
                        L = _data.WalkL(mp),
                    });
                }
                si = (r.SelIdx >= 0 && r.SelIdx < cands.Count) ? r.SelIdx : 0;
                sel = cands[si];
            }
            else
            {
                isFork = false;
                si = 0;
                sel = new FloorCandidate
                {
                    Type = r.Type,
                    Map = r.MapSingle,
                    V = r.MapV,
                    L = _data.WalkL(r.MapSingle),
                };
                cands = [sel];
            }

            floors.Add(new FloorInfo
            {
                Floor = fl,
                Type = sel.Type,
                Map = sel.Map,
                IsFork = isFork,
                Candidates = cands,
                L = sel.L,
                SelIdx = si,
                NGates = _data.WalkGates(sel.Map),
                IsEntry = isEntry,
                Consumed = r.Idx - beforeIdx,
                Detail = r.Detail,
            });
            s = r.S;
            idx = r.Idx;
        }

        if (kind == "exit_only")
        {
            int hardCap = curFloor <= 0 ? 54 : (((curFloor - 1) / 5) + 1) * 5 - 1;
            int? exitFloor = null;
            if (curFloor <= 0)
            {
                int fl = 51;
                int total = 0;
                while (true)
                {
                    int before = idx;
                    var r = fl == 51
                        ? PredictEntry51(s, idx, includeDetail)
                        : PredictFloor(s, idx, fl, ForkRateDefault, fl - 1, forkPolicy, null, includeDetail);
                    Emit(fl, before, r, isEntry: fl == 51);
                    int? sup = _data.FloorSupply(floors[^1].Type, floors[^1].Map, model);
                    if (sup is null) { exitFloor = fl; break; }
                    total += sup.Value;
                    if (total >= p) { exitFloor = fl; break; }
                    if (fl >= hardCap)
                    {
                        infeasible = $"P={p} 超出 51..{hardCap}F 供给上界(退出段不进 Boss 层)";
                        break;
                    }
                    fl += 1;
                }
            }
            else
            {
                if (string.IsNullOrEmpty(curMap))
                    return new SegmentChain { Kind = kind, P = p, Q = q, Floors = [], ExitFloor = null, S14 = s, Idx14 = idx, Consumed = 0, Infeasible = "迷宫内起点需 cur_map(当前地图 label)" };
                if (!_data.WalkData.TryGetValue(curMap, out var cmInfo))
                    return new SegmentChain { Kind = kind, P = p, Q = q, Floors = [], ExitFloor = null, S14 = s, Idx14 = idx, Consumed = 0, Infeasible = $"未知当前地图 {curMap}" };
                string tCur = cmInfo.Type;
                floors.Add(new FloorInfo
                {
                    Floor = curFloor,
                    Type = tCur,
                    Map = curMap,
                    IsFork = false,
                    Candidates = [new FloorCandidate { Type = tCur, Map = curMap, V = null, L = cmInfo.LMain }],
                    L = cmInfo.LMain,
                    NGates = cmInfo.NGates,
                    Consumed = 0,
                    Detail = includeDetail ? ["迷宫内当前层(已进入, 不重抽; L 按整层保守计)"] : EmptyDetail,
                });
                int fl = curFloor;
                int total = 0;
                int? sup0 = _data.FloorSupply(tCur, curMap, model);
                if (sup0 is null)
                {
                    exitFloor = fl;
                }
                else
                {
                    total += sup0.Value;
                    if (total >= p) exitFloor = fl;
                    while (exitFloor == null && fl < hardCap)
                    {
                        fl += 1;
                        int before = idx;
                        var r = PredictFloor(s, idx, fl, ForkRateDefault, fl - 1, forkPolicy, null, includeDetail);
                        Emit(fl, before, r);
                        int? sup = _data.FloorSupply(floors[^1].Type, floors[^1].Map, model);
                        if (sup is null) { exitFloor = fl; break; }
                        total += sup.Value;
                        if (total >= p) { exitFloor = fl; break; }
                    }
                    if (exitFloor == null)
                        infeasible = curFloor > hardCap
                            ? $"当前在 Boss 层({curFloor}F)，退出段不进 Boss 层"
                            : $"P={p} 超出 {curFloor}..{hardCap}F 供给上界(退出段不进 Boss 层)";
                }
            }

            return new SegmentChain
            {
                Kind = kind,
                P = p,
                Q = q,
                Floors = floors,
                ExitFloor = exitFloor,
                S14 = s,
                Idx14 = idx,
                Consumed = idx - idx14,
                Infeasible = infeasible,
            };
        }
        else
        {
            int start = curFloor > 0 ? curFloor : 0;
            int last;
            if (start == 0)
            {
                int before = idx;
                var r = PredictEntry51(s, idx, includeDetail);
                Emit(51, before, r, isEntry: true);
                last = 51;
            }
            else
            {
                if (string.IsNullOrEmpty(curMap))
                    return new SegmentChain { Kind = kind, P = p, Q = q, Floors = [], ExitFloor = null, S14 = s, Idx14 = idx, Consumed = 0, Infeasible = "迷宫内起点需 cur_map(当前地图 label)" };
                if (!_data.WalkData.TryGetValue(curMap, out var cmInfo))
                    return new SegmentChain { Kind = kind, P = p, Q = q, Floors = [], ExitFloor = null, S14 = s, Idx14 = idx, Consumed = 0, Infeasible = $"未知当前地图 {curMap}" };
                floors.Add(new FloorInfo
                {
                    Floor = start,
                    Type = cmInfo.Type,
                    Map = curMap,
                    IsFork = false,
                    Candidates = [new FloorCandidate { Type = cmInfo.Type, Map = curMap, V = null, L = cmInfo.LMain }],
                    L = cmInfo.LMain,
                    NGates = cmInfo.NGates,
                    Consumed = 0,
                    Detail = includeDetail ? ["迷宫内当前层(已进入, 不重抽; L 按整层保守计)"] : EmptyDetail,
                });
                last = start;
            }

            int bossFloor = (last % 5 == 0) ? last : ((last / 5) + 1) * 5;
            int preTotal = 0;
            bool preInf = false;
            foreach (var f in floors)
            {
                int? sup = _data.FloorSupply(f.Type, f.Map, model);
                if (sup is null) { preInf = true; break; }
                preTotal += sup.Value;
            }
            for (int fl = last + 1; fl < bossFloor; fl++)
            {
                int before = idx;
                var r = PredictFloor(s, idx, fl, ForkRateDefault, fl - 1, forkPolicy, null, includeDetail);
                Emit(fl, before, r);
                if (!preInf)
                {
                    int? sup = _data.FloorSupply(floors[^1].Type, floors[^1].Map, model);
                    if (sup is null) preInf = true;
                    else preTotal += sup.Value;
                }
            }
            if (!preInf && p > preTotal)
            {
                return new SegmentChain
                {
                    Kind = kind,
                    P = p,
                    Q = q,
                    Floors = floors,
                    ExitFloor = null,
                    S14 = s,
                    Idx14 = idx,
                    Consumed = idx - idx14,
                    Infeasible = $"P={p} 超出前置层 51..{bossFloor - 1}F 供给合计 {preTotal}",
                };
            }

            if (last != bossFloor)
            {
                int before = idx;
                var r = PredictFloor(s, idx, bossFloor, ForkRateDefault, bossFloor - 1, forkPolicy, null, includeDetail);
                Emit(bossFloor, before, r);
            }

            int? exitFloor = bossFloor;
            if (q > 0)
            {
                int acc = 0;
                int fl = bossFloor + 1;
                int hardCap = bossFloor + 4;
                while (fl <= hardCap)
                {
                    int before = idx;
                    var r = PredictFloor(s, idx, fl, ForkRateDefault, fl - 1, forkPolicy, null, includeDetail);
                    Emit(fl, before, r);
                    int? sup = _data.FloorSupply(floors[^1].Type, floors[^1].Map, model);
                    if (sup is null) { exitFloor = fl; break; }
                    acc += sup.Value;
                    exitFloor = fl;
                    if (acc >= q) break;
                    if (fl >= hardCap)
                    {
                        infeasible = $"Q={q} 超出后置层 {bossFloor + 1}..{hardCap}F 供给上界";
                        break;
                    }
                    fl += 1;
                }
            }

            return new SegmentChain
            {
                Kind = kind,
                P = p,
                Q = q,
                Floors = floors,
                ExitFloor = exitFloor,
                S14 = s,
                Idx14 = idx,
                Consumed = idx - idx14,
                Infeasible = infeasible,
            };
        }
    }

    public (List<FloorInfo> PostFloors, int? ExitFloor, RngState S14, int Idx14, string? Infeasible) AdvancePostBoss(
        RngState s14AfterBoss,
        int idx14AfterBoss,
        int bossFloor,
        int q,
        EncounterModel? model = null,
        string forkPolicy = "min",
        bool includeDetail = false)
    {
        model ??= _data.Model;
        RngState s = s14AfterBoss;
        int idx = idx14AfterBoss;
        q = Math.Max(0, q);
        if (q == 0)
            return ([], bossFloor, s, idx, null);

        var postFloors = new List<FloorInfo>(4);
        int acc = 0;
        int fl = bossFloor + 1;
        int hardCap = bossFloor + 4;
        int? exitFloor = bossFloor;
        string? infeasible = null;

        while (fl <= hardCap)
        {
            int before = idx;
            var r = PredictFloor(s, idx, fl, ForkRateDefault, fl - 1, forkPolicy, null, includeDetail);
            List<FloorCandidate> cands;
            bool isFork;
            FloorCandidate sel;
            int si;
            if (r.Type == "FORK" || r.MapsByCand != null)
            {
                isFork = true;
                cands = new List<FloorCandidate>(r.Candidates.Count);
                foreach (string t in r.Candidates)
                {
                    string mp = r.MapsByCand != null && r.MapsByCand.TryGetValue(t, out var mapped) ? mapped : r.MapSingle;
                    cands.Add(new FloorCandidate { Type = t, Map = mp, V = r.MapV, L = _data.WalkL(mp) });
                }
                si = (r.SelIdx >= 0 && r.SelIdx < cands.Count) ? r.SelIdx : 0;
                sel = cands[si];
            }
            else
            {
                isFork = false;
                si = 0;
                sel = new FloorCandidate { Type = r.Type, Map = r.MapSingle, V = r.MapV, L = _data.WalkL(r.MapSingle) };
                cands = [sel];
            }
            postFloors.Add(new FloorInfo
            {
                Floor = fl,
                Type = sel.Type,
                Map = sel.Map,
                IsFork = isFork,
                Candidates = cands,
                L = sel.L,
                SelIdx = si,
                NGates = _data.WalkGates(sel.Map),
                IsEntry = false,
                Consumed = r.Idx - before,
                Detail = r.Detail,
            });
            s = r.S;
            idx = r.Idx;

            int? sup = _data.FloorSupply(sel.Type, sel.Map, model);
            if (sup is null) { exitFloor = fl; break; }
            acc += sup.Value;
            exitFloor = fl;
            if (acc >= q) break;
            if (fl >= hardCap)
            {
                infeasible = $"Q={q} 超出后置层 {bossFloor + 1}..{hardCap}F 供给上界";
                break;
            }
            fl += 1;
        }
        return (postFloors, exitFloor, s, idx, infeasible);
    }

    private static int EntryScores(JsonElement d)
    {
        int s = 0;
        if (d.TryGetProperty("_currentFieldLabel", out var lbl) && lbl.ValueKind == JsonValueKind.String && (lbl.GetString() ?? "").StartsWith("JEE"))
            s += 1000;
        if (d.TryGetProperty("_depth", out var dep) && dep.ValueKind == JsonValueKind.Number && dep.GetDouble() > 0)
            s += 500;
        if (d.TryGetProperty("_resumeType", out var res) && res.ValueKind == JsonValueKind.Number && res.GetDouble() != 0)
            s += 100;
        if (d.TryGetProperty("_currentAreaName", out var are) && are.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(are.GetString()))
            s += 50;
        if (d.TryGetProperty("_encountDistance", out var enc) && enc.ValueKind == JsonValueKind.Number && enc.GetDouble() > 0)
            s += 30;
        if (d.TryGetProperty("_fieldNum", out var fn) && fn.ValueKind == JsonValueKind.Number && fn.GetDouble() > 0)
            s += 30;
        return s;
    }

    public FullAnchor? ReadFullAnchor(string? path = null)
    {
        string? p = string.IsNullOrWhiteSpace(path) ? SeedReader.LocateSeedFile() : path;
        if (p == null || !File.Exists(p)) return null;

        var anchor = new FullAnchor { Path = p };
        using (var doc = SeedReader.DecryptFile(p))
        {
            foreach (var (lt, isS18) in new[] { (18, true), (14, false) })
            {
                var stOpt = SeedReader.ExtractStream(doc.RootElement, lt);
                if (stOpt is JsonElement st)
                {
                    var stream = new AnchorStream
                    {
                        State = new RngState(ReadUInt(st, "_x"), ReadUInt(st, "_y"), ReadUInt(st, "_z"), ReadUInt(st, "_w")),
                        Idx = st.TryGetProperty("_index", out var ix) && ix.ValueKind == JsonValueKind.Number ? ix.GetInt32() : 0,
                        Seed = st.TryGetProperty("_seed", out var sd) && sd.ValueKind == JsonValueKind.Number ? sd.GetInt64() : null,
                    };
                    if (isS18) anchor.S18 = stream;
                    else anchor.S14 = stream;
                }
            }
        }

        try { anchor.Mtime = File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss"); } catch { anchor.Mtime = null; }

        var worldEntries = new List<(int Score, DateTime Mtime, JsonElement Obj, string FileName)>();
        var mazeEntries = new List<(int Score, DateTime Mtime, JsonElement Obj, string FileName)>();
        var docs = new List<JsonDocument>();

        void Walk(JsonElement o, DateTime fmtime, string fname, int depth = 0)
        {
            if (depth > 8) return;
            if (o.ValueKind == JsonValueKind.Object)
            {
                if (o.TryGetProperty("_encountDistance", out _) || o.TryGetProperty("_currentFieldLabel", out _))
                    worldEntries.Add((EntryScores(o), fmtime, o, fname));
                if (o.TryGetProperty("_fieldNum", out _))
                    mazeEntries.Add((EntryScores(o), fmtime, o, fname));
                foreach (var prop in o.EnumerateObject())
                    Walk(prop.Value, fmtime, fname, depth + 1);
            }
            else if (o.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var item in o.EnumerateArray())
                {
                    if (i++ >= 2000) break;
                    Walk(item, fmtime, fname, depth + 1);
                }
            }
        }

        try
        {
            string? dir = Path.GetDirectoryName(p);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                var cands = new List<(DateTime Mt, string Name, string Full)>();
                foreach (string fp in Directory.EnumerateFiles(dir))
                {
                    if (string.Equals(fp, p, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var fi = new FileInfo(fp);
                        if (fi.Length < 10) continue;
                        cands.Add((fi.LastWriteTime, fi.Name, fp));
                    }
                    catch { }
                }
                cands.Sort((a, b) => b.Mt.CompareTo(a.Mt));
                foreach (var (mt, name, full) in cands.Take(AnchorScanLimit))
                {
                    try
                    {
                        var d = SeedReader.DecryptFile(full);
                        docs.Add(d);
                        Walk(d.RootElement, mt, name);
                    }
                    catch { }
                }
            }

            if (worldEntries.Count > 0)
            {
                var ws = worldEntries.OrderByDescending(e => e.Score).ThenByDescending(e => e.Mtime).First();
                var w = ws.Obj;
                if (w.TryGetProperty("_encountDistance", out var ed) && ed.ValueKind == JsonValueKind.Number) anchor.EncDist = ed.GetDouble();
                if (w.TryGetProperty("_nextEncountDistance", out var ne) && ne.ValueKind == JsonValueKind.Number) anchor.NextEnc = ne.GetDouble();
                if (w.TryGetProperty("_positionX", out var px) && px.ValueKind == JsonValueKind.Number &&
                    w.TryGetProperty("_positionZ", out var pz) && pz.ValueKind == JsonValueKind.Number)
                {
                    anchor.Pos = (px.GetDouble(), pz.GetDouble());
                }
                if (w.TryGetProperty("_currentFieldLabel", out var cl) && cl.ValueKind == JsonValueKind.String) anchor.CurLabel = cl.GetString();
                if (w.TryGetProperty("_currentAreaName", out var ca) && ca.ValueKind == JsonValueKind.String) anchor.CurArea = ca.GetString();
                anchor.WsFile = ws.FileName;
                anchor.WsMtime = ws.Mtime.ToString("yyyy-MM-dd HH:mm:ss");
                anchor.WsCands = worldEntries.Count;
                anchor.WsScore = ws.Score;
            }

            if (mazeEntries.Count > 0)
            {
                var mz = mazeEntries.OrderByDescending(e => e.Score).ThenByDescending(e => e.Mtime).First();
                var m = mz.Obj;
                if (m.TryGetProperty("_fieldNum", out var fn) && fn.ValueKind == JsonValueKind.Number) anchor.FieldNum = fn.GetInt32();
                if (m.TryGetProperty("_masterExpeditionFieldId", out var mfi) && mfi.ValueKind == JsonValueKind.Number) anchor.MasterFieldId = mfi.GetInt32();
                if (m.TryGetProperty("_randomEncountCount", out var rc) && rc.ValueKind == JsonValueKind.Number) anchor.Rc = rc.GetInt32();
                if (m.TryGetProperty("_symbolEncountCount", out var sc) && sc.ValueKind == JsonValueKind.Number) anchor.Sc = sc.GetInt32();
                anchor.MazeFile = mz.FileName;
                anchor.MazeMtime = mz.Mtime.ToString("yyyy-MM-dd HH:mm:ss");
                anchor.MazeCands = mazeEntries.Count;
            }
        }
        finally
        {
            foreach (var d in docs) d.Dispose();
        }

        anchor.InMaze = anchor.FieldNum > 0;
        if (anchor.MasterFieldId != 0 && _data.MasterIdToLabel.TryGetValue(anchor.MasterFieldId, out var mid))
            anchor.MapId = mid;
        if (string.IsNullOrEmpty(anchor.MapId) && !string.IsNullOrEmpty(anchor.CurLabel) && anchor.CurLabel.StartsWith("JEE"))
            anchor.MapId = anchor.CurLabel;

        return anchor;
    }

    private static uint ReadUInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number) return 0;
        if (el.TryGetUInt32(out uint u)) return u;
        return unchecked((uint)el.GetInt64());
    }
}
