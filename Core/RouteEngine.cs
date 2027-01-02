using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace DreamSpiral.Core;

public sealed record FilterItem(string Kind, string Word, int? PtIdx, string DisplayText);
public sealed record SegSpec(int P, int Q, int M);
public sealed record RawHit(int SegIdx, string Tag, int Battle, int Pos, int Jpos, int V, int Gv, int? Fv);
public sealed record CandidatePoint(int Jpos, int V, int Gv, string NameJa, int? Lid, bool IsSsr);
public sealed record SwallowedPoint(int Jpos, string NameJa, int? Lid);

public sealed record SearchProgress(string Phase, int Pops, int? BestCost, int? BestEndIdx, int Got = 0, int FmkCount = 0, int FwCount = 0);

public sealed class SegmentMapMeta
{
    public string Kind { get; init; } = "boss";
    public int P { get; init; }
    public int Q { get; init; }
    public int M { get; init; }
    public int? ExitFloor { get; init; }
    public int PMin { get; init; }
    public int PFree { get; init; }
    public int? PMinQ { get; init; }
    public int? PFreeQ { get; init; }
    public double Detour { get; init; }
    public int SSym { get; init; }
    public int SSymPre { get; init; }
    public int SSymPost { get; init; }
    public Dictionary<int, int> ForkChoices { get; init; } = new();
    public List<FloorInfo> Floors { get; init; } = [];
}

public sealed class AutoPlanRecord
{
    public int Cost { get; init; }
    public int Fields { get; init; }
    public List<SegSpec> Segs { get; init; } = [];
    public int EndIdx { get; init; }
    public List<RawHit> Hits { get; init; } = [];
    public List<SegmentMapMeta> MapMeta { get; init; } = [];
    public bool Swallowed { get; init; }
    public List<SwallowedPoint> SwallowedPts { get; init; } = [];
    public int Fmatch { get; init; }
    public List<(string Label, bool Hit)> FwOk { get; init; } = [];
    public int? NextX { get; init; }
    public (int P, int M)? NextP { get; init; }
}

public sealed class AutoRouteResult
{
    public bool Ok { get; init; }
    public string? Msg { get; init; }
    public int Cost { get; init; }
    public int Fields { get; init; }
    public List<SegSpec> Segs { get; init; } = [];
    public int EndIdx { get; init; }
    public List<RawHit> Hits { get; init; } = [];
    public List<SegmentMapMeta> MapMeta { get; init; } = [];
    public List<AutoPlanRecord> Plans { get; init; } = [];
    public bool Optimal { get; init; }
    public int Pops { get; init; }
    public string ModelConfidence { get; init; } = "placeholder";
    public bool Gated { get; init; }
    public int AnchorIdx18 { get; init; }
    public int AnchorIdx14 { get; init; }
    public int AnchorFloor { get; init; }
    public string? AnchorMap { get; init; }
    public double ElapsedSeconds { get; init; }
    public bool Cancelled { get; init; }
}

public sealed class TreePathRecord
{
    public RngState S { get; init; }
    public int Idx { get; init; }
    public List<int> Route { get; init; } = [];
    public List<RawHit> Hits { get; init; } = [];
    public List<RawHit> BossHits { get; init; } = [];
    public int SsrCount { get; init; }
    public int SrCount { get; init; }
    public int RCount { get; init; }
    public int TotalDrops => SsrCount + SrCount + RCount;
    public int KthSsrBattle { get; init; }
}

public sealed class TreeSearchResult
{
    public bool Ok { get; init; }
    public string? Msg { get; init; }
    public List<TreePathRecord> Paths { get; init; } = [];
    public int Mult { get; init; }
    public List<int> YArr { get; init; } = [];
    public int AnchorIdx { get; init; }
    public double ElapsedSeconds { get; init; }
    public bool Cancelled { get; init; }
}

public sealed record WordHitPoint(int Jpos, int V, int Gv, int? Fv, int DistDraws, int ApproxStamina);

public sealed class WordQueryEntry
{
    public string QueryWord { get; init; } = "";
    public List<int> Lids { get; init; } = [];
    public List<WordHitPoint> Hits { get; init; } = [];
    public double AvgNet { get; init; }
}

public sealed class WordQueryResult
{
    public bool Ok { get; init; }
    public string? Msg { get; init; }
    public int AnchorIdx { get; init; }
    public double AvgNet { get; init; }
    public int Sample { get; init; }
    public List<WordQueryEntry> Entries { get; init; } = [];
    public double ElapsedSeconds { get; init; }
    public bool Cancelled { get; init; }
}

public sealed record FloorBattleRow(
    int Floor, string Map, string Type,
    int KLo, int KExp, int KHi,
    int PreLo, int PreExp, int PreHi,
    int CumLo, int CumExp, int CumHi,
    int TargetLo, int TargetHi, int ExpTopup);

public sealed record FloorBattlePlan(
    List<FloorBattleRow> Rows,
    int CLo, int CExp, int CHi,
    int? TopupFloor, int TopupN,
    HashSet<int> DetourPauseFloors);

public sealed class RouteEngine
{
    public const int ExclLid = -1;
    private static readonly string[] DarkTypesArr = ["Normal", "Treasure", "RareEnemy", "Enchant"];

    private readonly GameData _data;
    private readonly MapPredictor _mp;
    private readonly EncounterBudget _eb;
    private readonly int _ownThreshold;

    public RouteEngine(GameData data)
    {
        _data = data;
        _mp = new MapPredictor(data);
        _eb = new EncounterBudget(data);
        double gen = _data.GenTotal;
        double own = _data.OwnTotal;
        int thr = 10001;
        for (int g = 0; g <= 10000; g++)
        {
            if ((g / 10000.0) * (gen + own) >= gen) { thr = g; break; }
        }
        _ownThreshold = thr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsOwn(int gv) => gv >= _ownThreshold;

    public static int FamRange(int gv) => gv >= 9500.0 ? 32 : 23;

    public (int? Lid, string Name, string Rank, string Rk2) Resolve(int gv, int? fv, string lang)
    {
        if (fv is null)
            return (null, "专属", "SSR专属", "SSR专属");
        int? lid;
        string rank;
        if (gv < 8800.0)
        {
            lid = 331000000 + fv.Value + 1;
            rank = "R";
        }
        else if (gv < 9500.0)
        {
            lid = 331000100 + fv.Value + 1;
            rank = "SR";
        }
        else if (gv < _ownThreshold)
        {
            lid = 331000200 + fv.Value + 1;
            rank = "SSR通用";
        }
        else
        {
            lid = null;
            rank = "SSR专属";
        }

        if (lid is int id && _data.Abilities.TryGetValue(id, out var info))
        {
            string disp = _data.NameDisp(id, lang) ?? info.NameJa;
            return (info.Id, disp, info.Rank, rank);
        }
        if (rank == "SSR专属")
            return (lid, "专属", rank, rank);
        return (lid, $"id{lid ?? 0}", rank, rank);
    }

    public static List<FilterItem> ParseFilterItems(string? filterWords)
    {
        var items = new List<FilterItem>();
        if (string.IsNullOrWhiteSpace(filterWords)) return items;
        var raw = filterWords.Replace('，', ',').Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in raw)
        {
            string it = part.Trim();
            if (string.IsNullOrEmpty(it)) continue;
            int at = it.LastIndexOf('@');
            if (at >= 0)
            {
                string word = it[..at].Trim();
                string ptS = it[(at + 1)..].Trim();
                if (IsIntString(ptS) && int.TryParse(ptS, out int pt))
                {
                    string kind = string.IsNullOrEmpty(word) ? "pt" : "both";
                    string disp = kind == "both" ? $"{word}@{pt}" : pt.ToString();
                    items.Add(new FilterItem(kind, word, pt, disp));
                    continue;
                }
            }
            if (IsIntString(it) && int.TryParse(it, out int onlyPt))
            {
                items.Add(new FilterItem("pt", "", onlyPt, onlyPt.ToString()));
                continue;
            }
            items.Add(new FilterItem("name", it, null, it));
        }
        return items;
    }

