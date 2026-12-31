namespace DreamSpiral.Core;

public sealed class PartBudgetInfo
{
    public double DMin { get; init; }
    public double DFree { get; init; }
    public double DGeo { get; init; }
    public int NGates { get; init; }
    public int NLayers { get; init; }
    public int NEntryLayers { get; init; }
    public double A { get; init; }
    public double B { get; init; }
    public int PMin { get; init; }
    public int PFree { get; init; }
    public int ForcedSymbols { get; init; }
    public int? SupplyMax { get; init; }
}

public sealed class SegmentBudgetResult
{
    public PartBudgetInfo Pre { get; init; } = new();
    public PartBudgetInfo? Post { get; init; }
    public List<int> ForkFloors { get; init; } = [];
    public string ModelConfidence { get; init; } = "placeholder";

    public double DetourHint(int? p, int? q)
    {
        double extra = 0.0;
        if (p.HasValue && p.Value > Pre.PMin)
            extra += (p.Value - Pre.PMin) * (Pre.A + Pre.B) / 2.0;
        if (Post != null && q.HasValue && q.Value > Post.PMin)
            extra += (q.Value - Post.PMin) * (Post.A + Post.B) / 2.0;
        return Math.Round(extra, 1);
    }
}

public sealed class EncounterBudget
{
    public static readonly HashSet<string> DarkTypes = ["Normal", "Enchant", "Treasure", "RareEnemy", "Gold"];
    public static readonly HashSet<string> UncappedTypes = ["Normal", "Enchant", "Treasure"];

    private readonly GameData _data;

    public EncounterBudget(GameData data)
    {
        _data = data;
    }

    public static (double A, double B) RangeParams(EncounterModel model, IEnumerable<string> types)
    {
        var rng = model.Ranges;
        if (model.UniformRange || !rng.ContainsKey("Normal"))
        {
            if (rng.TryGetValue("Normal", out var ab)) return ab;
            return (100.0, 150.0);
        }
        double? aEff = null, bEff = null;
        foreach (string t in types)
        {
            if (!rng.TryGetValue(t, out var ab)) continue;
            aEff = aEff.HasValue ? Math.Min(aEff.Value, ab.A) : ab.A;
            bEff = bEff.HasValue ? Math.Max(bEff.Value, ab.B) : ab.B;
        }
        return (aEff ?? 100.0, bEff ?? 150.0);
    }

    public static (List<FloorInfo> Pre, List<FloorInfo> Post) SplitParts(SegmentChain chain)
    {
        if (chain.Kind == "exit_only")
            return (new List<FloorInfo>(chain.Floors), []);
        for (int i = 0; i < chain.Floors.Count; i++)
        {
            if (chain.Floors[i].Type == "Boss")
                return (chain.Floors.GetRange(0, i), chain.Floors.GetRange(i + 1, chain.Floors.Count - i - 1));
        }
        return (new List<FloorInfo>(chain.Floors), []);
    }

    private static (double Total, HashSet<string> TypesSeen, int Gates) DSum(
        List<FloorInfo> floors,
        Dictionary<int, int>? bind,
        HashSet<string> types)
    {
        double total = 0.0;
        var seen = new HashSet<string>();
        int gates = 0;
        foreach (var f in floors)
        {
            if (!types.Contains(f.Type)) continue;
            double l = f.L;
            if (bind != null && bind.TryGetValue(f.Floor, out int idx) && idx >= 0 && idx < f.Candidates.Count)
                l = f.Candidates[idx].L;
            total += l;
            gates += f.NGates;
            seen.Add(f.Type);
        }
        return (total, seen, gates);
    }

    public PartBudgetInfo ComputePartBudget(List<FloorInfo> floors, EncounterModel model, Dictionary<int, int>? bind = null)
    {
        var (dGeo, tSeen, gates) = DSum(floors, bind, DarkTypes);
        double cGate = model.OvershootPerGate;
        double cEntry = model.OvershootEntry;
        double cEntryLayer = model.OvershootEntryLayer;
        int nLayers = floors.Count(f => DarkTypes.Contains(f.Type));
        int nEntry = floors.Count(f => f.IsEntry && DarkTypes.Contains(f.Type));
        double dSum = dGeo + gates * cGate + nLayers * cEntry + nEntry * cEntryLayer;
        var (aEff, bEff) = RangeParams(model, tSeen);
        const int forcedSymbols = 0;
        int pMin = aEff > 0 ? (int)Math.Floor(dSum / aEff) - forcedSymbols : 0;
        int pFree = bEff > 0 ? (int)Math.Floor(dSum / bEff) : 0;

        bool hasUnlimited = false;
        int supSum = 0;
        foreach (var f in floors)
        {
            int? s = f.Type == "MonsterHouse"
                ? (_data.WalkData.TryGetValue(f.Map, out var wl) ? wl.NSymbols : null)
                : _data.FloorSupply(f.Type, model);
            if (s is null) { hasUnlimited = true; break; }
            supSum += s.Value;
        }
        int? supplyMax = hasUnlimited ? null : supSum;

        return new PartBudgetInfo
        {
            DMin = Math.Round(dSum, 1),
            DFree = Math.Round(dSum, 1),
            DGeo = Math.Round(dGeo, 1),
            NGates = gates,
            NLayers = nLayers,
            NEntryLayers = nEntry,
            A = aEff,
            B = bEff,
            PMin = Math.Max(0, pMin),
            PFree = pFree,
            ForcedSymbols = forcedSymbols,
            SupplyMax = supplyMax,
        };
    }

    public SegmentBudgetResult ComputeSegmentBudget(SegmentChain chain, EncounterModel? model = null)
    {
        model ??= _data.Model;
        var (pre, post) = SplitParts(chain);
        var forkFloors = pre.Concat(post).Where(f => f.IsFork).Select(f => f.Floor).ToList();
        var pb = ComputePartBudget(pre, model);
        var qb = post.Count > 0 ? ComputePartBudget(post, model) : null;
        return new SegmentBudgetResult
        {
            Pre = pb,
            Post = qb,
            ForkFloors = forkFloors,
            ModelConfidence = model.Confidence,
        };
    }
}