    public static List<(FilterItem Item, int Req)> ParseQuotaItems(string? quotaSpec, int defaultCount = 1)
    {
        var result = new List<(FilterItem, int)>();
        if (string.IsNullOrWhiteSpace(quotaSpec)) return result;
        int defReq = Math.Clamp(defaultCount, 1, 15);
        var parts = quotaSpec.Replace('，', ',').Replace('；', ';').Split([',', ';'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in parts)
        {
            if (result.Count >= 16) break;
            string s = raw.Trim();
            if (string.IsNullOrEmpty(s)) continue;
            string wordPart = s;
            int req = defReq;
            int sep = s.LastIndexOfAny([':', '：', '=', '*', '×']);
            if (sep > 0 && sep < s.Length - 1)
            {
                string rhs = s[(sep + 1)..].Trim();
                if (int.TryParse(rhs, out int parsed) && parsed > 0)
                {
                    wordPart = s[..sep].Trim();
                    req = Math.Clamp(parsed, 1, 15);
                }
            }
            var parsedItems = ParseFilterItems(wordPart);
            if (parsedItems.Count > 0)
                result.Add((parsedItems[0], req));
        }
        return result;
    }

    private static ulong PackQuotaTarget(int[] reqs)
    {
        ulong t = 0;
        for (int k = 0; k < reqs.Length; k++)
            t |= ((ulong)(reqs[k] & 0xF)) << (k * 4);
        return t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong AddQuotaMask(ulong cur, int mk, int[] reqs)
    {
        int m = mk;
        while (m != 0)
        {
            int k = System.Numerics.BitOperations.TrailingZeroCount(m);
            m &= m - 1;
            int shift = k * 4;
            int c = (int)((cur >> shift) & 0xFUL);
            if (c < reqs[k])
                cur += 1UL << shift;
        }
        return cur;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MergeQuota(ulong a, ulong b, int[] reqs)
    {
        ulong res = 0;
        for (int k = 0; k < reqs.Length; k++)
        {
            int shift = k * 4;
            int sum = (int)((a >> shift) & 0xFUL) + (int)((b >> shift) & 0xFUL);
            if (sum > reqs[k]) sum = reqs[k];
            res |= ((ulong)sum) << shift;
        }
        return res;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool QuotaDominates(ulong a, ulong b, int qCount)
    {
        for (int k = 0; k < qCount; k++)
        {
            int shift = k * 4;
            if (((a >> shift) & 0xFUL) < ((b >> shift) & 0xFUL)) return false;
        }
        return true;
    }

    private static bool IsIntString(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        string t = s.TrimStart('-');
        return t.Length > 0 && t.All(char.IsDigit);
    }

    public bool DropFilterOk(RawHit hit, List<FilterItem> items)
    {
        if (items.Count == 0) return true;
        var (lid, _, _, _) = Resolve(hit.Gv, hit.Fv, "cn");
        var nms = _data.NamesAll(lid);
        foreach (var it in items)
        {
            if (it.Kind == "name")
            {
                if (nms.Any(x => x.Contains(it.Word, StringComparison.Ordinal))) return true;
            }
            else if (it.Kind == "pt")
            {
                if (hit.Jpos == it.PtIdx) return true;
            }
            else if (it.Kind == "both")
            {
                if (hit.Jpos == it.PtIdx && nms.Any(x => x.Contains(it.Word, StringComparison.Ordinal))) return true;
            }
        }
        return false;
    }

    public int FwMaskOf(int jpos, string nmJa, int? lid, List<FilterItem> fw)
    {
        if (fw.Count == 0) return 0;
        var nms = lid.HasValue ? _data.NamesAll(lid) : (string.IsNullOrEmpty(nmJa) ? ["专属", "SSR专属"] : ["专属", "SSR专属", nmJa]);
        if (lid.HasValue && nms.Count == 0 && !string.IsNullOrEmpty(nmJa)) nms.Add(nmJa);
        int mask = 0;
        for (int k = 0; k < fw.Count; k++)
        {
            var it = fw[k];
            if (it.Kind == "pt")
            {
                if (jpos == it.PtIdx) mask |= 1 << k;
            }
            else if (it.Kind == "name")
            {
                if (nms.Any(x => x.Contains(it.Word, StringComparison.Ordinal))) mask |= 1 << k;
            }
            else if (it.Kind == "both")
            {
                if (jpos == it.PtIdx && nms.Any(x => x.Contains(it.Word, StringComparison.Ordinal))) mask |= 1 << k;
            }
        }
        return mask;
    }

    private (uint[] Ws, ushort[] Vv, List<CandidatePoint> Pts) PrecomputeStream(RngState s18, int idx0, int scan)
    {
        var ws = new uint[scan];
        var vv = new ushort[scan];
        RngState s = s18;
        for (int i = 0; i < scan; i++)
        {
            s = s.Fwd();
            uint w = s.W;
            ws[i] = w;
            vv[i] = (ushort)RngState.Range10000(w);
        }
        int ownThr = _ownThreshold;
        var pts = new List<CandidatePoint>(scan / 20);
        for (int i = 0; i < scan - 2; i++)
        {
            int v = vv[i];
            if (v >= 500) continue;
            int gv = vv[i + 1];
            int? lid;
            string nm;
            bool isSsr;
            if (gv >= 9500)
            {
                if (gv >= ownThr)
                {
                    lid = null;
                    nm = "SSR专属";
                }
                else
                {
                    int fv = RngState.Range32(ws[i + 2]);
                    lid = 331000200 + fv + 1;
                    nm = _data.NameJp(lid) ?? $"id{lid}";
                }
                isSsr = true;
            }
            else if (gv >= 8800)
            {
                int fv = RngState.Range23(ws[i + 2]);
                lid = 331000100 + fv + 1;
                nm = _data.NameJp(lid) ?? $"id{lid}";
                isSsr = false;
            }
            else
            {
                int fv = RngState.Range23(ws[i + 2]);
                lid = 331000000 + fv + 1;
                nm = _data.NameJp(lid) ?? $"id{lid}";
                isSsr = false;
            }
            pts.Add(new CandidatePoint(idx0 + i + 1, v, gv, nm, lid, isSsr));
        }
        return (ws, vv, pts);
    }

    private readonly record struct SimState(int Idx, int Got, int Flt, ulong Fmk, bool HitEnd);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SimState StepRound(SimState st, int drawsPerRound, int rate, ushort[] vv, ushort[] maskA, int n1, int baseIdx, bool useWhitelist, int[]? quotaReqs)
    {
        if (st.HitEnd) return st;
        int i = st.Idx;
        int got = st.Got, flt = st.Flt;
        ulong fmk = st.Fmk;
        int ownThr = _ownThreshold;
        for (int k = 0; k < drawsPerRound; k++)
        {
            i += 1;
            int o = i - baseIdx;
            if (o >= n1) return new SimState(i, got, flt, fmk, true);
            if (vv[o] < rate)
            {
                int go = o + 1;
                if (go >= n1) return new SimState(i + 1, got, flt, fmk, true);
                int g = vv[go];
                i += 1;
                if (g < ownThr)
                {
                    if (o + 2 >= n1) return new SimState(i + 1, got, flt, fmk, true);
                    i += 1;
                }
                int mk = maskA[o];
                if (quotaReqs != null)
                {
                    if (mk != 0)
                    {
                        flt += 1;
                        fmk = AddQuotaMask(fmk, mk, quotaReqs);
                    }
                }
                else if (useWhitelist)
                {
                    if (mk != 0)
                    {
                        got += 1;
                        flt += 1;
                    }
                }
                else
                {
                    if (g >= 9500) got += 1;
                }
            }
        }
        return new SimState(i, got, flt, fmk, false);
    }

    private (int EndIdx, int Got, int Flt, ulong Fmk) SimFast(
        int i0, int pre, int q, int m,
        ushort[] vv, uint[] ws, ushort[] maskA, int n1, int baseIdx, bool useWhitelist, int[]? quotaReqs)
    {
        int i = i0;
        int got = 0, flt = 0;
        ulong fmk = 0;
        int rounds = pre + 1 + q;
        int drawsPerRound = 6 * m;
        int ownThr = _ownThreshold;
        for (int rnd = 0; rnd < rounds; rnd++)
        {
            int rate = rnd != pre ? 100 : 500;
            for (int k = 0; k < drawsPerRound; k++)
            {
                i += 1;
                int o = i - baseIdx;
                if (o >= n1) return (i, got, flt, fmk);
                if (vv[o] < rate)
                {
                    int go = o + 1;
                    if (go >= n1) return (i + 1, got, flt, fmk);
                    int g = vv[go];
                    i += 1;
                    if (g < ownThr)
                    {
                        if (o + 2 >= n1) return (i + 1, got, flt, fmk);
                        i += 1;
                    }
                    int mk = maskA[o];
                    if (quotaReqs != null)
                    {
                        if (mk != 0)
                        {
                            flt += 1;
                            fmk = AddQuotaMask(fmk, mk, quotaReqs);
                        }
                    }
                    else if (useWhitelist)
                    {
                        if (mk != 0)
                        {
                            got += 1;
                            flt += 1;
                        }
                    }
                    else
                    {
                        if (g >= 9500) got += 1;
                    }
                }
            }
        }
        return (i, got, flt, fmk);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BisectRight(List<int> sorted, int value)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (sorted[mid] <= value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private readonly record struct ParetoEntry(int Got, int Fpts, ulong Fmk, int Cost, int Idx)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Dominates(ParetoEntry v, int qCount) =>
            Got >= v.Got && (qCount > 0 ? QuotaDominates(Fmk, v.Fmk, qCount) : Fpts >= v.Fpts) && Cost <= v.Cost && Idx >= v.Idx;
    }

    private sealed class ArWorkerScratch(int segMax)
    {
        public readonly SimState[] PreState = new SimState[segMax + 2];
        public readonly SimState[] PostState = new SimState[segMax + 2];
        public readonly int[] PostQ = new int[segMax + 2];
        public readonly BossPostTemplate[] BossQCache = new BossPostTemplate[segMax + 2];
        public readonly int[] BossQGen = new int[segMax + 2];
        public readonly MapCheckResult[] ExitPCache = new MapCheckResult[segMax + 2];
        public readonly int[] ExitPGen = new int[segMax + 2];
        public int McGen;
    }

    private sealed class ApWorkerScratch(int segMax)
    {
        public readonly SimState[] PreState = new SimState[segMax + 2];
        public readonly SimState[] PostState = new SimState[segMax + 2];
        public readonly int[] PostQ = new int[segMax + 2];
    }

    private sealed record SegLink(SegSpec Seg, SegLink? Prev, int Count)
    {
        public static List<SegSpec> Materialize(SegLink? link)
        {
            if (link == null) return [];
            var arr = new SegSpec[link.Count];
            var cur = link;
            for (int i = link.Count - 1; i >= 0; i--)
            {
                arr[i] = cur!.Seg;
                cur = cur.Prev;
            }
            return [.. arr];
        }
    }

    private readonly record struct ArNode(int Cost, int Fields, int CurIdx, int CurI14, int CurFloor, int Got, int Fpts, ulong Fmk, SegLink? Segs, RngState CurS);
    private readonly record struct ApNode(int Cost, int Fields, int CurIdx, int Got, int Fpts, ulong Fmk, SegLink? Segs);

    private readonly record struct MapCheckResult(
        bool Ok, int Idx14, int PMin, int PFree, int PMinQ, int PFreeQ,
        int? ExitFloor, double Detour, int? SupPre, int? SupPost,
        int SSymPre, int SSymPost, RngState S14);

    private readonly record struct BossPreTemplate(
        bool ChainOk, int BossFloor, int Idx14, RngState S14,
        int PrePMin, int PrePFree, int? PreSupMax, int SSymPre);

    private readonly record struct BossPostTemplate(
        bool PostOk, int Idx14, RngState S14, int? ExitFloor,
        int PostPMin, int PostPFree, int? PostSupMax, int SSymPost);

    private struct StepEntryCompact
    {
        public int NextIdx;
        public byte Got;
        public byte Flt;
        public byte Flags; // bit 0: valid, bit 1: oob
    }

    private struct StepEntryQuota
    {
        public ulong Fmk;
        public int NextIdx;
        public byte Got;
        public byte Flt;
        public byte Flags; // bit 0: valid, bit 1: oob
    }

    private sealed class RoundStepCache
    {
        private readonly RouteEngine _owner;
        private readonly int _idx0;
        private readonly int _baseIdx;
        private readonly int _n1;
        private readonly ushort[] _vv;
        private readonly ushort[] _maskA;
        private readonly bool _useWhitelist;
        private readonly int[]? _quotaReqs;
        private readonly StepEntryCompact[]?[]? _compactTables;
        private readonly StepEntryQuota[]?[]? _quotaTables;

        public RoundStepCache(
            RouteEngine owner, int idx0, int baseIdx, int n1,
            ushort[] vv, ushort[] maskA, bool useWhitelist, int[]? quotaReqs)
        {
            _owner = owner;
            _idx0 = idx0;
            _baseIdx = baseIdx;
            _n1 = n1;
            _vv = vv;
            _maskA = maskA;
            _useWhitelist = useWhitelist;
            _quotaReqs = quotaReqs;
            if (quotaReqs != null) _quotaTables = new StepEntryQuota[10][];
            else _compactTables = new StepEntryCompact[10][];
        }

        public void EnsureSlots(IEnumerable<int> mults)
        {
            foreach (int mult in mults)
            {
                if (mult < 1 || mult > 5) continue;
                int s0 = (mult - 1) * 2;
                int s1 = s0 + 1;
                if (_quotaReqs != null)
                {
                    _quotaTables![s0] ??= new StepEntryQuota[_n1 + 1];
                    _quotaTables[s1] ??= new StepEntryQuota[_n1 + 1];
                }
                else
                {
                    _compactTables![s0] ??= new StepEntryCompact[_n1 + 1];
                    _compactTables[s1] ??= new StepEntryCompact[_n1 + 1];
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SimState Advance(SimState prev, int mult, bool isBoss)
        {
            if (prev.HitEnd) return prev;
            int off = prev.Idx - _idx0;
            if ((uint)off > (uint)_n1)
                return _owner.StepRound(prev, 6 * mult, isBoss ? 500 : 100, _vv, _maskA, _n1, _baseIdx, _useWhitelist, _quotaReqs);

            int slot = (mult - 1) * 2 + (isBoss ? 1 : 0);
            if (_quotaReqs != null)
            {
                var arr = _quotaTables![slot] ?? (_quotaTables[slot] = new StepEntryQuota[_n1 + 1]);
                ref var e = ref arr[off];
                byte flags = Volatile.Read(ref e.Flags);
                if ((flags & 1) == 0)
                {
                    var delta = _owner.StepRound(new SimState(prev.Idx, 0, 0, 0, false), 6 * mult, isBoss ? 500 : 100, _vv, _maskA, _n1, _baseIdx, _useWhitelist, _quotaReqs);
                    e.Fmk = delta.Fmk;
                    e.NextIdx = delta.Idx;
                    e.Got = (byte)Math.Min(delta.Got, 255);
                    e.Flt = (byte)Math.Min(delta.Flt, 255);
                    Volatile.Write(ref e.Flags, (byte)(1 | (delta.HitEnd ? 2 : 0)));
                    ulong fmkMiss = MergeQuota(prev.Fmk, delta.Fmk, _quotaReqs);
                    return new SimState(delta.Idx, prev.Got + delta.Got, prev.Flt + delta.Flt, fmkMiss, delta.HitEnd);
                }
                ulong fmk2 = MergeQuota(prev.Fmk, e.Fmk, _quotaReqs);
                return new SimState(e.NextIdx, prev.Got + e.Got, prev.Flt + e.Flt, fmk2, (flags & 2) != 0);
            }
            else
            {
                var arr = _compactTables![slot] ?? (_compactTables[slot] = new StepEntryCompact[_n1 + 1]);
                ref var e = ref arr[off];
                byte flags = Volatile.Read(ref e.Flags);
                if ((flags & 1) == 0)
                {
                    var delta = _owner.StepRound(new SimState(prev.Idx, 0, 0, 0, false), 6 * mult, isBoss ? 500 : 100, _vv, _maskA, _n1, _baseIdx, _useWhitelist, null);
                    e.NextIdx = delta.Idx;
                    e.Got = (byte)Math.Min(delta.Got, 255);
                    e.Flt = (byte)Math.Min(delta.Flt, 255);
                    Volatile.Write(ref e.Flags, (byte)(1 | (delta.HitEnd ? 2 : 0)));
                    return new SimState(delta.Idx, prev.Got + delta.Got, prev.Flt + delta.Flt, 0UL, delta.HitEnd);
                }
                return new SimState(e.NextIdx, prev.Got + e.Got, prev.Flt + e.Flt, 0UL, (flags & 2) != 0);
            }
        }
    }

    public AutoRouteResult AutoRoutePlan(
        FullAnchor anchorCtx,
        EncounterModel? model = null,
        int targetN = 1,
        string? filterWords = null,
        int maxFields = 200,
        int segMax = 20,
        IEnumerable<int>? multSet = null,
        int nodeBudget = 20000,
        int collectPlans = 5,
        int? firstM = null,
        int? firstLen = null,
        IProgress<SearchProgress>? progress = null,
        CancellationToken ct = default,
        Action<AutoPlanRecord>? onPlanFound = null,
        int preNodeBudget = 0,
        string? quotaSpec = null,
        int? firstMaxBattles = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        model ??= _data.Model;
        bool gated = model.Confidence != "final";

        if (anchorCtx.S18 == null)
            return new AutoRouteResult { Ok = false, Msg = "未找到本地种子(stream18) — 请先打一场梦幻螺旋并读取", Gated = gated, ModelConfidence = model.Confidence };
        if (anchorCtx.S14 == null)
            return new AutoRouteResult { Ok = false, Msg = "本地存档无 stream14(地图流) — 无法做地图推演", Gated = gated, ModelConfidence = model.Confidence };

        RngState s18 = anchorCtx.S18.State;
        int idx0 = anchorCtx.S18.Idx;
        RngState s14_0 = anchorCtx.S14.State;
        int idx14_0 = anchorCtx.S14.Idx;
        int floor0 = anchorCtx.FieldNum;
        string? map0 = anchorCtx.MapId;

        if (floor0 > 0 && string.IsNullOrEmpty(map0))
            return new AutoRouteResult { Ok = false, Msg = "迷宫内起点但无法确定当前地图(_masterExpeditionFieldId 未映射) — 出迷宫后重试", Gated = gated, ModelConfidence = model.Confidence };

        var quotaItems = !string.IsNullOrWhiteSpace(quotaSpec)
            ? ParseQuotaItems(quotaSpec, 1)
            : ParseQuotaItems(filterWords, Math.Max(1, targetN));
        bool quotaMode = quotaItems.Count > 0;
        var fw = quotaMode ? quotaItems.Select(x => x.Item).ToList() : ParseFilterItems(filterWords);
        int fwN = fw.Count;
        int[]? quotaReqs = quotaMode ? quotaItems.Select(x => x.Req).ToArray() : null;
        ulong quotaTarget = quotaMode ? PackQuotaTarget(quotaReqs!) : 0UL;
        int qCount = quotaMode ? fwN : 0;
        bool useWhitelist = !quotaMode && fwN > 0;
        if (!quotaMode && targetN <= 0)
            return new AutoRouteResult { Ok = false, Msg = "目标数量必须 ≥ 1", Gated = gated, ModelConfidence = model.Confidence };

        var mset = (multSet ?? [1, 2, 3, 4, 5]).Where(m => m >= 1 && m <= 5).Distinct().Order().ToArray();
        if (mset.Length == 0)
            return new AutoRouteResult { Ok = false, Msg = "倍率集合为空", Gated = gated, ModelConfidence = model.Confidence };

        int SegCap(int p) => segMax + (p >= 14 ? 1 : 0);

        var segOpts = new List<SegSpec>();
        for (int p = 1; p <= segMax; p++)
        {
            int qMax = Math.Max(0, SegCap(p) - p);
            for (int q = 0; q < qMax; q++)
                foreach (int m in mset)
                    segOpts.Add(new SegSpec(p, q, m));
        }
        for (int p = 1; p <= segMax; p++)
            foreach (int m in mset)
                segOpts.Add(new SegSpec(p, -1, m));
        segOpts.Sort((a, b) =>
        {
            int c = a.M.CompareTo(b.M);
            if (c != 0) return c;
            c = a.P.CompareTo(b.P);
            return c != 0 ? c : a.Q.CompareTo(b.Q);
        });

        var firstOpts = new List<SegSpec>();
        if (floor0 > 0 && firstM.HasValue && firstLen.HasValue)
        {
            for (int p = 0; p < firstLen.Value; p++)
            {
                int q = firstLen.Value - 1 - p;
                if (q < 0) continue;
                if (p + 1 + q > SegCap(p)) continue;
                firstOpts.Add(new SegSpec(p, q, firstM.Value));
            }
            if (firstOpts.Count == 0)
                return new AutoRouteResult { Ok = false, Msg = $"首段固定参数不可行: 剩余总场数 {firstLen.Value}(含BOSS) 超出本段上限 {segMax + 1}", Gated = gated, ModelConfidence = model.Confidence };
            firstOpts.Sort((a, b) => a.P.CompareTo(b.P));
        }
        else if (floor0 > 0)
        {
            int maxRem = firstMaxBattles.HasValue ? Math.Min(segMax, firstMaxBattles.Value) : segMax;
            var firstMSet = firstM.HasValue ? new[] { firstM.Value } : mset;
            if (firstMaxBattles.HasValue && maxRem <= 0)
                return new AutoRouteResult { Ok = false, Msg = "当前迷宫内剩余能量/场次已耗尽，请先撤退到迷宫外再演算", Gated = gated, ModelConfidence = model.Confidence };

            if (floor0 % 5 == 0)
            {
                int qMax0 = Math.Max(0, firstMaxBattles.HasValue ? Math.Min(segMax + 1, maxRem + 1) : SegCap(0));
                foreach (int m in firstMSet)
                    for (int q = 0; q < qMax0; q++)
                        firstOpts.Add(new SegSpec(0, q, m));
            }
            else if (firstMaxBattles.HasValue || firstM.HasValue)
            {
                int bossTotalCap = firstMaxBattles.HasValue
                    ? Math.Min(segMax + 1, maxRem + (floor0 < 55 ? 1 : 0))
                    : segMax;
                for (int p = 0; p <= maxRem; p++)
                {
                    int cap = firstMaxBattles.HasValue ? bossTotalCap : SegCap(p);
                    int qMax = Math.Max(0, cap - p);
                    for (int q = 0; q < qMax; q++)
                        foreach (int m in firstMSet)
                            firstOpts.Add(new SegSpec(p, q, m));
                }
                for (int p = 1; p <= maxRem; p++)
                    foreach (int m in firstMSet)
                        firstOpts.Add(new SegSpec(p, -1, m));
                firstOpts.Sort((a, b) =>
                {
                    int c = a.M.CompareTo(b.M);
                    if (c != 0) return c;
                    c = a.P.CompareTo(b.P);
                    return c != 0 ? c : a.Q.CompareTo(b.Q);
                });
            }
        }

        static bool OkSeq(int prevQ, int curQ) => !(prevQ == -1 && curQ == -1);

        int scan = maxFields * (segMax + 1) * 18 + 200;
        var (ws, vvAll, pts) = PrecomputeStream(s18, idx0, scan);
        int baseIdx = idx0 + 1;
        int n1 = vvAll.Length;

        var maskA = new ushort[n1];
        var fwIdx = Enumerable.Range(0, fwN).Select(_ => new List<int>()).ToArray();
        var pidxWhitelist = new List<int>();
        foreach (var pt in pts)
        {
            int mk = FwMaskOf(pt.Jpos, pt.NameJa, pt.Lid, fw);
            if (mk == 0) continue;
            int o = pt.Jpos - baseIdx;
            if (o >= 0 && o < n1) maskA[o] = quotaMode ? (ushort)mk : (ushort)1;
            pidxWhitelist.Add(pt.Jpos);
            for (int k = 0; k < fwN; k++)
                if (((mk >> k) & 1) != 0) fwIdx[k].Add(pt.Jpos);
        }

        int hiIdx = pts.Count > 0 ? pts[^1].Jpos + 40 : idx0;
        var pidxSsr = pts.Where(p => p.IsSsr).Select(p => p.Jpos).ToList();
        var pidxTarget = useWhitelist ? pidxWhitelist : pidxSsr;

        if (quotaMode)
        {
            var miss = new List<string>();
            for (int k = 0; k < fwN; k++)
                if (fwIdx[k].Count < quotaReqs![k]) miss.Add($"{fw[k].DisplayText}:{quotaReqs[k]}(仅{fwIdx[k].Count}个)");
            if (miss.Count > 0)
                return new AutoRouteResult { Ok = false, Msg = $"当前体力石上限内，配额 [{string.Join(", ", miss)}] 数量不足 — 请加大体力石上限或调整筛选词", Gated = gated, ModelConfidence = model.Confidence };
        }
        else if (pidxTarget.Count < targetN)
        {
            string poolName = useWhitelist ? $"筛选词[{string.Join(", ", fw.Select(x => x.DisplayText))}]" : "SSR/专属";
            return new AutoRouteResult { Ok = false, Msg = $"当前体力石上限内仅找到 {pidxTarget.Count} 个{poolName}，不足目标 {targetN} 个 — 请加大体力石上限或调整条件", Gated = gated, ModelConfidence = model.Confidence };
        }

        var bossPreMemo = new ConcurrentDictionary<(int I14, int CurFloor), BossPreTemplate>();
        var bossPostMemo = new ConcurrentDictionary<(int BossI14, int BossFloor, int Q), BossPostTemplate>();
        var exitMemo = new ConcurrentDictionary<(int I14, int P, int CurFloor), MapCheckResult>();
        int SymOfFloors(List<FloorInfo> fls)
        {
            int sum = 0;
            foreach (var f in fls)
                if (_data.WalkData.TryGetValue(f.Map, out var wl)) sum += wl.NSymbolsOnPath;
            return sum;
        }

        BossPreTemplate GetBossPreTemplate(int i14, int curFloor, RngState curS)
        {
            var key = (i14, curFloor);
            if (bossPreMemo.TryGetValue(key, out var cached)) return cached;

            var chain = _mp.AdvanceSegment(curS, i14, curFloor, "boss", 0, 0, model, "min", curFloor > 0 ? map0 : null, includeDetail: false);
            BossPreTemplate tmpl;
            if (chain.Infeasible != null)
            {
                tmpl = new BossPreTemplate(false, 55, i14, curS, 0, 0, null, 0);
            }
            else
            {
                var bud = _eb.ComputeSegmentBudget(chain, model);
                var pb = bud.Pre;
                int sSymPre = 0;
                int bossFl = chain.ExitFloor ?? 55;
                foreach (var f in chain.Floors)
                {
                    if (f.Type == "Boss") { bossFl = f.Floor; break; }
                    if (_data.WalkData.TryGetValue(f.Map, out var wl)) sSymPre += wl.NSymbolsOnPath;
                }
                tmpl = new BossPreTemplate(true, bossFl, chain.Idx14, chain.S14, pb.PMin, pb.PFree, pb.SupplyMax, sSymPre);
            }
            bossPreMemo[key] = tmpl;
            return tmpl;
        }

        BossPostTemplate GetBossPostTemplate(BossPreTemplate pre, int q)
        {
            if (!pre.ChainOk)
                return new BossPostTemplate(false, pre.Idx14, pre.S14, null, 0, 0, null, 0);
            int qClamped = Math.Max(0, q);
            if (qClamped == 0)
                return new BossPostTemplate(true, pre.Idx14, pre.S14, pre.BossFloor, 0, 0, null, 0);

            var key = (pre.Idx14, pre.BossFloor, qClamped);
            if (bossPostMemo.TryGetValue(key, out var cached)) return cached;

            var (postFloors, exitFl, sEnd, idxEnd, inf) = _mp.AdvancePostBoss(pre.S14, pre.Idx14, pre.BossFloor, qClamped, model, "min", includeDetail: false);
            BossPostTemplate post;
            if (inf != null)
            {
                post = new BossPostTemplate(false, idxEnd, sEnd, null, 0, 0, null, 0);
            }
            else
            {
                var qb = _eb.ComputePartBudget(postFloors, model);
                int sSymPost = SymOfFloors(postFloors);
                bool postOk = (qClamped - sSymPost) >= qb.PMin && (qb.SupplyMax is null || qClamped <= qb.SupplyMax.Value);
                post = new BossPostTemplate(postOk, idxEnd, sEnd, exitFl, qb.PMin, qb.PFree, qb.SupplyMax, sSymPost);
            }
            bossPostMemo[key] = post;
            return post;
        }

        MapCheckResult MapCheck(int i14, string kind, int p, int q, int curFloor, RngState curS)
        {
            if (kind == "boss")
            {
                var pre = GetBossPreTemplate(i14, curFloor, curS);
                if (!pre.ChainOk)
                    return new MapCheckResult(false, i14, 0, 0, 0, 0, null, 0, null, null, 0, 0, curS);
                var post = GetBossPostTemplate(pre, q);
                if (!post.PostOk)
                    return new MapCheckResult(false, i14, 0, 0, 0, 0, null, 0, null, null, 0, 0, curS);
                int darkPre = p - pre.SSymPre;
                bool okp = darkPre >= pre.PrePMin && (pre.PreSupMax is null || p <= pre.PreSupMax.Value);
                return new MapCheckResult(
                    okp, post.Idx14,
                    pre.PrePMin, pre.PrePFree,
                    post.PostPMin, post.PostPFree,
                    post.ExitFloor, 0,
                    pre.PreSupMax, post.PostSupMax,
                    pre.SSymPre, post.SSymPost,
                    post.S14);
            }

            var ekey = (i14, p, curFloor);
            if (exitMemo.TryGetValue(ekey, out var ecached)) return ecached;

            var chain = _mp.AdvanceSegment(curS, i14, curFloor, "exit_only", p, 0, model, "min", curFloor > 0 ? map0 : null, includeDetail: false);
            MapCheckResult res;
            if (chain.Infeasible != null)
            {
                res = new MapCheckResult(false, i14, 0, 0, 0, 0, null, 0, null, null, 0, 0, curS);
            }
            else
            {
                var bud = _eb.ComputeSegmentBudget(chain, model);
                var pb = bud.Pre;
                int sSymPre = 0;
                foreach (var f in chain.Floors)
                    if (_data.WalkData.TryGetValue(f.Map, out var wl)) sSymPre += wl.NSymbolsOnPath;
                int darkPre = p - sSymPre;
                bool okp = darkPre >= pb.PMin && (pb.SupplyMax is null || p <= pb.SupplyMax.Value);
                res = new MapCheckResult(
                    okp, chain.Idx14,
                    pb.PMin, pb.PFree,
                    0, 0,
                    chain.ExitFloor, 0,
                    pb.SupplyMax, null,
                    sSymPre, 0,
                    chain.S14);
            }
            exitMemo[ekey] = res;
            return res;
        }

        int segCapMax = segMax + 1;
        int minMult = mset[0];
        long bestRateNum = 1;
        long bestRateDen = 1;
        foreach (int m in mset)
        {
            int dpr = 6 * m;
            int winLen = Math.Min(n1, dpr * 3);
            int mHit = 0, cHit = 0;
            for (int i = 0; i < n1; i++)
            {
                if (vvAll[i] < 500) cHit++;
                if (i >= winLen && vvAll[i - winLen] < 500) cHit--;
                if (cHit > mHit) mHit = cHit;
            }
            int rM = Math.Min(18 * m, dpr + 2 * mHit);
            if (m == mset[0] || (long)rM * bestRateDen > bestRateNum * m)
            {
                bestRateNum = rM;
                bestRateDen = m;
            }
        }
        long maxDrawsPerCostNum = (long)segCapMax * bestRateNum;

        int NeedDraws(int curIdx, ulong fmk, int tgt)
        {
            int need = 0;
            if (quotaMode)
            {
                for (int k = 0; k < fwN; k++)
                {
                    int cur = (int)((fmk >> (k * 4)) & 0xFUL);
                    int rem = quotaReqs![k] - cur;
                    if (rem <= 0) continue;
                    var lst = fwIdx[k];
                    int b = BisectRight(lst, curIdx) + rem - 1;
                    if (b < lst.Count)
                    {
                        int d = lst[b] - curIdx;
                        if (d > need) need = d;
                    }
                }
            }
            else if (targetN > tgt)
            {
                int b2 = BisectRight(pidxTarget, curIdx) + (targetN - tgt) - 1;
                if (b2 < pidxTarget.Count)
                {
                    int d = pidxTarget[b2] - curIdx;
                    if (d > need) need = d;
                }
            }
            return need;
        }
        int HcFromNeed(int need) => need <= 0 ? 0 : (int)Math.Max(minMult, (need * bestRateDen + maxDrawsPerCostNum - 1) / maxDrawsPerCostNum);

        (int Cost, int Fields, List<SegSpec> Segs, int EndIdx)? best = null;
        int startF = floor0 > 0 ? floor0 : 0;
        int scanEndIdx = idx0 + scan;

        List<SegmentMapMeta> BuildMapMetas(List<SegSpec> segs)
        {
            RngState s14c = s14_0;
            int i14c = idx14_0;
            int fl = startF;
            string? cm = map0;
            var outList = new List<SegmentMapMeta>(segs.Count);
            foreach (var sg in segs)
            {
                string kind = sg.Q == -1 ? "exit_only" : "boss";
                var chain = _mp.AdvanceSegment(s14c, i14c, fl, kind, sg.P, Math.Max(0, sg.Q), model, "min", fl > 0 ? cm : null);
                var buds = _eb.ComputeSegmentBudget(chain, model);
                var fk = new Dictionary<int, int>();
                var preFl = new List<FloorInfo>();
                var postFl = new List<FloorInfo>();
                bool seenBoss = false;
                foreach (var f in chain.Floors)
                {
                    if (f.IsFork) fk[f.Floor] = f.SelIdx;
                    if (f.Type == "Boss") { seenBoss = true; continue; }
                    if (seenBoss) postFl.Add(f);
                    else preFl.Add(f);
                }
                int sSymPreM = SymOfFloors(preFl);
                int sSymPostM = SymOfFloors(postFl);
                outList.Add(new SegmentMapMeta
                {
                    Kind = kind,
                    P = sg.P,
                    Q = sg.Q,
                    M = sg.M,
                    ExitFloor = chain.ExitFloor,
                    PMin = buds.Pre.PMin,
                    PFree = buds.Pre.PFree,
                    PMinQ = buds.Post?.PMin,
                    PFreeQ = buds.Post?.PFree,
                    Detour = buds.DetourHint(sg.P, sg.Q >= 0 ? sg.Q : 0),
                    SSym = sSymPreM + sSymPostM,
                    SSymPre = sSymPreM,
                    SSymPost = sSymPostM,
                    ForkChoices = fk,
                    Floors = chain.Floors,
                });
                s14c = chain.S14;
                i14c = chain.Idx14;
                fl = 0;
                cm = null;
            }
            return outList;
        }

        (int EndIdx, List<RawHit> Hits) Replay(List<SegSpec> segs)
        {
            int i2 = idx0;
            var hits = new List<RawHit>();
            for (int segIdx = 0; segIdx < segs.Count; segIdx++)
            {
                var sg = segs[segIdx];
                int pre = sg.P;
                int rounds = pre + 1 + sg.Q;
                for (int rnd = 0; rnd < rounds; rnd++)
                {
                    string tag; int bat; int rate;
                    if (rnd < pre) { tag = "s"; bat = rnd + 1; rate = 100; }
                    else if (rnd == pre) { tag = "b"; bat = 1; rate = 500; }
                    else { tag = "q"; bat = rnd - pre; rate = 100; }

                    int draws = 6 * sg.M;
                    for (int k = 0; k < draws; k++)
                    {
                        i2 += 1;
                        int o = i2 - baseIdx;
                        if (o >= n1) return (i2, hits);
                        int v = vvAll[o];
                        if (v >= rate) continue;
                        if (o + 1 >= n1) return (i2 + 1, hits);
                        int ii = i2;
                        i2 += 1;
                        int gv = vvAll[o + 1];
                        int? fv = null;
                        if (!IsOwn(gv))
                        {
                            if (o + 2 >= n1) return (i2 + 1, hits);
                            i2 += 1;
                            fv = RngState.Range(ws[o + 2], 0, FamRange(gv));
                        }
                        hits.Add(new RawHit(segIdx + 1, tag, bat, k / sg.M, ii, v, gv, fv));
                    }
                }
            }
            return (i2, hits);
        }

        List<SwallowedPoint> SwallowedOf(List<RawHit> hh, int endIdx)
        {
            var hitSet = hh.Select(h => h.Jpos).ToHashSet();
            var res = new List<SwallowedPoint>();
            foreach (var pt in pts)
                if (pt.IsSsr && pt.Jpos <= endIdx && !hitSet.Contains(pt.Jpos))
                    res.Add(new SwallowedPoint(pt.Jpos, pt.NameJa, pt.Lid));
            return res;
        }

        AutoPlanRecord BuildPlanRecord(int cost, List<SegSpec> segs)
        {
            var metas = BuildMapMetas(segs);
            var (er, hr) = Replay(segs);
            var spts = SwallowedOf(hr, er);
            var fwOk = new List<(string, bool)>();
            var hitCounts = new int[fwN];
            int totalMatched = 0;
            foreach (var h in hr)
            {
                var (lid, nm, _, _) = Resolve(h.Gv, h.Fv, "ja");
                int mk = FwMaskOf(h.Jpos, nm, lid, fw);
                if (mk != 0) totalMatched++;
                for (int k = 0; k < fwN; k++)
                    if (((mk >> k) & 1) != 0) hitCounts[k]++;
            }
            for (int k = 0; k < fwN; k++)
            {
                if (quotaMode)
                    fwOk.Add(($"{fw[k].DisplayText}:{quotaReqs![k]}", hitCounts[k] >= quotaReqs[k]));
                else
                    fwOk.Add((fw[k].DisplayText, hitCounts[k] > 0));
            }
            return new AutoPlanRecord
            {
                Cost = cost,
                Fields = metas.Sum(m => m.P + 1 + m.Q),
                Segs = segs,
                EndIdx = er,
                Hits = hr,
                MapMeta = metas,
                Swallowed = spts.Count > 0,
                SwallowedPts = spts,
                Fmatch = totalMatched,
                FwOk = fwOk,
            };
        }

        var foundPlans = new List<AutoPlanRecord>();
        var emittedKeys = new HashSet<string>();
        static string SegKey(List<SegSpec> segs) => string.Join("|", segs.Select(s => $"{s.P},{s.Q},{s.M}"));
        bool Validate2D(List<SegSpec> segs)
        {
            int i14c = idx14_0;
            int flc = startF;
            RngState s14c = s14_0;
            for (int si = 0; si < segs.Count; si++)
            {
                var sg = segs[si];
                string kind = sg.Q == -1 ? "exit_only" : "boss";
                var mc = MapCheck(i14c, kind, sg.P, sg.Q, flc, s14c);
                if (!mc.Ok) return false;
                i14c = mc.Idx14;
                s14c = mc.S14;
                flc = 0;
            }
            return true;
        }

        int pops = 0;
        bool exact = false;
        bool budgetExceeded = false;
        bool cancelled = false;
        int margin = collectPlans == 1 ? 0 : 2;

        static bool IsBetterPlan(int cost, int fields, int endIdx, (int Cost, int Fields, List<SegSpec> Segs, int EndIdx) cur)
        {
            if (cost != cur.Cost) return cost < cur.Cost;
            if (fields != cur.Fields) return fields < cur.Fields;
            return endIdx > cur.EndIdx;
        }

        // Phase 1 (Plan B): 1D stream18 search + stream14 2D validation
        bool phase1Optimal = false;
        if (preNodeBudget > 0 && startF == 0 && !firstM.HasValue && !firstLen.HasValue)
        {
            progress?.Report(new SearchProgress("phase1", 0, null, null));
            var res1d = AutoPlan(
                s18, idx0, targetN, 14, segMax, mset, maxFields, preNodeBudget, 0, filterWords,
                null, ct,
                pl1d =>
                {
                    if (!Validate2D(pl1d.Segs)) return;
                    if (!emittedKeys.Add(SegKey(pl1d.Segs))) return;
                    var planRec = BuildPlanRecord(pl1d.Cost, pl1d.Segs);
                    foundPlans.Add(planRec);
                    if (!best.HasValue || IsBetterPlan(planRec.Cost, planRec.Fields, planRec.EndIdx, best.Value))
                        best = (planRec.Cost, planRec.Fields, planRec.Segs, planRec.EndIdx);
                    onPlanFound?.Invoke(planRec);
                }, quotaSpec, (ws, vvAll, pts), skipNextP: true);
            pops += res1d.Pops;
            phase1Optimal = res1d.Optimal;
            if (ct.IsCancellationRequested || res1d.Cancelled)
                cancelled = true;
        }

        // Phase 2 (Plan B fallback): only run full 2D search when Phase 1 found 0 valid plans
        bool runPhase2 = !cancelled && nodeBudget > 0 && foundPlans.Count == 0;
        if (!runPhase2 && !cancelled && foundPlans.Count > 0 && phase1Optimal)
            exact = true;

        const int BatchSize = 256;
        const int ParallelThreshold = 32;
        var pq = runPhase2 ? new PriorityQueue<ArNode, (int F2, int Cost, int Fields, int NegIdx)>(4096) : null;
        if (runPhase2)
        {
            int initNeed = NeedDraws(idx0, 0, 0);
            int initHc = HcFromNeed(initNeed);
            if (initHc <= maxFields)
                pq!.Enqueue(new ArNode(0, 0, idx0, idx14_0, startF, 0, 0, 0, null, s14_0), (initHc, 0, 0, -idx0));
        }

        bool useFastDom = !quotaMode && targetN <= 32 && maxFields < ushort.MaxValue;
        bool usePackedDom = useFastDom && targetN <= 3;
        var visitedPacked = (runPhase2 && usePackedDom) ? new Dictionary<(int, int, bool), ulong>(4096) : null;
        if (visitedPacked != null) visitedPacked[(idx0, idx14_0, false)] = 0xFFFFFFFFFFFF0000UL;
        var visitedFast = (runPhase2 && useFastDom && !usePackedDom) ? new Dictionary<(int, int, bool), ushort[]>(4096) : null;
        if (visitedFast != null)
        {
            var initArr = new ushort[targetN + 1];
            Array.Fill(initArr, ushort.MaxValue);
            initArr[0] = 0;
            visitedFast[(idx0, idx14_0, false)] = initArr;
        }
        var visited = (runPhase2 && !useFastDom)
            ? new Dictionary<(int, int, bool), List<ParetoEntry>> { [(idx0, idx14_0, false)] = [new ParetoEntry(0, 0, 0, 0, idx0)] }
            : null;

        var stepCache = runPhase2 ? new RoundStepCache(this, idx0, baseIdx, n1, vvAll, maskA, useWhitelist, quotaReqs) : null;
        stepCache?.EnsureSlots(mset);

        void ExpandArNode(ArNode node, int costLimit, ArWorkerScratch sc, List<(int F2, ArNode Node)> outList)
        {
            var opts = (firstOpts.Count > 0 && node.Segs == null) ? firstOpts : segOpts;
            int prevQ = node.Segs != null ? node.Segs.Seg.Q : int.MinValue;
            var bossPre = GetBossPreTemplate(node.CurI14, node.CurFloor, node.CurS);
            int minBossP = bossPre.ChainOk ? bossPre.PrePMin + bossPre.SSymPre : int.MaxValue;
            int maxBossP = bossPre.ChainOk ? (bossPre.PreSupMax ?? segMax) : -1;
            int lastM = -1;
            int preComputed = 0;
            int mcGen = ++sc.McGen;

            foreach (var op in opts)
            {
                if (prevQ != int.MinValue && !OkSeq(prevQ, op.Q)) continue;
                int ncost = node.Cost + op.M;
                if (ncost > costLimit) break;

                int nextI14;
                RngState nextS14;
                if (op.Q == -1)
                {
                    MapCheckResult mc;
                    if (op.P < sc.ExitPGen.Length && sc.ExitPGen[op.P] == mcGen)
                    {
                        mc = sc.ExitPCache[op.P];
                    }
                    else
                    {
                        mc = MapCheck(node.CurI14, "exit_only", op.P, op.Q, node.CurFloor, node.CurS);
                        if (op.P < sc.ExitPGen.Length) { sc.ExitPCache[op.P] = mc; sc.ExitPGen[op.P] = mcGen; }
                    }
                    if (!mc.Ok) continue;
                    nextI14 = mc.Idx14;
                    nextS14 = mc.S14;
                }
                else
                {
                    if (!bossPre.ChainOk || op.P < minBossP || op.P > maxBossP) continue;
                    BossPostTemplate post;
                    if (op.Q < sc.BossQGen.Length && sc.BossQGen[op.Q] == mcGen)
                    {
                        post = sc.BossQCache[op.Q];
                    }
                    else
                    {
                        post = GetBossPostTemplate(bossPre, op.Q);
                        if (op.Q < sc.BossQGen.Length) { sc.BossQCache[op.Q] = post; sc.BossQGen[op.Q] = mcGen; }
                    }
                    if (!post.PostOk) continue;
                    nextI14 = post.Idx14;
                    nextS14 = post.S14;
                }

                if (op.M != lastM)
                {
                    lastM = op.M;
                    preComputed = 0;
                    sc.PreState[0] = new SimState(node.CurIdx, 0, 0, 0, false);
                    Array.Fill(sc.PostQ, -1);
                }
                while (preComputed < op.P)
                {
                    sc.PreState[preComputed + 1] = stepCache!.Advance(sc.PreState[preComputed], op.M, false);
                    preComputed++;
                }
                SimState simRes;
                if (op.Q == -1)
                {
                    simRes = sc.PreState[op.P];
                }
                else
                {
                    if (sc.PostQ[op.P] == -1)
                    {
                        sc.PostState[op.P] = stepCache!.Advance(sc.PreState[op.P], op.M, true);
                        sc.PostQ[op.P] = 0;
                    }
                    int curQ = sc.PostQ[op.P];
                    if (op.Q >= curQ)
                    {
                        var st = sc.PostState[op.P];
                        while (curQ < op.Q)
                        {
                            st = stepCache!.Advance(st, op.M, false);
                            curQ++;
                        }
                        sc.PostState[op.P] = st;
                        sc.PostQ[op.P] = curQ;
                        simRes = st;
                    }
                    else
                    {
                        var st = stepCache!.Advance(sc.PreState[op.P], op.M, true);
                        for (int qq = 0; qq < op.Q; qq++)
                            st = stepCache.Advance(st, op.M, false);
                        simRes = st;
                    }
                }

                int i2 = simRes.Idx;
                if (simRes.HitEnd || i2 >= scanEndIdx) continue;

                int got2 = node.Got + simRes.Got;
                int fpts2 = node.Fpts + simRes.Flt;
                ulong fmk2 = quotaMode ? MergeQuota(node.Fmk, simRes.Fmk, quotaReqs!) : 0UL;
                int need2 = NeedDraws(i2, fmk2, got2);
                int hc2 = HcFromNeed(need2);
                int f2Next = ncost + hc2;
                if (f2Next > costLimit) continue;

                int nfields = node.Fields + op.P + 1 + op.Q;
                var nextSegs = new SegLink(op, node.Segs, (node.Segs?.Count ?? 0) + 1);
                outList.Add((f2Next, new ArNode(ncost, nfields, i2, nextI14, 0, got2, fpts2, fmk2, nextSegs, nextS14)));
            }
        }

        var batch = new List<ArNode>(BatchSize);
        var batchOutputs = new List<(int F2, ArNode Node)>[BatchSize];
        for (int b = 0; b < BatchSize; b++) batchOutputs[b] = new List<(int, ArNode)>(32);
        var mainScratch = new ArWorkerScratch(segMax);
        int maxDeg = Math.Max(1, Environment.ProcessorCount - 2);
        var parallelOpts = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = maxDeg };
        int phase2Pops = 0;
        int nextProgressPop = 5000;

        while (runPhase2 && !cancelled && pq!.Count > 0)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            pq.TryPeek(out _, out var topPrio);
            int curF = topPrio.F2;
            if (best.HasValue && curF > best.Value.Cost + margin)
            {
                exact = true;
                break;
            }

            batch.Clear();
            ArNode lastPopped = default;
            while (pq.Count > 0 && batch.Count < BatchSize)
            {
                pq.TryPeek(out _, out var peekPrio);
                if (peekPrio.F2 != curF) break;
                var node = pq.Dequeue();
                bool isGoal = quotaMode ? node.Fmk == quotaTarget : node.Got >= targetN;
                if (isGoal)
                {
                    var matSegs = SegLink.Materialize(node.Segs);
                    if (!emittedKeys.Add(SegKey(matSegs))) continue;
                    var planRec = BuildPlanRecord(node.Cost, matSegs);
                    foundPlans.Add(planRec);
                    if (!best.HasValue || IsBetterPlan(node.Cost, node.Fields, node.CurIdx, best.Value))
                        best = (node.Cost, node.Fields, matSegs, node.CurIdx);
                    onPlanFound?.Invoke(planRec);
                    if (best.HasValue && curF > best.Value.Cost + margin)
                    {
                        exact = true;
                        break;
                    }
                    continue;
                }
                if (node.Cost >= maxFields) continue;
                if (node.CurIdx > hiIdx) continue;

                pops += 1;
                phase2Pops += 1;
                if (phase2Pops > nodeBudget) { budgetExceeded = true; break; }
                lastPopped = node;

                if (quotaMode)
                {
                    bool feasible = true;
                    for (int k = 0; k < fwN; k++)
                    {
                        int cur = (int)((node.Fmk >> (k * 4)) & 0xFUL);
                        int rem = quotaReqs![k] - cur;
                        if (rem > 0 && fwIdx[k].Count - BisectRight(fwIdx[k], node.CurIdx) < rem)
                        {
                            feasible = false;
                            break;
                        }
                    }
                    if (!feasible) continue;
                }
                else
                {
                    int remCnt = pidxTarget.Count - BisectRight(pidxTarget, node.CurIdx);
                    if (remCnt < targetN - node.Got) continue;
                }
                batch.Add(node);
            }

            if (progress != null && pops >= nextProgressPop)
            {
                progress.Report(new SearchProgress("search", pops, best?.Cost, best?.EndIdx, lastPopped.Got, lastPopped.Fpts, fwN));
                nextProgressPop = pops + 5000;
            }
            if (exact || budgetExceeded) break;
            if (batch.Count == 0) continue;

            int costLimit = best.HasValue ? Math.Min(maxFields, best.Value.Cost + margin) : maxFields;
            if (batch.Count >= ParallelThreshold && maxDeg > 1)
            {
                try
                {
                    Parallel.For(0, batch.Count, parallelOpts,
                        () => new ArWorkerScratch(segMax),
                        (b, _, scratch) =>
                        {
                            var outList = batchOutputs[b];
                            outList.Clear();
                            ExpandArNode(batch[b], costLimit, scratch, outList);
                            return scratch;
                        },
                        _ => { });
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
            }
            else
            {
                for (int b = 0; b < batch.Count; b++)
                {
                    var outList = batchOutputs[b];
                    outList.Clear();
                    ExpandArNode(batch[b], costLimit, mainScratch, outList);
                }
            }

            int mergeLimit = best.HasValue ? Math.Min(maxFields, best.Value.Cost + margin) : maxFields;
            for (int b = 0; b < batch.Count; b++)
            {
                var outList = batchOutputs[b];
                for (int j = 0; j < outList.Count; j++)
                {
                    var (f2Next, nextNode) = outList[j];
                    if (f2Next > mergeLimit) continue;

                    int ncost = nextNode.Cost;
                    int got2 = nextNode.Got;
                    var key2 = (nextNode.CurIdx, nextNode.CurI14, nextNode.Segs!.Seg.Q == -1);
                    if (usePackedDom)
                    {
                        int gCap = got2 >= targetN ? targetN : got2;
                        ushort ucost = (ushort)ncost;
                        if (visitedPacked!.TryGetValue(key2, out ulong packed))
                        {
                            if (ucost >= (ushort)((packed >> (gCap * 16)) & 0xFFFFUL)) continue;
                            for (int g = gCap; g >= 0; g--)
                            {
                                int shift = g * 16;
                                if (ucost < (ushort)((packed >> shift) & 0xFFFFUL))
                                    packed = (packed & ~(0xFFFFUL << shift)) | ((ulong)ucost << shift);
                                else
                                    break;
                            }
                            visitedPacked[key2] = packed;
                        }
                        else
                        {
                            ulong np = ulong.MaxValue;
                            for (int g = 0; g <= gCap; g++)
                            {
                                int shift = g * 16;
                                np = (np & ~(0xFFFFUL << shift)) | ((ulong)ucost << shift);
                            }
                            visitedPacked[key2] = np;
                        }
                    }
                    else if (useFastDom)
                    {
                        int gCap = got2 >= targetN ? targetN : got2;
                        ushort ucost = (ushort)ncost;
                        if (visitedFast!.TryGetValue(key2, out var bestCosts))
                        {
                            if (ucost >= bestCosts[gCap]) continue;
                            for (int g = gCap; g >= 0 && ucost < bestCosts[g]; g--)
                                bestCosts[g] = ucost;
                        }
                        else
                        {
                            var arr = new ushort[targetN + 1];
                            for (int g = 0; g <= gCap; g++) arr[g] = ucost;
                            for (int g = gCap + 1; g <= targetN; g++) arr[g] = ushort.MaxValue;
                            visitedFast[key2] = arr;
                        }
                    }
                    else
                    {
                        var cand = new ParetoEntry(got2, nextNode.Fpts, nextNode.Fmk, ncost, nextNode.CurIdx);
                        if (visited!.TryGetValue(key2, out var paras))
                        {
                            bool dominated = false;
                            for (int pi = 0; pi < paras.Count; pi++)
                            {
                                if (paras[pi].Dominates(cand, qCount)) { dominated = true; break; }
                            }
                            if (dominated) continue;
                            int write = 0;
                            for (int pi = 0; pi < paras.Count; pi++)
                            {
                                var v = paras[pi];
                                if (!cand.Dominates(v, qCount)) paras[write++] = v;
                            }
                            if (write < paras.Count) paras.RemoveRange(write, paras.Count - write);
                            paras.Add(cand);
                        }
                        else
                        {
                            visited[key2] = [cand];
                        }
                    }

                    pq!.Enqueue(nextNode, (f2Next, ncost, nextNode.Fields, -nextNode.CurIdx));
                }
            }
        }
        if (runPhase2 && !cancelled && !budgetExceeded && best.HasValue)
            exact = true;

        if (!best.HasValue)
        {
            if (cancelled)
                return new AutoRouteResult { Ok = false, Cancelled = true, Msg = "已取消演算", Pops = pops, Gated = gated, ModelConfidence = model.Confidence, ElapsedSeconds = sw.Elapsed.TotalSeconds };
            string fwHint = fwN > 0 ? $" 命中筛选词[{string.Join(", ", fw.Select(x => x.DisplayText))}]且" : "";
            return new AutoRouteResult
            {
                Ok = false,
                Msg = $"体力石上限 {maxFields} 内未找到{fwHint}路线(可加大体力石上限/调整条件)",
                Pops = pops,
                Gated = gated,
                ModelConfidence = model.Confidence,
                ElapsedSeconds = sw.Elapsed.TotalSeconds,
            };
        }

        var orderedPlans = foundPlans
            .OrderBy(x => x.Cost)
            .ThenBy(x => x.Fields)
            .ThenByDescending(x => x.EndIdx);
        var plans = collectPlans > 0 ? orderedPlans.Take(collectPlans).ToList() : orderedPlans.ToList();
        var topPlan = plans[0];
        progress?.Report(new SearchProgress("done", pops, topPlan.Cost, topPlan.EndIdx));

        return new AutoRouteResult
        {
            Ok = true,
            Cancelled = cancelled,
            Cost = topPlan.Cost,
            Fields = topPlan.Fields,
            Segs = topPlan.Segs,
            EndIdx = topPlan.EndIdx,
            Hits = topPlan.Hits,
            MapMeta = topPlan.MapMeta,
            Plans = plans,
            Optimal = exact && !cancelled,
            Pops = pops,
            ModelConfidence = model.Confidence,
            Gated = gated,
            AnchorIdx18 = idx0,
            AnchorIdx14 = idx14_0,
            AnchorFloor = floor0,
            AnchorMap = map0,
            ElapsedSeconds = sw.Elapsed.TotalSeconds,
        };
    }

    public AutoRouteResult AutoPlan(
        RngState s18,
        int idx0,
        int targetN = 1,
        int pMin = 12,
        int segMax = 20,
        IEnumerable<int>? multSet = null,
        int maxFields = 200,
        int popBudget = 20000,
        int collectPlans = 5,
        string? filterWords = null,
        IProgress<SearchProgress>? progress = null,
        CancellationToken ct = default,
        Action<AutoPlanRecord>? onPlanFound = null,
        string? quotaSpec = null,
        (uint[] Ws, ushort[] VvAll, List<CandidatePoint> ScanFull)? precomputed = null,
        bool skipNextP = false)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var quotaItems = !string.IsNullOrWhiteSpace(quotaSpec)
            ? ParseQuotaItems(quotaSpec, 1)
            : ParseQuotaItems(filterWords, Math.Max(1, targetN));
        bool quotaMode = quotaItems.Count > 0;
        var fw = quotaMode ? quotaItems.Select(x => x.Item).ToList() : ParseFilterItems(filterWords);
        int fwN = fw.Count;
        int[]? quotaReqs = quotaMode ? quotaItems.Select(x => x.Req).ToArray() : null;
        ulong quotaTarget = quotaMode ? PackQuotaTarget(quotaReqs!) : 0UL;
        int qCount = quotaMode ? fwN : 0;
        bool useWhitelist = !quotaMode && fwN > 0;
        if (segMax <= pMin)
            return new AutoRouteResult { Ok = false, Msg = $"seg_max({segMax}) 必须 > p_min({pMin})" };
        if (!quotaMode && targetN <= 0)
            return new AutoRouteResult { Ok = false, Msg = "目标数量必须 ≥ 1" };

        var mset = (multSet ?? [1, 2, 3, 4, 5]).Where(m => m >= 1 && m <= 5).Distinct().Order().ToArray();
        if (mset.Length == 0)
            return new AutoRouteResult { Ok = false, Msg = "倍率集合为空" };

        int SegCap(int p) => segMax + (p >= 14 ? 1 : 0);
        var segOpts = new List<SegSpec>();
        for (int p = pMin; p <= segMax; p++)
        {
            int qMax = SegCap(p) - p;
            for (int q = 0; q < qMax; q++)
                foreach (int m in mset)
                    segOpts.Add(new SegSpec(p, q, m));
        }
        for (int p = 1; p <= segMax; p++)
            foreach (int m in mset)
                segOpts.Add(new SegSpec(p, -1, m));
        segOpts.Sort((a, b) =>
        {
            int c = a.M.CompareTo(b.M);
            if (c != 0) return c;
            c = a.P.CompareTo(b.P);
            return c != 0 ? c : a.Q.CompareTo(b.Q);
        });
        static bool OkSeq(int prevQ, int curQ) => !(prevQ == -1 && curQ == -1);

        int scan = maxFields * (segMax + 1) * 18 + 200;
        var (ws, vvAll, scanFull) = precomputed ?? PrecomputeStream(s18, idx0, scan);
        int baseIdx = idx0 + 1;
        int n1 = vvAll.Length;

        var fwIdx = Enumerable.Range(0, fwN).Select(_ => new List<int>()).ToArray();
        var maskA = new ushort[n1];
        var pidxWhitelist = new List<int>();
        foreach (var pt in scanFull)
        {
            int mk = FwMaskOf(pt.Jpos, pt.NameJa, pt.Lid, fw);
            if (mk == 0) continue;
            int o = pt.Jpos - baseIdx;
            if (o >= 0 && o < n1) maskA[o] = quotaMode ? (ushort)mk : (ushort)1;
            pidxWhitelist.Add(pt.Jpos);
            for (int k = 0; k < fwN; k++)
                if (((mk >> k) & 1) != 0) fwIdx[k].Add(pt.Jpos);
        }

        var pidxSsrFull = scanFull.Where(p => p.IsSsr).Select(p => p.Jpos).ToList();
        var pidxTarget = useWhitelist ? pidxWhitelist : pidxSsrFull;

        if (quotaMode)
        {
            var miss = new List<string>();
            for (int k = 0; k < fwN; k++)
                if (fwIdx[k].Count < quotaReqs![k]) miss.Add($"{fw[k].DisplayText}:{quotaReqs[k]}(仅{fwIdx[k].Count}个)");
            if (miss.Count > 0)
                return new AutoRouteResult { Ok = false, Msg = $"当前体力石上限内，配额 [{string.Join(", ", miss)}] 数量不足 — 请加大体力石上限或调整筛选词" };
        }
        else if (pidxTarget.Count < targetN)
        {
            string poolName = useWhitelist ? $"筛选词[{string.Join(", ", fw.Select(x => x.DisplayText))}]" : "SSR/专属";
            return new AutoRouteResult { Ok = false, Msg = $"当前体力石上限内仅找到 {pidxTarget.Count} 个{poolName}，不足目标 {targetN} 个 — 请加大体力石上限或调整条件" };
        }

        var pts = scanFull;
        int hiIdx = pts.Count > 0 ? pts[^1].Jpos + 40 : idx0;
        var pidx = pts.Select(p => p.Jpos).ToList();
        int segCapMax = segMax + 1;
        int minMult = mset[0];
        long bestRateNum = 1;
        long bestRateDen = 1;
        foreach (int m in mset)
        {
            int dpr = 6 * m;
            int winLen = Math.Min(n1, dpr * 3);
            int mHit = 0, cHit = 0;
            for (int i = 0; i < n1; i++)
            {
                if (vvAll[i] < 500) cHit++;
                if (i >= winLen && vvAll[i - winLen] < 500) cHit--;
                if (cHit > mHit) mHit = cHit;
            }
            int rM = Math.Min(18 * m, dpr + 2 * mHit);
            if (m == mset[0] || (long)rM * bestRateDen > bestRateNum * m)
            {
                bestRateNum = rM;
                bestRateDen = m;
            }
        }
        long maxDrawsPerCostNum = (long)segCapMax * bestRateNum;

        int NeedDraws(int curIdx, ulong fmk, int tgt)
        {
            int nd = 0;
            if (quotaMode)
            {
                for (int k = 0; k < fwN; k++)
                {
                    int cur = (int)((fmk >> (k * 4)) & 0xFUL);
                    int rem = quotaReqs![k] - cur;
                    if (rem <= 0) continue;
                    var lst = fwIdx[k];
                    int b = BisectRight(lst, curIdx) + rem - 1;
                    if (b < lst.Count) nd = Math.Max(nd, lst[b] - curIdx);
                }
            }
            else if (targetN > tgt)
            {
                int b2 = BisectRight(pidxTarget, curIdx) + (targetN - tgt) - 1;
                if (b2 < pidxTarget.Count) nd = Math.Max(nd, pidxTarget[b2] - curIdx);
            }
            return nd;
        }
        int HcFromNeed(int nd) => nd <= 0 ? 0 : (int)Math.Max(minMult, (nd * bestRateDen + maxDrawsPerCostNum - 1) / maxDrawsPerCostNum);

        (int EndIdx, List<RawHit> Hits) ReplayAp(List<SegSpec> segs)
        {
            int i2 = idx0;
            var hits = new List<RawHit>();
            for (int segIdx = 0; segIdx < segs.Count; segIdx++)
            {
                var sg = segs[segIdx];
                int rounds = sg.P + 1 + sg.Q;
                for (int rnd = 0; rnd < rounds; rnd++)
                {
                    string tag; int bat; int rate;
                    if (rnd < sg.P) { tag = "N前"; bat = rnd + 1; rate = 100; }
                    else if (rnd == sg.P) { tag = "BOSS"; bat = 1; rate = 500; }
                    else { tag = "N后"; bat = rnd - sg.P; rate = 100; }
                    int draws = 6 * sg.M;
                    for (int k = 0; k < draws; k++)
                    {
                        i2 += 1;
                        int o = i2 - baseIdx;
                        if (o >= n1) return (i2, hits);
                        int v = vvAll[o];
                        if (v >= rate) continue;
                        if (o + 1 >= n1) return (i2 + 1, hits);
                        int ii = i2;
                        i2 += 1;
                        int gv = vvAll[o + 1];
                        int? fv = null;
                        if (!IsOwn(gv))
                        {
                            if (o + 2 >= n1) return (i2 + 1, hits);
                            i2 += 1;
                            fv = RngState.Range(ws[o + 2], 0, FamRange(gv));
                        }
                        hits.Add(new RawHit(segIdx + 1, tag, bat, k / sg.M, ii, v, gv, fv));
                    }
                }
            }
            return (i2, hits);
        }

        List<int> JudgesOf(int start, int p, int q, int m)
        {
            int i2 = start;
            var jd = new List<int>();
            int rounds = p + 1 + q;
            for (int rnd = 0; rnd < rounds; rnd++)
            {
                int rate = rnd != p ? 100 : 500;
                int draws = 6 * m;
                for (int k = 0; k < draws; k++)
                {
                    i2 += 1;
                    int o = i2 - baseIdx;
                    if (o >= n1) return jd;
                    jd.Add(i2);
                    if (vvAll[o] < rate)
                    {
                        i2 += 1;
                        int gv = RngState.Range(ws[Math.Min(o + 1, n1 - 1)], 0, 10000);
                        if (!IsOwn(gv)) i2 += 1;
                    }
                }
            }
            return jd;
        }

        (int P, int M)? MinNextP(int ei, int xt)
        {
            var cands = new List<(int P, int M)>();
            foreach (int m in mset)
            {
                for (int p = pMin; p <= segMax; p++)
                {
                    var jd = JudgesOf(ei, p, 0, m);
                    if (jd.Contains(xt)) { cands.Add((p, m)); break; }
                }
            }
            if (cands.Count == 0) return null;
            return cands.OrderBy(x => x.P).ThenBy(x => x.M).First();
        }

        AutoPlanRecord BuildApPlanRecord(int cost, int fields, List<SegSpec> segs)
        {
            var (er, hr) = ReplayAp(segs);
            var hitSet = hr.Select(h => h.Jpos).ToHashSet();
            var spts = pts.Where(p => p.IsSsr && p.Jpos <= er && !hitSet.Contains(p.Jpos))
                          .Select(p => new SwallowedPoint(p.Jpos, p.NameJa, p.Lid)).ToList();
            var hitCounts = new int[fwN];
            int totalMatched = 0;
            foreach (var h in hr)
            {
                var (lid, nm, _, _) = Resolve(h.Gv, h.Fv, "ja");
                int mk = FwMaskOf(h.Jpos, nm, lid, fw);
                if (mk != 0) totalMatched++;
                for (int k = 0; k < fwN; k++)
                    if (((mk >> k) & 1) != 0) hitCounts[k]++;
            }
            var fwOk = new List<(string, bool)>(fwN);
            for (int k = 0; k < fwN; k++)
            {
                if (quotaMode)
                    fwOk.Add(($"{fw[k].DisplayText}:{quotaReqs![k]}", hitCounts[k] >= quotaReqs[k]));
                else
                    fwOk.Add((fw[k].DisplayText, hitCounts[k] > 0));
            }
            var nextCand = skipNextP ? null : scanFull.FirstOrDefault(p => p.IsSsr && p.Jpos > er);
            int? nextX = nextCand?.Jpos;
            (int, int)? nextP = (!skipNextP && nextX.HasValue) ? MinNextP(er, nextX.Value) : null;

            return new AutoPlanRecord
            {
                Cost = cost,
                Fields = fields,
                Segs = segs,
                EndIdx = er,
                Hits = hr,
                Swallowed = spts.Count > 0,
                SwallowedPts = spts,
                Fmatch = totalMatched,
                FwOk = fwOk,
                NextX = nextX,
                NextP = nextP,
            };
        }

        int QuotaGain(ulong cur, ulong add)
        {
            int gain = 0;
            for (int k = 0; k < fwN; k++)
            {
                int shift = k * 4;
                int ca = (int)((cur >> shift) & 0xFUL);
                int cb = (int)((add >> shift) & 0xFUL);
                int s = ca + cb;
                if (s > quotaReqs![k]) s = quotaReqs[k];
                gain += s - ca;
            }
            return gain;
        }

        // Multi-variant greedy for tight upper bound
        (int Cost, int Fields, List<SegSpec> Segs, int EndIdx)? best = null;
        for (int variant = 0; variant < 6; variant++)
        {
            int gi = idx0, gtg = 0, gcost = 0, gfields = 0;
            ulong gfmk = 0;
            var gsegs = new List<SegSpec>();
            for (int guard = 0; guard < 60 && (quotaMode ? gfmk != quotaTarget : gtg < targetN); guard++)
            {
                SegSpec? bestOp = null;
                (int, int, int, int) bestScore = default;
                int bI2 = 0, bSsr = 0;
                ulong bMk = 0;
                foreach (var op in segOpts)
                {
                    if (gsegs.Count > 0 && !OkSeq(gsegs[^1].Q, op.Q)) continue;
                    if (gcost + op.M > maxFields) continue;
                    var (i2, ssr2, _, mk2) = SimFast(gi, op.P, op.Q, op.M, vvAll, ws, maskA, n1, baseIdx, useWhitelist, quotaReqs);
                    int ahead = BisectRight(pidx, i2);
                    int addCov = quotaMode ? QuotaGain(gfmk, mk2) : 0;
                    int ssrCap = quotaMode ? addCov : Math.Min(ssr2, targetN - gtg);
                    var score = variant switch
                    {
                        0 => (ssrCap, addCov, ahead, -op.M),
                        1 => (addCov, ssrCap, ahead, -op.M),
                        2 => (ahead, addCov, ssrCap, -op.M),
                        3 => (addCov, ahead, -op.M, 0),
                        4 => (ssrCap, addCov, op.M, ahead),
                        _ => (addCov, op.M, ahead, 0),
                    };
                    if (bestOp == null || score.CompareTo(bestScore) > 0)
                    {
                        bestOp = op; bestScore = score; bI2 = i2; bSsr = ssr2; bMk = mk2;
                    }
                }
                if (bestOp == null) break;
                gsegs.Add(bestOp);
                gi = bI2; gtg += bSsr;
                if (quotaMode) gfmk = MergeQuota(gfmk, bMk, quotaReqs!);
                gcost += bestOp.M; gfields += bestOp.P + 1 + bestOp.Q;
            }
            if (quotaMode ? gfmk == quotaTarget : gtg >= targetN)
            {
                if (!best.HasValue || gcost < best.Value.Cost || (gcost == best.Value.Cost && (gfields < best.Value.Fields || (gfields == best.Value.Fields && gi > best.Value.EndIdx))))
                    best = (gcost, gfields, gsegs, gi);
            }
        }

        progress?.Report(new SearchProgress("greedy", 0, best?.Cost, best?.EndIdx));

        const int BatchSize = 256;
        const int ParallelThreshold = 32;
        var pq = new PriorityQueue<ApNode, (int F2, int Cost, int Fields, int NegIdx)>(4096);
        int startNeed = NeedDraws(idx0, 0, 0);
        int startHc = HcFromNeed(startNeed);
        if (startHc <= maxFields)
            pq.Enqueue(new ApNode(0, 0, idx0, 0, 0, 0, null), (startHc, 0, 0, -idx0));
        bool useFastDom = !quotaMode && targetN <= 32 && maxFields < ushort.MaxValue;
        bool usePackedDom = useFastDom && targetN <= 3;
        var visitedPacked = usePackedDom ? new Dictionary<(int, bool), ulong>(4096) : null;
        if (visitedPacked != null) visitedPacked[(idx0, false)] = 0xFFFFFFFFFFFF0000UL;
        var visitedFast = (useFastDom && !usePackedDom) ? new Dictionary<(int, bool), ushort[]>(4096) : null;
        if (visitedFast != null)
        {
            var initArr = new ushort[targetN + 1];
            Array.Fill(initArr, ushort.MaxValue);
            initArr[0] = 0;
            visitedFast[(idx0, false)] = initArr;
        }
        var visited = useFastDom ? null : new Dictionary<(int, bool), List<ParetoEntry>> { [(idx0, false)] = [new ParetoEntry(0, 0, 0, 0, idx0)] };
        var stepCache = new RoundStepCache(this, idx0, baseIdx, n1, vvAll, maskA, useWhitelist, quotaReqs);
        stepCache.EnsureSlots(mset);
        var foundPlans = new List<AutoPlanRecord>();
        int pops = 0;
        bool exact = false;
        bool budgetExceeded = false;
        bool cancelled = false;
        int margin = collectPlans == 1 ? 0 : 2;

        void ExpandApNode(ApNode node, int costLimit, ApWorkerScratch sc, List<(int F2, ApNode Node)> outList)
        {
            int prevQ = node.Segs != null ? node.Segs.Seg.Q : int.MinValue;
            int lastM = -1;
            int preComputed = 0;

            foreach (var op in segOpts)
            {
                if (prevQ != int.MinValue && !OkSeq(prevQ, op.Q)) continue;
                int ncost = node.Cost + op.M;
                if (ncost > costLimit) break;
                int nfields = node.Fields + op.P + 1 + op.Q;

                if (op.M != lastM)
                {
                    lastM = op.M;
                    preComputed = 0;
                    sc.PreState[0] = new SimState(node.CurIdx, 0, 0, 0, false);
                    Array.Fill(sc.PostQ, -1);
                }
                while (preComputed < op.P)
                {
                    sc.PreState[preComputed + 1] = stepCache.Advance(sc.PreState[preComputed], op.M, false);
                    preComputed++;
                }
                SimState simRes;
                if (op.Q == -1)
                {
                    simRes = sc.PreState[op.P];
                }
                else
                {
                    if (sc.PostQ[op.P] == -1)
                    {
                        sc.PostState[op.P] = stepCache.Advance(sc.PreState[op.P], op.M, true);
                        sc.PostQ[op.P] = 0;
                    }
                    int curQ = sc.PostQ[op.P];
                    if (op.Q >= curQ)
                    {
                        var st = sc.PostState[op.P];
                        while (curQ < op.Q)
                        {
                            st = stepCache.Advance(st, op.M, false);
                            curQ++;
                        }
                        sc.PostState[op.P] = st;
                        sc.PostQ[op.P] = curQ;
                        simRes = st;
                    }
                    else
                    {
                        var st = stepCache.Advance(sc.PreState[op.P], op.M, true);
                        for (int qq = 0; qq < op.Q; qq++)
                            st = stepCache.Advance(st, op.M, false);
                        simRes = st;
                    }
                }

                int i2 = simRes.Idx;
                if (simRes.HitEnd || i2 >= baseIdx + n1) continue;
                int got2 = node.Got + simRes.Got;
                int fpts2 = node.Fpts + simRes.Flt;
                ulong fmk2 = quotaMode ? MergeQuota(node.Fmk, simRes.Fmk, quotaReqs!) : 0UL;
                int need2 = NeedDraws(i2, fmk2, got2);
                int hc2 = HcFromNeed(need2);
                int f2Next = ncost + hc2;
                if (f2Next > costLimit) continue;

                var nextSegs = new SegLink(op, node.Segs, (node.Segs?.Count ?? 0) + 1);
                outList.Add((f2Next, new ApNode(ncost, nfields, i2, got2, fpts2, fmk2, nextSegs)));
            }
        }

        var batch = new List<ApNode>(BatchSize);
        var batchOutputs = new List<(int F2, ApNode Node)>[BatchSize];
        for (int b = 0; b < BatchSize; b++) batchOutputs[b] = new List<(int, ApNode)>(32);
        var mainScratch = new ApWorkerScratch(segMax);
        int maxDeg = Math.Max(1, Environment.ProcessorCount - 2);
        var parallelOpts = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = maxDeg };
        int nextProgressPop = 10000;

        while (!cancelled && popBudget > 0 && pq.Count > 0)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            pq.TryPeek(out _, out var topPrio);
            int curF = topPrio.F2;
            if (best.HasValue && curF > best.Value.Cost + margin) { exact = true; break; }

            batch.Clear();
            ApNode lastPopped = default;
            while (pq.Count > 0 && batch.Count < BatchSize)
            {
                pq.TryPeek(out _, out var peekPrio);
                if (peekPrio.F2 != curF) break;
                var node = pq.Dequeue();
                bool isGoal = quotaMode ? node.Fmk == quotaTarget : node.Got >= targetN;
                if (isGoal)
                {
                    var matSegs = SegLink.Materialize(node.Segs);
                    if (!best.HasValue || node.Cost < best.Value.Cost || (node.Cost == best.Value.Cost && (node.Fields < best.Value.Fields || (node.Fields == best.Value.Fields && node.CurIdx > best.Value.EndIdx))))
                        best = (node.Cost, node.Fields, matSegs, node.CurIdx);
                    var planRec = BuildApPlanRecord(node.Cost, node.Fields, matSegs);
                    foundPlans.Add(planRec);
                    onPlanFound?.Invoke(planRec);
                    if (best.HasValue && curF > best.Value.Cost + margin) { exact = true; break; }
                    continue;
                }
                if (node.Cost >= maxFields) continue;
                if (node.CurIdx > hiIdx) continue;
                pops += 1;
                if (pops > popBudget) { budgetExceeded = true; break; }
                lastPopped = node;

                if (quotaMode)
                {
                    bool feasible = true;
                    for (int k = 0; k < fwN; k++)
                    {
                        int cur = (int)((node.Fmk >> (k * 4)) & 0xFUL);
                        int rem = quotaReqs![k] - cur;
                        if (rem > 0 && fwIdx[k].Count - BisectRight(fwIdx[k], node.CurIdx) < rem)
                        {
                            feasible = false;
                            break;
                        }
                    }
                    if (!feasible) continue;
                }
                else
                {
                    if (pidxTarget.Count - BisectRight(pidxTarget, node.CurIdx) < targetN - node.Got) continue;
                }
                batch.Add(node);
            }

            if (progress != null && pops >= nextProgressPop)
            {
                progress.Report(new SearchProgress("search", pops, best?.Cost, best?.EndIdx, lastPopped.Got, lastPopped.Fpts, fwN));
                nextProgressPop = pops + 10000;
            }
            if (exact || budgetExceeded) break;
            if (batch.Count == 0) continue;

            int costLimit = best.HasValue ? Math.Min(maxFields, best.Value.Cost + margin) : maxFields;
            if (batch.Count >= ParallelThreshold && maxDeg > 1)
            {
                try
                {
                    Parallel.For(0, batch.Count, parallelOpts,
                        () => new ApWorkerScratch(segMax),
                        (b, _, scratch) =>
                        {
                            var outList = batchOutputs[b];
                            outList.Clear();
                            ExpandApNode(batch[b], costLimit, scratch, outList);
                            return scratch;
                        },
                        _ => { });
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
            }
            else
            {
                for (int b = 0; b < batch.Count; b++)
                {
                    var outList = batchOutputs[b];
                    outList.Clear();
                    ExpandApNode(batch[b], costLimit, mainScratch, outList);
                }
            }

            int mergeLimit = best.HasValue ? Math.Min(maxFields, best.Value.Cost + margin) : maxFields;
            for (int b = 0; b < batch.Count; b++)
            {
                var outList = batchOutputs[b];
                for (int j = 0; j < outList.Count; j++)
                {
                    var (f2Next, nextNode) = outList[j];
                    if (f2Next > mergeLimit) continue;

                    int ncost = nextNode.Cost;
                    int got2 = nextNode.Got;
                    var key2 = (nextNode.CurIdx, nextNode.Segs!.Seg.Q == -1);
                    if (usePackedDom)
                    {
                        int gCap = got2 >= targetN ? targetN : got2;
                        ushort ucost = (ushort)ncost;
                        if (visitedPacked!.TryGetValue(key2, out ulong packed))
                        {
                            if (ucost >= (ushort)((packed >> (gCap * 16)) & 0xFFFFUL)) continue;
                            for (int g = gCap; g >= 0; g--)
                            {
                                int shift = g * 16;
                                if (ucost < (ushort)((packed >> shift) & 0xFFFFUL))
                                    packed = (packed & ~(0xFFFFUL << shift)) | ((ulong)ucost << shift);
                                else
                                    break;
                            }
                            visitedPacked[key2] = packed;
                        }
                        else
                        {
                            ulong np = ulong.MaxValue;
                            for (int g = 0; g <= gCap; g++)
                            {
                                int shift = g * 16;
                                np = (np & ~(0xFFFFUL << shift)) | ((ulong)ucost << shift);
                            }
                            visitedPacked[key2] = np;
                        }
                    }
                    else if (useFastDom)
                    {
                        int gCap = got2 >= targetN ? targetN : got2;
                        ushort ucost = (ushort)ncost;
                        if (visitedFast!.TryGetValue(key2, out var bestCosts))
                        {
                            if (ucost >= bestCosts[gCap]) continue;
                            for (int g = gCap; g >= 0 && ucost < bestCosts[g]; g--)
                                bestCosts[g] = ucost;
                        }
                        else
                        {
                            var arr = new ushort[targetN + 1];
                            for (int g = 0; g <= gCap; g++) arr[g] = ucost;
                            for (int g = gCap + 1; g <= targetN; g++) arr[g] = ushort.MaxValue;
                            visitedFast[key2] = arr;
                        }
                    }
                    else
                    {
                        var cand = new ParetoEntry(got2, nextNode.Fpts, nextNode.Fmk, ncost, nextNode.CurIdx);
                        if (visited!.TryGetValue(key2, out var paras))
                        {
                            bool dominated = false;
                            for (int pi = 0; pi < paras.Count; pi++)
                            {
                                if (paras[pi].Dominates(cand, qCount)) { dominated = true; break; }
                            }
                            if (dominated) continue;
                            int write = 0;
                            for (int pi = 0; pi < paras.Count; pi++)
                            {
                                var v = paras[pi];
                                if (!cand.Dominates(v, qCount)) paras[write++] = v;
                            }
                            if (write < paras.Count) paras.RemoveRange(write, paras.Count - write);
                            paras.Add(cand);
                        }
                        else
                        {
                            visited[key2] = [cand];
                        }
                    }

                    pq.Enqueue(nextNode, (f2Next, ncost, nextNode.Fields, -nextNode.CurIdx));
                }
            }
        }
        if (!cancelled && popBudget > 0 && !budgetExceeded && best.HasValue)
            exact = true;

        if (best.HasValue && !foundPlans.Any(p => p.Segs.SequenceEqual(best.Value.Segs)))
        {
            var greedyRec = BuildApPlanRecord(best.Value.Cost, best.Value.Fields, best.Value.Segs);
            foundPlans.Add(greedyRec);
            onPlanFound?.Invoke(greedyRec);
        }

        if (cancelled && foundPlans.Count == 0)
            return new AutoRouteResult { Ok = false, Cancelled = true, Msg = "已取消演算", Pops = pops, ElapsedSeconds = sw.Elapsed.TotalSeconds };

        if (!best.HasValue)
        {
            string msg = quotaMode
                ? $"体力石上限 {maxFields} 内未找到满足筛选配额[{string.Join(", ", Enumerable.Range(0, fwN).Select(k => $"{fw[k].DisplayText}:{quotaReqs![k]}"))}]的路线"
                : (useWhitelist
                    ? $"体力石上限 {maxFields} 内未找到 {targetN} 个命中[{string.Join(", ", fw.Select(x => x.DisplayText))}]的路线"
                    : $"体力石上限 {maxFields} 内未找到 {targetN} 个 SSR/专属（可加大预算）");
            return new AutoRouteResult { Ok = false, Msg = msg, Pops = pops, ElapsedSeconds = sw.Elapsed.TotalSeconds };
        }

        var sortedPlans = foundPlans
            .OrderBy(p => p.Cost)
            .ThenBy(p => p.Fields)
            .ThenByDescending(p => p.EndIdx)
            .ToList();
        var plans = collectPlans > 0 ? sortedPlans.Take(collectPlans).ToList() : sortedPlans;

        var (bEnd, bHits) = ReplayAp(best.Value.Segs);
        progress?.Report(new SearchProgress("done", pops, best.Value.Cost, bEnd));

        return new AutoRouteResult
        {
            Ok = true,
            Cancelled = cancelled,
            Cost = best.Value.Cost,
            Fields = best.Value.Segs.Sum(s => s.P + 1 + s.Q),
            Segs = best.Value.Segs,
            EndIdx = bEnd,
            Hits = bHits,
            Plans = plans,
            Optimal = exact && !cancelled,
            Pops = pops,
            ModelConfidence = "manual",
            Gated = false,
            AnchorIdx18 = idx0,
            ElapsedSeconds = sw.Elapsed.TotalSeconds,
        };
    }

    public TreeSearchResult DoSearch(
        RngState s18,
        int idx0,
        List<int> xArr,
        List<int> yArr,
        int z,
        int mult,
        string? want = null,
        CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (mult < 1 || mult > 5)
            return new TreeSearchResult { Ok = false, Msg = $"无效倍率 {mult} (可选 1..5)" };
        if (xArr.Count == 0 || yArr.Count == 0)
            return new TreeSearchResult { Ok = false, Msg = "x 或 y 为空" };

        while (xArr.Count < z) xArr.Add(xArr[^1]);
        while (yArr.Count < z) yArr.Add(yArr[^1]);
        xArr = xArr.Take(z).ToList();
        yArr = yArr.Take(z).ToList();

        for (int k = 0; k < z; k++)
            if (xArr[k] > yArr[k])
                return new TreeSearchResult { Ok = false, Msg = $"段{k + 1}: x({xArr[k]}) > y({yArr[k]})，请检查" };

        var filterItems = ParseFilterItems(want);

        (RngState S, int Idx, List<(int Bat, int Pos, int Jpos, int V, int Gv, int? Fv)> Hits) Simulate(int rate, RngState s, int idx, int n)
        {
            var hits = new List<(int, int, int, int, int, int?)>();
            for (int bat = 1; bat <= n; bat++)
            {
                for (int pos = 0; pos < 6; pos++)
                {
                    for (int rep = 0; rep < mult; rep++)
                    {
                        idx += 1; s = s.Fwd();
                        int v = RngState.Range(s.W, 0, 10000);
                        if (v >= rate) continue;
                        idx += 1; s = s.Fwd();
                        int gv = RngState.Range(s.W, 0, 10000);
                        int? fv = null;
                        if (!IsOwn(gv))
                        {
                            idx += 1; s = s.Fwd();
                            fv = RngState.Range(s.W, 0, FamRange(gv));
                        }
                        int jpos = idx - (fv.HasValue ? 2 : 1);
                        hits.Add((bat, pos, jpos, v, gv, fv));
                    }
                }
            }
            return (s, idx, hits);
        }

        var paths = new List<TreePathRecord>
        {
            new() { S = s18, Idx = idx0 },
        };

        for (int seg = 1; seg <= z; seg++)
        {
            if (ct.IsCancellationRequested)
                return new TreeSearchResult { Ok = false, Cancelled = true, Msg = "已取消搜索", ElapsedSeconds = sw.Elapsed.TotalSeconds };
            int xk = xArr[seg - 1], yk = yArr[seg - 1];
            var next = new List<TreePathRecord>();
            foreach (var p in paths)
            {
                if (ct.IsCancellationRequested)
                    return new TreeSearchResult { Ok = false, Cancelled = true, Msg = "已取消搜索", ElapsedSeconds = sw.Elapsed.TotalSeconds };
                var (curS, curI, hx) = Simulate(100, p.S, p.Idx, xk);
                var curHits = hx.Select(h => new RawHit(seg, "N", h.Bat, h.Pos, h.Jpos, h.V, h.Gv, h.Fv)).ToList();

                for (int n = xk; n <= yk; n++)
                {
                    if (n > xk)
                    {
                        var (s2, i2, h2) = Simulate(100, curS, curI, 1);
                        curS = s2; curI = i2;
                        foreach (var h in h2)
                            curHits.Add(new RawHit(seg, "N", n, h.Pos, h.Jpos, h.V, h.Gv, h.Fv));
                    }

                    RngState ss = curS;
                    int ii = curI;
                    var bh = new List<RawHit>();
                    for (int k = 0; k < 6 * mult; k++)
                    {
                        ii += 1; ss = ss.Fwd();
                        int bv = RngState.Range(ss.W, 0, 10000);
                        if (bv >= 500) continue;
                        ii += 1; ss = ss.Fwd();
                        int gv = RngState.Range(ss.W, 0, 10000);
                        int? fv = null;
                        if (!IsOwn(gv))
                        {
                            ii += 1; ss = ss.Fwd();
                            fv = RngState.Range(ss.W, 0, FamRange(gv));
                        }
                        int jpos = ii - (fv.HasValue ? 2 : 1);
                        bh.Add(new RawHit(seg, "B", 1, k / mult, jpos, bv, gv, fv));
                    }

                    var route = new List<int>(p.Route) { n };
                    var allH = new List<RawHit>(p.Hits.Count + curHits.Count);
                    allH.AddRange(p.Hits); allH.AddRange(curHits);
                    var allBh = new List<RawHit>(p.BossHits.Count + bh.Count);
                    allBh.AddRange(p.BossHits); allBh.AddRange(bh);

                    var rec = new TreePathRecord
                    {
                        S = ss,
                        Idx = ii,
                        Route = route,
                        Hits = allH,
                        BossHits = allBh,
                    };
                    next.Add(seg == z ? ComputeQuality(rec) : rec);
                }
            }
            paths = next;
        }

        if (filterItems.Count > 0)
        {
            paths = paths.Where(p => p.Hits.Concat(p.BossHits).Any(h => DropFilterOk(h, filterItems))).ToList();
        }

        paths.Sort((a, b) =>
        {
            int c = b.SsrCount.CompareTo(a.SsrCount); if (c != 0) return c;
            c = a.KthSsrBattle.CompareTo(b.KthSsrBattle); if (c != 0) return c;
            return b.TotalDrops.CompareTo(a.TotalDrops);
        });

        return new TreeSearchResult
        {
            Ok = true,
            Paths = paths,
            Mult = mult,
            YArr = yArr,
            AnchorIdx = idx0,
            ElapsedSeconds = sw.Elapsed.TotalSeconds,
        };
    }

    private TreePathRecord ComputeQuality(TreePathRecord p)
    {
        var pre = new int[p.Route.Count + 1];
        for (int i = 0; i < p.Route.Count; i++)
            pre[i + 1] = pre[i] + p.Route[i] + 1;

        int ssr = 0, sr = 0, r = 0;
        var ssrBattles = new List<int>();
        foreach (var h in p.Hits.Concat(p.BossHits).OrderBy(x => x.Jpos))
        {
            var (_, _, _, rk2) = Resolve(h.Gv, h.Fv, "ja");
            if (rk2 == "SSR通用" || rk2 == "SSR专属")
            {
                ssr += 1;
                int bat = h.Tag == "B"
                    ? pre[h.SegIdx - 1] + p.Route[h.SegIdx - 1] + 1
                    : pre[h.SegIdx - 1] + h.Battle;
                ssrBattles.Add(bat);
            }
            else if (rk2 == "SR") sr += 1;
            else r += 1;
        }
        ssrBattles.Sort();
        int kth = ssrBattles.Count > 0 ? ssrBattles[ssr - 1] : 0;

        return new TreePathRecord
        {
            S = p.S,
            Idx = p.Idx,
            Route = p.Route,
            Hits = p.Hits,
            BossHits = p.BossHits,
            SsrCount = ssr,
            SrCount = sr,
            RCount = r,
            KthSsrBattle = kth,
        };
    }

    public WordQueryResult WordQuery(
        RngState s18,
        int idx0,
        List<string> words,
        int maxStamina = 20000,
        int count = 1,
        CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var nameToLids = new Dictionary<string, List<int>>();
        foreach (var ab in _data.Abilities.Values)
        {
            foreach (string nm in _data.NamesAll(ab.Id))
            {
                if (!nameToLids.TryGetValue(nm, out var list))
                {
                    list = [];
                    nameToLids[nm] = list;
                }
                list.Add(ab.Id);
            }
        }
        nameToLids.TryAdd("专属", [ExclLid]);

        var wl = words.Where(w => nameToLids.ContainsKey(w)).Distinct().ToList();
        if (wl.Count == 0)
            return new WordQueryResult { Ok = false, Msg = "没有可查询的词条" };

        count = Math.Max(1, count);
        var lidToWordIndices = new Dictionary<int, List<int>>();
        for (int wi = 0; wi < wl.Count; wi++)
        {
            foreach (int l in nameToLids[wl[wi]])
            {
                if (!lidToWordIndices.TryGetValue(l, out var wlist))
                {
                    wlist = [];
                    lidToWordIndices[l] = wlist;
                }
                wlist.Add(wi);
            }
        }

        int scan = maxStamina * 130 + 400;
        int initCap = Math.Min(scan, 524288);
        var ws = new uint[initCap];
        var vv = new int[initCap];
        int generated = 0;
        RngState sGen = s18;

        bool Ensure(int needed)
        {
            if (needed > scan) needed = scan;
            if (needed <= generated) return true;
            if (needed > ws.Length)
            {
                int newLen = ws.Length;
                while (newLen < needed) newLen = Math.Min(scan, newLen * 2);
                Array.Resize(ref ws, newLen);
                Array.Resize(ref vv, newLen);
            }
            RngState s = sGen;
            for (int i = generated; i < needed; i++)
            {
                if ((i & 0xFFFF) == 0 && ct.IsCancellationRequested)
                {
                    sGen = s;
                    generated = i;
                    return false;
                }
                s = s.Fwd();
                uint w = s.W;
                ws[i] = w;
                vv[i] = RngState.Range10000(w);
            }
            sGen = s;
            generated = needed;
            return true;
        }

        int baseIdx = idx0 + 1;
        int n1 = scan;
        int ownThr = _ownThreshold;

        int SegNet(int cur)
        {
            int i2 = cur;
            for (int rnd = 0; rnd < 21; rnd++)
            {
                int rate = rnd != 20 ? 100 : 500;
                for (int k = 0; k < 6; k++)
                {
                    i2 += 1;
                    int o = i2 - baseIdx;
                    if (o >= n1) return i2;
                    if (o + 2 > generated && !Ensure(o + 65536)) return i2;
                    if (vv[o] < rate)
                    {
                        i2 += 1;
                        int go = o + 1;
                        if (go >= n1) go = n1 - 1;
                        int g2 = vv[go];
                        if (g2 < ownThr) i2 += 1;
                    }
                }
            }
            return i2;
        }

        int sample = Math.Min(maxStamina, 3000);
        int curPos = idx0;
        long total = 0;
        for (int k = 0; k < sample; k++)
        {
            if ((k & 0xFF) == 0 && ct.IsCancellationRequested)
                return new WordQueryResult { Ok = false, Cancelled = true, Msg = "已取消查询", ElapsedSeconds = sw.Elapsed.TotalSeconds };
            int nxt = SegNet(curPos);
            total += nxt - curPos;
            curPos = nxt;
        }
        double avgNet = total / (double)sample;

        var hitLid = new Dictionary<int, List<(int Jpos, int V, int Gv, int? Fv)>>();
        var wordCounts = new int[wl.Count];
        int remainingWords = wl.Count;
        int blockedUntil = -1;

        for (int i = 0; i < n1 - 2 && remainingWords > 0; i++)
        {
            if (i + 3 > generated)
            {
                if (!Ensure(i + 131072))
                    return new WordQueryResult { Ok = false, Cancelled = true, Msg = "已取消查询", ElapsedSeconds = sw.Elapsed.TotalSeconds };
            }
            if ((i & 0x3FFFF) == 0 && ct.IsCancellationRequested)
                return new WordQueryResult { Ok = false, Cancelled = true, Msg = "已取消查询", ElapsedSeconds = sw.Elapsed.TotalSeconds };

            int v = vv[i];
            if (v >= 500) continue;
            if (i <= blockedUntil) continue;

            int gv = vv[i + 1];
            bool isOwn = gv >= ownThr;
            if (v < 100)
                blockedUntil = i + (isOwn ? 1 : 2);

            int lid;
            int? fv;
            if (isOwn)
            {
                lid = ExclLid;
                fv = null;
            }
            else if (gv < 8800)
            {
                int f = RngState.Range23(ws[i + 2]);
                lid = 331000000 + f + 1;
                fv = f;
            }
            else if (gv < 9500)
            {
                int f = RngState.Range23(ws[i + 2]);
                lid = 331000100 + f + 1;
                fv = f;
            }
            else
            {
                int f = RngState.Range32(ws[i + 2]);
                lid = 331000200 + f + 1;
                fv = f;
            }

            if (!lidToWordIndices.TryGetValue(lid, out var wlist)) continue;
            if (!hitLid.TryGetValue(lid, out var list))
            {
                list = [];
                hitLid[lid] = list;
            }
            list.Add((idx0 + i + 1, v, gv, fv));
            for (int wi = 0; wi < wlist.Count; wi++)
            {
                int idxW = wlist[wi];
                if (++wordCounts[idxW] == count) remainingWords--;
            }
        }

        var entries = new List<WordQueryEntry>(wl.Count);
        foreach (string w in wl)
        {
            var lids = nameToLids[w];
            var pts = new List<(int Jpos, int V, int Gv, int? Fv)>();
            foreach (int l in lids)
                if (hitLid.TryGetValue(l, out var list)) pts.AddRange(list);
            pts.Sort((a, b) => a.Jpos.CompareTo(b.Jpos));
            var hitPoints = pts.Take(count).Select(p =>
            {
                int d = p.Jpos - idx0;
                int stam = (int)Math.Floor((d + avgNet - 1.0) / avgNet);
                return new WordHitPoint(p.Jpos, p.V, p.Gv, p.Fv, d, stam);
            }).ToList();
            entries.Add(new WordQueryEntry
            {
                QueryWord = w,
                Lids = lids,
                Hits = hitPoints,
                AvgNet = avgNet,
            });
        }

        return new WordQueryResult
        {
            Ok = true,
            AnchorIdx = idx0,
            AvgNet = avgNet,
            Sample = sample,
            Entries = entries,
            ElapsedSeconds = sw.Elapsed.TotalSeconds,
        };
    }

    public FloorBattlePlan ComputeFloorBattlePlan(List<FloorInfo> floors, int p, double a, double b, double? enc0 = null)
    {
        List<int> Sim(double t)
        {
            double carry = (enc0.HasValue && enc0.Value > 0) ? enc0.Value : t;
            var ks = new List<int>();
            foreach (var f in floors)
            {
                if (DarkTypesArr.Contains(GameData.NormType(f.Type)))
                {
                    double w = Math.Max(0.0, f.L);
                    int k = 0;
                    while (w >= carry && carry > 0)
                    {
                        w -= carry;
                        k += 1;
                        carry = t;
                    }
                    carry = Math.Max(0.0, carry - w);
                    ks.Add(k);
                }
                else
                {
                    int sOn = _data.SymbolsOf(f.Map).OnPath;
                    if (sOn > 0) carry = t;
                }
            }
            return ks;
        }

        var ksLo = Sim(b);
        var ksEx = Sim((a + b) / 2.0);
        var ksHi = Sim(a);
        var raw = new List<(FloorInfo F, int KLo, int KExp, int KHi, int PreLo, int PreExp, int PreHi, int CumLo, int CumExp, int CumHi, int MaxCap)>(floors.Count);
        int cLo = 0, cEx = 0, cHi = 0, di = 0;
        foreach (var f in floors)
        {
            if (DarkTypesArr.Contains(GameData.NormType(f.Type)))
            {
                int kLo = ksLo[di], kEx = ksEx[di], kHi = ksHi[di];
                int maxCap = FloorCap(f).Cap ?? p;
                raw.Add((f, kLo, kEx, kHi, cLo, cEx, cHi, cLo + kLo, cEx + kEx, cHi + kHi, maxCap));
                cLo += kLo; cEx += kEx; cHi += kHi;
                di += 1;
            }
            else if (f.Type == "MonsterHouse")
            {
                var (sOn, sTot) = _data.SymbolsOf(f.Map);
                int sHi = sTot > 0 ? sTot : sOn;
                raw.Add((f, sOn, sOn, sHi, cLo, cEx, cHi, cLo + sOn, cEx + sOn, cHi + sHi, sHi));
                cLo += sOn; cEx += sOn; cHi += sHi;
            }
            else
            {
                raw.Add((f, 0, 0, 0, cLo, cEx, cHi, cLo, cEx, cHi, 0));
            }
        }

        var uncappedDarkFloors = floors.Where(f => DarkTypesArr.Contains(GameData.NormType(f.Type)) && FloorCap(f).Cap is null).ToList();
        var darkFloors = floors.Where(f => DarkTypesArr.Contains(GameData.NormType(f.Type))).ToList();
        int? topupFloor = uncappedDarkFloors.Count > 0
            ? uncappedDarkFloors[^1].Floor
            : (darkFloors.Count > 0 ? darkFloors[^1].Floor : null);
        int topupN = darkFloors.Count > 0 ? Math.Max(0, p - cEx) : 0;

        var rows = new List<FloorBattleRow>(raw.Count);
        var pauseFloors = new HashSet<int>();
        for (int i = 0; i < raw.Count; i++)
        {
            int afterMin = 0;
            int afterMax = 0;
            for (int j = i + 1; j < raw.Count; j++)
            {
                afterMin += raw[j].KLo;
                afterMax = Math.Min(p, afterMax + raw[j].MaxCap);
            }
            int tLo = Math.Max(0, p - afterMax);
            int tHi = Math.Clamp(p - afterMin, tLo, p);
            int expTopup = Math.Max(0, tHi - raw[i].CumExp);
            var r = raw[i];
            rows.Add(new FloorBattleRow(r.F.Floor, r.F.Map, r.F.Type, r.KLo, r.KExp, r.KHi, r.PreLo, r.PreExp, r.PreHi, r.CumLo, r.CumExp, r.CumHi, tLo, tHi, expTopup));

            if (topupN > 0 && topupFloor.HasValue)
            {
                if (r.F.Floor == topupFloor.Value)
                    pauseFloors.Add(r.F.Floor);
                else if (r.F.Floor > topupFloor.Value && DarkTypesArr.Contains(GameData.NormType(r.F.Type)))
                    pauseFloors.Add(r.F.Floor);
            }
        }
        return new FloorBattlePlan(rows, cLo, cEx, cHi, topupFloor, topupN, pauseFloors);
    }

    public (int? Cap, string? Kind) FloorCap(FloorInfo fl)
    {
        if (fl.Type == "MonsterHouse")
        {
            int tot = _data.SymbolsOf(fl.Map).Total;
            return (tot > 0 ? tot : null, "怪屋图");
        }
        if (GameData.NormType(fl.Type) == "RareEnemy") return (5, "金怪图");
        return (null, null);
    }
}
