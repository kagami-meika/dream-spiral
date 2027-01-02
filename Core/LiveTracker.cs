using System.IO;
using System.Text.Json;

namespace DreamSpiral.Core;

public sealed record LiveSnapshot(
    FullAnchor Anchor,
    int Rate,
    int Wins,
    string Stamp,
    int Energy,
    int MinHpPermille,
    long StartTime);

public sealed record BossTip(string Headline, string Detail, string Severity);

public sealed record LiveNotice(string Text, string Severity);

public sealed record NextDropInfo(string RarityKey, string Name, string SlotLabel, string Timing, bool IsImminent);

public sealed class LiveHudState
{
    public bool HasSnapshot { get; init; }
    public bool InMaze { get; init; }
    public int Floor { get; init; }
    public int Rate { get; init; }
    public int Energy { get; init; } = -1;
    public int MinHpPermille { get; init; } = -1;
    public int VitalBattles { get; init; }
    public int RemainingHardCap { get; init; }
    public string AnchorLine { get; init; } = "等待存档…";
    public string VitalLine { get; init; } = "";
    public bool HasPlan { get; init; }
    public int RoundIndex { get; init; }
    public int TotalRounds { get; init; }
    public string RoundTitle { get; init; } = "未选定方案";
    public string RemainingHeadline { get; init; } = "请在主窗口演算并选中一条方案";
    public string CurrentFloorAction { get; init; } = "";
    public string NextFloorHint { get; init; } = "";
    public IReadOnlyList<NextDropInfo> NextDrops { get; init; } = [];
    public NextDropInfo? NextDrop => NextDrops.Count > 0 ? NextDrops[0] : null;
    public BossTip? BossAdvice { get; init; }
    public LiveNotice? Alert { get; init; }
    public bool IsDrifted { get; init; }
    public bool PlanCompleted { get; init; }
}

public static class LiveSaveReader
{
    public const string HpFileName = "8E3191D74A308B0E7562394E9AD764745B22F15E73399550";
    public const int PollIntervalMs = 110;
    public const int DebounceConfirmMs = 145;

    public static string? ResolveHpPath(string? savePath)
    {
        if (string.IsNullOrWhiteSpace(savePath)) return null;
        string? dir = Path.GetDirectoryName(savePath);
        if (string.IsNullOrEmpty(dir)) return null;
        string hp = Path.Combine(dir, HpFileName);
        return File.Exists(hp) ? hp : null;
    }

    public static string? ResolveSiblingPath(string? savePath, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(savePath) || string.IsNullOrWhiteSpace(fileName)) return null;
        if (Path.IsPathRooted(fileName)) return File.Exists(fileName) ? fileName : null;
        string? dir = Path.GetDirectoryName(savePath);
        if (string.IsNullOrEmpty(dir)) return null;
        string full = Path.Combine(dir, fileName);
        return File.Exists(full) ? full : null;
    }

    public static string BuildLiveStamp(string? savePath, string? wsPath, string? mazePath, string? hpPath)
    {
        static long Ticks(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return 0;
            try { return File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : 0; }
            catch { return 0; }
        }
        return $"{Ticks(savePath)}|{Ticks(wsPath)}|{Ticks(mazePath)}|{Ticks(hpPath)}";
    }

    public static int ReadMinHpPermille(string? hpPath)
    {
        if (string.IsNullOrWhiteSpace(hpPath) || !File.Exists(hpPath)) return -1;
        try
        {
            using var doc = SeedReader.DecryptFile(hpPath);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return -1;
            var root0 = doc.RootElement[0];
            if (!root0.TryGetProperty("_characterStatus", out var chars) || chars.ValueKind != JsonValueKind.Array)
                return -1;

            int minPermille = 1000;
            int valid = 0;
            foreach (var ch in chars.EnumerateArray())
            {
                if (!ch.TryGetProperty("_savedHp", out var hpEl) || hpEl.ValueKind != JsonValueKind.Number) continue;
                if (!ch.TryGetProperty("_savedMaxHp", out var maxEl) || maxEl.ValueKind != JsonValueKind.Number) continue;
                int hp = hpEl.GetInt32();
                int maxHp = maxEl.GetInt32();
                if (maxHp < 1 || hp < 0 || hp > maxHp) continue;
                int permille = hp > 1 ? (int)Math.Round(hp * 1000.0 / maxHp) : 0;
                if (permille < minPermille) minPermille = permille;
                valid++;
            }
            return valid > 0 ? minPermille : -1;
        }
        catch
        {
            return -1;
        }
    }

    public static LiveSnapshot ReadFastSnapshot(
        GameData data,
        string savePath,
        string? wsPath,
        string? mazePath,
        string? hpPath)
    {
        string stampBefore = BuildLiveStamp(savePath, wsPath, mazePath, hpPath);

        var anchor = new FullAnchor
        {
            Path = savePath,
            WsFile = wsPath != null ? Path.GetFileName(wsPath) : null,
            MazeFile = mazePath != null ? Path.GetFileName(mazePath) : null,
        };

        using (var saveDoc = SeedReader.DecryptFile(savePath))
        {
            foreach (var (lt, isS18) in new[] { (18, true), (14, false) })
            {
                var stOpt = SeedReader.ExtractStream(saveDoc.RootElement, lt);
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
        try { anchor.Mtime = File.GetLastWriteTime(savePath).ToString("yyyy-MM-dd HH:mm:ss"); } catch { }

        if (!string.IsNullOrWhiteSpace(wsPath) && File.Exists(wsPath))
        {
            using var wsDoc = SeedReader.DecryptFile(wsPath);
            var wsObj = FindBestObject(wsDoc.RootElement, "_encountDistance", "_currentFieldLabel");
            if (wsObj is JsonElement w)
            {
                if (w.TryGetProperty("_encountDistance", out var ed) && ed.ValueKind == JsonValueKind.Number) anchor.EncDist = ed.GetDouble();
                if (w.TryGetProperty("_nextEncountDistance", out var ne) && ne.ValueKind == JsonValueKind.Number) anchor.NextEnc = ne.GetDouble();
                if (w.TryGetProperty("_positionX", out var px) && px.ValueKind == JsonValueKind.Number &&
                    w.TryGetProperty("_positionZ", out var pz) && pz.ValueKind == JsonValueKind.Number)
                {
                    anchor.Pos = (px.GetDouble(), pz.GetDouble());
                }
                if (w.TryGetProperty("_currentFieldLabel", out var cl) && cl.ValueKind == JsonValueKind.String) anchor.CurLabel = cl.GetString();
                if (w.TryGetProperty("_currentAreaName", out var ca) && ca.ValueKind == JsonValueKind.String) anchor.CurArea = ca.GetString();
            }
        }

        int rate = 0;
        int wins = 0;
        int energy = -1;
        long startTime = 0;

        if (!string.IsNullOrWhiteSpace(mazePath) && File.Exists(mazePath))
        {
            using var mzDoc = SeedReader.DecryptFile(mazePath);
            var mzObj = FindBestObject(mzDoc.RootElement, "_fieldNum", "_masterExpeditionFieldId");
            if (mzObj is JsonElement m)
            {
                if (m.TryGetProperty("_fieldNum", out var fn) && fn.ValueKind == JsonValueKind.Number) anchor.FieldNum = fn.GetInt32();
                if (m.TryGetProperty("_masterExpeditionFieldId", out var mfi) && mfi.ValueKind == JsonValueKind.Number) anchor.MasterFieldId = mfi.GetInt32();
                if (m.TryGetProperty("_randomEncountCount", out var rc) && rc.ValueKind == JsonValueKind.Number) anchor.Rc = rc.GetInt32();
                if (m.TryGetProperty("_symbolEncountCount", out var sc) && sc.ValueKind == JsonValueKind.Number) anchor.Sc = sc.GetInt32();
                if (m.TryGetProperty("_consumeRate", out var cr) && cr.ValueKind == JsonValueKind.Number) rate = cr.GetInt32();
                if (m.TryGetProperty("_battleClearCount", out var bc) && bc.ValueKind == JsonValueKind.Number) wins = bc.GetInt32();
                if (m.TryGetProperty("_cost", out var co) && co.ValueKind == JsonValueKind.Number)
                {
                    int rawCost = co.GetInt32();
                    energy = rawCost is >= 0 and <= 100 ? rawCost : -1;
                }
                if (m.TryGetProperty("_startTime", out var st) && st.ValueKind == JsonValueKind.Number)
                    startTime = st.GetInt64();
            }
        }

        anchor.InMaze = anchor.FieldNum > 0;
        if (anchor.MasterFieldId != 0 && data.MasterIdToLabel.TryGetValue(anchor.MasterFieldId, out var mid))
            anchor.MapId = mid;
        if (string.IsNullOrEmpty(anchor.MapId) && !string.IsNullOrEmpty(anchor.CurLabel) && anchor.CurLabel.StartsWith("JEE", StringComparison.Ordinal))
            anchor.MapId = anchor.CurLabel;

        // Consistency check between world-state file and maze file
        if (!string.IsNullOrEmpty(anchor.CurLabel))
        {
            if (anchor.InMaze && !string.IsNullOrEmpty(anchor.MapId) && !string.Equals(anchor.CurLabel, anchor.MapId, StringComparison.Ordinal))
                throw new IOException("等待地图保存");
            if (!anchor.InMaze && anchor.CurLabel.StartsWith("JEE", StringComparison.Ordinal))
                throw new IOException("等待地图保存");
        }

        int minHp = ReadMinHpPermille(hpPath);
        string stampAfter = BuildLiveStamp(savePath, wsPath, mazePath, hpPath);
        if (!string.Equals(stampBefore, stampAfter, StringComparison.Ordinal))
            throw new IOException("存档写入中，等待重试");

        return new LiveSnapshot(anchor, rate, wins, stampAfter, energy, minHp, startTime);
    }

    private static JsonElement? FindBestObject(JsonElement root, string propA, string propB)
    {
        JsonElement? best = null;
        int bestScore = -1;

        void Walk(JsonElement el, int depth)
        {
            if (depth > 6) return;
            if (el.ValueKind == JsonValueKind.Object)
            {
                if (el.TryGetProperty(propA, out _) || el.TryGetProperty(propB, out _))
                {
                    int score = 0;
                    if (el.TryGetProperty("_currentFieldLabel", out var lbl) && lbl.ValueKind == JsonValueKind.String && (lbl.GetString() ?? "").StartsWith("JEE", StringComparison.Ordinal))
                        score += 1000;
                    if (el.TryGetProperty("_fieldNum", out var fn) && fn.ValueKind == JsonValueKind.Number && fn.GetInt32() > 0)
                        score += 500;
                    if (el.TryGetProperty(propA, out _)) score += 20;
                    if (el.TryGetProperty(propB, out _)) score += 20;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = el;
                    }
                }
                foreach (var prop in el.EnumerateObject())
                    Walk(prop.Value, depth + 1);
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var item in el.EnumerateArray())
                {
                    if (i++ >= 500) break;
                    Walk(item, depth + 1);
                }
            }
        }

        Walk(root, 0);
        return best;
    }

    private static uint ReadUInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number) return 0;
        if (el.TryGetUInt32(out uint u)) return u;
        return unchecked((uint)el.GetInt64());
    }
}

public sealed class BossEnergyAdvisor
{
    private long _restRunStartTime;
    private int _lastBossEnergy = -1;
    private bool _savedRest;
    private bool _usedRest;

    public void Reset()
    {
        _restRunStartTime = 0;
        _lastBossEnergy = -1;
        _savedRest = false;
        _usedRest = false;
    }

    public static int Fights(FullAnchor a, int wins = 0, int bossFloor = 55)
    {
        int sc = a.Sc ?? 0;
        bool bossCleared = a.InMaze && (a.FieldNum > bossFloor || (a.FieldNum == bossFloor && wins > 0));
        if (bossCleared && sc > 0) sc--;
        return (a.Rc ?? 0) + sc;
    }

    public static bool IsPostBoss(FullAnchor a, int bossFloor = 55) => a.InMaze && a.FieldNum > bossFloor;

    public static int EnergyCostPerBattle(int turns)
    {
        int t = Math.Clamp(turns, 1, 4);
        return 7 + 3 * (t - 1);
    }

    public static int RoundCap(int turns)
    {
        int t = Math.Clamp(turns, 1, 4);
        int cost = EnergyCostPerBattle(t);
        return t == 1 ? 19 : Math.Max(1, (100 + cost - 1) / cost + 5 / t - 1);
    }

    public static int VitalBattles(bool inMaze, int energy, int hpPermille, int turns)
    {
        int t = Math.Clamp(turns, 1, 4);
        if (!inMaze) return RoundCap(t);
        if (energy < 0) return 0;
        int cost = EnergyCostPerBattle(t);
        int energyBattles = (energy + cost - 1) / cost;
        int hpBattles = hpPermille >= 0 ? Math.Clamp((hpPermille + 5) / 200, 0, 5) / t : 0;
        return energyBattles + hpBattles;
    }

    public static int RemainingHardCap(FullAnchor a, int wins, int energy, int hpPermille, int turns, int bossFloor = 55) =>
        Math.Min(Math.Max(0, 20 - Fights(a, wins, bossFloor)), VitalBattles(a.InMaze, energy, hpPermille, turns));

    public static bool ShouldSaveRestForLater(int energy, int turns)
    {
        int t = Math.Clamp(turns, 1, 4);
        return t == 1 && energy > 0 && energy <= 7 && Math.Max(0, energy + 5 - 7) == 0;
    }

    public void ObserveRest(LiveSnapshot snap, int turns, int bossFloor = 55)
    {
        if (!snap.Anchor.InMaze)
        {
            Reset();
            return;
        }
        if (snap.StartTime > 0 && snap.StartTime != _restRunStartTime)
        {
            _restRunStartTime = snap.StartTime;
            _lastBossEnergy = -1;
            _savedRest = false;
            _usedRest = false;
        }

        if (snap.Anchor.FieldNum == bossFloor && snap.Energy >= 0)
        {
            if (_lastBossEnergy >= 0 && snap.Energy > _lastBossEnergy)
                _usedRest = true;
            if (snap.Wins == 0 && !_usedRest && ShouldSaveRestForLater(snap.Energy, turns))
                _savedRest = true;
            _lastBossEnergy = snap.Energy;
        }
    }

    public BossTip? EvaluateBossTip(LiveSnapshot snap, int plannedPostQ, int turns, int bossFloor = 55)
    {
        if (!snap.Anchor.InMaze || snap.Anchor.FieldNum != bossFloor) return null;
        int en = snap.Energy;
        int postFloor = bossFloor + 1;

        if (snap.Wins == 0)
        {
            if (en >= 0 && !_usedRest && (_savedRest || ShouldSaveRestForLater(en, turns)))
            {
                return new BossTip(
                    $"{bossFloor}F 剩 {en} 点能量：先打首领，别先补 +5",
                    "当前 1T 清场先吃 +5 会被首领战直接耗光；留着休息点，打完要继续推进时再补。",
                    "warn");
            }
            if (en >= 0 && plannedPostQ > 0)
            {
                return new BossTip(
                    $"{bossFloor}F 首领层（能量 {en}）：换主力队打 BOSS",
                    $"打完首领后还需推进 {plannedPostQ} 战，可根据能量决定是否吃 +5 休息点。",
                    "info");
            }
            return new BossTip(
                $"{bossFloor}F 首领层：换主力队打 BOSS",
                "本轮首领后无后续场次，打完直接撤退。",
                "info");
        }
        else
        {
            if (plannedPostQ > 0)
            {
                if (_usedRest)
                {
                    return new BossTip(
                        $"{bossFloor}F 首领已击破（已吃 +5）",
                        $"继续前往 {postFloor}F+ 完成剩余 {plannedPostQ} 战。",
                        "ok");
                }
                return new BossTip(
                    $"{bossFloor}F 首领已击破：现在补 +5 再继续",
                    $"本轮后置还需 {plannedPostQ} 战，补完休息点再进 {postFloor}F。",
                    "warn");
            }
            return new BossTip(
                $"{bossFloor}F 首领已击破：本轮到此结束，可撤退",
                "核对掉落后即可退出迷宫，进入下一轮。",
                "ok");
        }
    }

    public static LiveNotice? EvaluateLastBattleNotice(
        LiveSnapshot snap,
        int remainingPlanned,
        bool nextIsBoss,
        int vitalBattles)
    {
        if (!snap.Anchor.InMaze) return null;
        if (vitalBattles <= 0 && snap.Energy >= 0)
            return new LiveNotice("余量不足，请先停下核对能量与 HP", "err");

        string targetLabel = nextIsBoss ? "首领" : "小怪";
        if (remainingPlanned == 1)
        {
            if (vitalBattles <= 1 && snap.Energy >= 0)
                return new LiveNotice($"最后一战 · {targetLabel}，当前余量预计仅够这场", "warn");
            return new LiveNotice($"本轮最后一战 · {targetLabel}，打完核对掉落", "info");
        }
        if (remainingPlanned > 1 && vitalBattles == 1 && snap.Energy >= 0)
        {
            string msg = snap.Energy == 0
                ? "能量已空，剩余 HP 估计只够 1 战"
                : "能量与 HP 估计仅够 1 战，注意续航";
            return new LiveNotice(msg, "warn");
        }
        return null;
    }
}

public sealed class LiveTrackerSession
{
    private sealed record PlanProgress(int RoundIndex, int BaseFights, int OriginFloor, int InitBaseFights, int InitOriginFloor);
    private readonly Dictionary<string, PlanProgress> _planProgress = new(StringComparer.Ordinal);
    private int _initRound0BaseFights;
    private int _initRound0OriginFloor;

    public AutoPlanRecord? Plan { get; private set; }
    public int RoundIndex { get; private set; }
    public int RoundBaseFights { get; private set; }
    public int RoundOriginFloor { get; private set; }
    public LiveSnapshot? LastSnapshot { get; private set; }
    public BossEnergyAdvisor Advisor { get; } = new();

    private static string PlanKey(AutoPlanRecord plan) =>
        string.Join(";", plan.Segs.Select(s => $"{s.M}:{s.P}:{s.Q}"));

    public int CurrentBossFloor()
    {
        if (Plan != null && RoundIndex >= 0 && RoundIndex < Plan.MapMeta.Count)
            return Plan.MapMeta[RoundIndex].Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor ?? 55;
        return 55;
    }

    private void SaveCurrentProgress()
    {
        if (Plan != null && Plan.Segs.Count > 0)
            _planProgress[PlanKey(Plan)] = new PlanProgress(RoundIndex, RoundBaseFights, RoundOriginFloor, _initRound0BaseFights, _initRound0OriginFloor);
    }

    public void AttachPlan(AutoPlanRecord? plan, LiveSnapshot? planAnchor, bool planStartedInMaze, int turns = 1)
    {
        if (plan == null)
        {
            _planProgress.Clear();
            Plan = null;
            RoundIndex = 0;
            RoundBaseFights = 0;
            RoundOriginFloor = 0;
            _initRound0BaseFights = 0;
            _initRound0OriginFloor = 0;
            Advisor.Reset();
            return;
        }

        SaveCurrentProgress();
        Plan = plan;

        if (_planProgress.TryGetValue(PlanKey(plan), out var saved))
        {
            RoundIndex = Math.Clamp(saved.RoundIndex, 0, plan.Segs.Count);
            RoundBaseFights = saved.BaseFights;
            RoundOriginFloor = saved.OriginFloor;
            _initRound0BaseFights = saved.InitBaseFights;
            _initRound0OriginFloor = saved.InitOriginFloor;
        }
        else
        {
            RoundIndex = 0;
            int bf0 = (plan.MapMeta.Count > 0 ? plan.MapMeta[0].Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor : null) ?? 55;
            if (planStartedInMaze && planAnchor is { Anchor.InMaze: true })
            {
                RoundBaseFights = BossEnergyAdvisor.Fights(planAnchor.Anchor, planAnchor.Wins, bf0);
                RoundOriginFloor = planAnchor.Anchor.FieldNum;
            }
            else
            {
                RoundBaseFights = 0;
                RoundOriginFloor = 0;
            }
            _initRound0BaseFights = RoundBaseFights;
            _initRound0OriginFloor = RoundOriginFloor;
            SaveCurrentProgress();
        }

        int curBf = CurrentBossFloor();
        Advisor.Reset();
        if (LastSnapshot != null) Advisor.ObserveRest(LastSnapshot, turns, curBf);
        else if (planAnchor != null) Advisor.ObserveRest(planAnchor, turns, curBf);
    }

    public void StepRound(int delta, LiveSnapshot? current, int turns = 1)
    {
        if (Plan == null || Plan.Segs.Count == 0) return;
        int next = Math.Clamp(RoundIndex + delta, 0, Plan.Segs.Count - 1);
        if (next != RoundIndex)
        {
            RoundIndex = next;
            if (next == 0)
            {
                RoundBaseFights = _initRound0BaseFights;
                RoundOriginFloor = _initRound0OriginFloor;
            }
            else
            {
                RoundBaseFights = 0;
                RoundOriginFloor = 0;
            }
            SaveCurrentProgress();
            Advisor.Reset();
            if (current != null) Advisor.ObserveRest(current, turns, CurrentBossFloor());
        }
    }

    public static bool IsNextRun(LiveSnapshot? oldSnap, LiveSnapshot fresh) =>
        oldSnap != null && oldSnap.Anchor.InMaze && fresh.Anchor.InMaze &&
        oldSnap.StartTime > 0 && fresh.StartTime > 0 && oldSnap.StartTime != fresh.StartTime;

    public static bool IsRunFinished(LiveSnapshot? oldSnap, LiveSnapshot fresh) =>
        oldSnap != null && oldSnap.Anchor.InMaze && (!fresh.Anchor.InMaze || IsNextRun(oldSnap, fresh));

    public static bool IsCriticalTransition(LiveSnapshot? prev, LiveSnapshot fresh, int turns)
    {
        if (prev == null) return true;
        if (prev.Anchor.InMaze != fresh.Anchor.InMaze) return true;
        if (prev.Anchor.FieldNum != fresh.Anchor.FieldNum) return true;
        if (prev.Rate != fresh.Rate) return true;
        if (prev.StartTime != fresh.StartTime) return true;
        if (prev.Wins != fresh.Wins) return true;
        if (BossEnergyAdvisor.Fights(prev.Anchor, prev.Wins) != BossEnergyAdvisor.Fights(fresh.Anchor, fresh.Wins)) return true;
        int vPrev = BossEnergyAdvisor.VitalBattles(prev.Anchor.InMaze, prev.Energy, prev.MinHpPermille, turns);
        int vFresh = BossEnergyAdvisor.VitalBattles(fresh.Anchor.InMaze, fresh.Energy, fresh.MinHpPermille, turns);
        if (vPrev != vFresh && vFresh <= 1) return true;
        return false;
    }

    public void ApplyConfirmedSnapshot(LiveSnapshot fresh, int turns)
    {
        var prev = LastSnapshot;
        if (Plan != null && Plan.Segs.Count > 0 && IsRunFinished(prev, fresh))
        {
            if (RoundIndex < Plan.Segs.Count)
                RoundIndex++;
            RoundBaseFights = 0;
            RoundOriginFloor = 0;
            SaveCurrentProgress();
            Advisor.Reset();
        }
        LastSnapshot = fresh;
        Advisor.ObserveRest(fresh, turns, CurrentBossFloor());
    }

    public static string? DetectDrift(int baseFights, int originFloor, LiveSnapshot now, SegmentMapMeta? meta, SegSpec seg)
    {
        if (!now.Anchor.InMaze) return null;

        if (now.Rate > 0 && now.Rate != seg.M)
            return $"倍率不符：当前 {now.Rate}x，方案要求 {seg.M}x";

        if (originFloor > 0 && now.Anchor.FieldNum < originFloor)
            return $"楼层回退：当前 {now.Anchor.FieldNum}F（起点 {originFloor}F）";

        if (meta?.ExitFloor is int ef && now.Anchor.FieldNum > ef)
            return $"已超过本轮撤退层 {ef}F（当前 {now.Anchor.FieldNum}F）";

        if (meta != null && !string.IsNullOrEmpty(now.Anchor.MapId))
        {
            var expected = meta.Floors.FirstOrDefault(f => f.Floor == now.Anchor.FieldNum);
            if (expected != null && !string.IsNullOrEmpty(expected.Map) &&
                !string.Equals(expected.Map, now.Anchor.MapId, StringComparison.OrdinalIgnoreCase))
            {
                return $"地图分支偏离：当前 {now.Anchor.MapId}，方案预期 {expected.Map}";
            }
        }

        int bossFloor = meta?.Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor ?? 55;
        int deltaFights = BossEnergyAdvisor.Fights(now.Anchor, now.Wins, bossFloor) - baseFights;
        int totalMobs = seg.P + Math.Max(0, seg.Q);

        if (deltaFights < 0)
            return "战斗计数异常回退，请重新读档";
        if (deltaFights > totalMobs)
            return $"道中场次超出：已打 {deltaFights} 战，方案上限 {totalMobs} 战";
        if (seg.Q >= 0 && now.Anchor.FieldNum >= bossFloor && deltaFights < seg.P)
            return $"已到 {now.Anchor.FieldNum}F 但道中不足：{deltaFights}/{seg.P} 战";

        return null;
    }

    public LiveHudState BuildHud(LiveSnapshot? snap, int turns, RouteEngine engine, GameData data, string lang = "cn", IReadOnlySet<string>? allowedRarities = null)
    {
        if (snap == null)
        {
            return new LiveHudState
            {
                HasSnapshot = false,
                HasPlan = Plan != null && Plan.Segs.Count > 0,
                AnchorLine = "尚未读取存档",
                RemainingHeadline = "点击「读档」或开启「实时追踪」",
            };
        }

        var a = snap.Anchor;
        int curBossFloor = CurrentBossFloor();
        int vital = BossEnergyAdvisor.VitalBattles(a.InMaze, snap.Energy, snap.MinHpPermille, turns);
        int hardCap = BossEnergyAdvisor.RemainingHardCap(a, snap.Wins, snap.Energy, snap.MinHpPermille, turns, curBossFloor);
        string floorTxt = a.InMaze ? $"{a.FieldNum}F（迷宫内）" : "迷宫外";
        string rateTxt = a.InMaze && snap.Rate > 0 ? $" · {snap.Rate}x" : "";
        string encTxt = a.InMaze && a.EncDist.HasValue
            ? $" · 暗雷 {a.EncDist.Value:F0}/{(a.NextEnc.HasValue ? a.NextEnc.Value.ToString("F0") : "—")}"
            : "";
        string enTxt = a.InMaze && snap.Energy >= 0 ? $"能量 {snap.Energy}" : "能量 —";
        string hpTxt = snap.MinHpPermille >= 0 ? $"最低HP {snap.MinHpPermille / 10.0:F0}%" : "最低HP —";
        string vitalTxt = a.InMaze
            ? $"{enTxt} · {hpTxt} · {turns}T 余量约 {vital} 战（本轮上限剩 {hardCap}）"
            : $"{hpTxt} · {turns}T 单轮上限 {BossEnergyAdvisor.RoundCap(turns)} 战";

        if (Plan == null || Plan.Segs.Count == 0)
        {
            return new LiveHudState
            {
                HasSnapshot = true,
                InMaze = a.InMaze,
                Floor = a.FieldNum,
                Rate = snap.Rate,
                Energy = snap.Energy,
                MinHpPermille = snap.MinHpPermille,
                VitalBattles = vital,
                RemainingHardCap = hardCap,
                AnchorLine = $"{floorTxt}{rateTxt}{encTxt}",
                VitalLine = vitalTxt,
                HasPlan = false,
                RoundTitle = "未选定方案",
                RemainingHeadline = "在主窗口演算并选中一条方案即可开始跟打",
            };
        }

        if (RoundIndex >= Plan.Segs.Count)
        {
            return new LiveHudState
            {
                HasSnapshot = true,
                InMaze = a.InMaze,
                Floor = a.FieldNum,
                Rate = snap.Rate,
                Energy = snap.Energy,
                MinHpPermille = snap.MinHpPermille,
                VitalBattles = vital,
                RemainingHardCap = hardCap,
                AnchorLine = $"{floorTxt}{rateTxt}{encTxt}",
                VitalLine = vitalTxt,
                HasPlan = true,
                RoundIndex = Plan.Segs.Count,
                TotalRounds = Plan.Segs.Count,
                RoundTitle = $"全部 {Plan.Segs.Count} 轮已完成",
                RemainingHeadline = "方案执行完毕，核对目标掉落",
                PlanCompleted = true,
                Alert = new LiveNotice("全部轮次已完成", "ok"),
            };
        }

        var seg = Plan.Segs[RoundIndex];
        SegmentMapMeta? meta = RoundIndex < Plan.MapMeta.Count ? Plan.MapMeta[RoundIndex] : null;
        string segSummary = seg.Q == -1 ? $"道中 {seg.P} 战撤退" : (seg.Q > 0 ? $"道中 {seg.P} → BOSS → 后置 {seg.Q}" : $"道中 {seg.P} → BOSS");
        string roundTitle = $"第 {RoundIndex + 1}/{Plan.Segs.Count} 轮 · {seg.M}x · {segSummary}";

        int segBossFloor = meta?.Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor ?? 55;
        int curFights = a.InMaze ? BossEnergyAdvisor.Fights(a, snap.Wins, segBossFloor) : 0;
        int deltaFights = Math.Max(0, curFights - RoundBaseFights);

        string remainingHeadline;
        int remainingPlanned = 0;
        bool nextIsBoss = false;

        if (!a.InMaze)
        {
            remainingHeadline = $"以 {seg.M} 倍体力石入场";
            remainingPlanned = seg.P + Math.Max(0, seg.Q) + (seg.Q >= 0 ? 1 : 0);
        }
        else if (seg.Q == -1)
        {
            int rem = Math.Max(0, seg.P - deltaFights);
            remainingPlanned = rem;
            remainingHeadline = rem > 0 ? $"再打 {rem} 战撤退（{deltaFights}/{seg.P}）" : "已打满，可直接撤退";
        }
        else
        {
            int bossFloor = meta?.Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor ?? 55;
            int remPre = Math.Max(0, seg.P - deltaFights);
            bool bossDone = a.FieldNum > bossFloor || (a.FieldNum == bossFloor && snap.Wins > 0);
            if (!bossDone)
            {
                if (remPre > 0)
                {
                    remainingPlanned = remPre + 1 + seg.Q;
                    remainingHeadline = $"道中剩 {remPre} 战 → {bossFloor}F 首领（{deltaFights}/{seg.P}）";
                }
                else
                {
                    nextIsBoss = true;
                    remainingPlanned = 1 + seg.Q;
                    remainingHeadline = a.FieldNum == bossFloor ? $"已到 {bossFloor}F：直接打首领" : $"道中已满，直奔 {bossFloor}F 打首领";
                }
            }
            else
            {
                int postDone = Math.Max(0, deltaFights - seg.P);
                int remPost = Math.Max(0, seg.Q - postDone);
                remainingPlanned = remPost;
                remainingHeadline = remPost > 0 ? $"首领已过 · 后置剩 {remPost} 战" : "本轮已完成，可撤退";
            }
        }

        string curAction = "";
        string nextHint = "";
        if (meta != null && meta.Floors.Count > 0)
        {
            var preFl = new List<FloorInfo>();
            foreach (var f in meta.Floors)
            {
                if (f.Type == "Boss") break;
                if (a.InMaze && f.Floor < a.FieldNum) continue;
                preFl.Add(f);
            }
            var (aEff, bEff) = EncounterBudget.RangeParams(data.Model, ["Normal"]);
            double? remEnc = (a.InMaze && a.NextEnc.HasValue && a.EncDist.HasValue) ? Math.Max(0.0, a.NextEnc.Value - a.EncDist.Value) : null;
            int baseDone = a.InMaze ? deltaFights : 0;
            int remP = a.InMaze ? Math.Max(0, seg.P - deltaFights) : seg.P;
            var plan2d = engine.ComputeFloorBattlePlan(preFl, remP, aEff, bEff, remEnc);
            int targetFloor = a.InMaze ? a.FieldNum : 51;
            var curFi = meta.Floors.FirstOrDefault(f => f.Floor == targetFloor);
            if (curFi != null)
                curAction = DescribeFloor(curFi, meta, seg, plan2d, baseDone, a.InMaze, engine, data, lang);

            var nextFi = meta.Floors.FirstOrDefault(f => f.Floor == targetFloor + 1);
            if (nextFi != null)
                nextHint = "下层 " + DescribeFloor(nextFi, meta, seg, plan2d, baseDone, a.InMaze, engine, data, lang);
        }

        bool curBossDone = a.InMaze && seg.Q >= 0 && (a.FieldNum > segBossFloor || (a.FieldNum == segBossFloor && snap.Wins > 0));
        var nextDrops = FindNextDrops(Plan, RoundIndex + 1, a.InMaze, deltaFights, seg.P, curBossDone, engine, lang, allowedRarities);

        string? drift = DetectDrift(RoundBaseFights, RoundOriginFloor, snap, meta, seg);
        BossTip? bossTip = seg.Q >= 0 ? Advisor.EvaluateBossTip(snap, Math.Max(0, seg.Q), turns, segBossFloor) : null;
        LiveNotice? alert = drift != null
            ? new LiveNotice(drift, "err")
            : BossEnergyAdvisor.EvaluateLastBattleNotice(snap, remainingPlanned, nextIsBoss, vital);

        return new LiveHudState
        {
            HasSnapshot = true,
            InMaze = a.InMaze,
            Floor = a.FieldNum,
            Rate = snap.Rate,
            Energy = snap.Energy,
            MinHpPermille = snap.MinHpPermille,
            VitalBattles = vital,
            RemainingHardCap = hardCap,
            AnchorLine = $"{floorTxt}{rateTxt}{encTxt}",
            VitalLine = vitalTxt,
            HasPlan = true,
            RoundIndex = RoundIndex,
            TotalRounds = Plan.Segs.Count,
            RoundTitle = roundTitle,
            RemainingHeadline = remainingHeadline,
            CurrentFloorAction = curAction,
            NextFloorHint = nextHint,
            NextDrops = nextDrops,
            BossAdvice = bossTip,
            Alert = alert,
            IsDrifted = drift != null,
        };
    }

    private static List<NextDropInfo> FindNextDrops(
        AutoPlanRecord plan,
        int currentRound1,
        bool inMaze,
        int deltaFights,
        int segP,
        bool bossDone,
        RouteEngine engine,
        string lang,
        IReadOnlySet<string>? allowedRarities)
    {
        static int PhaseRank(string tag) => tag switch
        {
            "b" or "B" or "BOSS" => 1,
            "q" or "N后" => 2,
            _ => 0,
        };

        RawHit? best = null;
        var batch = new List<(RawHit Hit, string Rk, string Nm)>();

        foreach (var h in plan.Hits)
        {
            var (_, nm, _, rk) = engine.Resolve(h.Gv, h.Fv, lang);
            bool allowed = allowedRarities != null
                ? allowedRarities.Contains(rk)
                : (rk == "SSR通用" || rk == "SSR专属");
            if (!allowed) continue;

            if (h.SegIdx < currentRound1) continue;
            if (h.SegIdx == currentRound1 && inMaze)
            {
                int ph = PhaseRank(h.Tag);
                if (ph == 0 && (bossDone || h.Battle <= deltaFights)) continue;
                if (ph == 1 && bossDone) continue;
                if (ph == 2)
                {
                    int postDone = bossDone ? Math.Max(0, deltaFights - segP) : 0;
                    if (h.Battle <= postDone) continue;
                }
            }

            if (best == null)
            {
                best = h;
                batch.Add((h, rk, nm));
            }
            else
            {
                int cmp = CompareBattle(h, best);
                if (cmp < 0)
                {
                    best = h;
                    batch.Clear();
                    batch.Add((h, rk, nm));
                }
                else if (cmp == 0)
                {
                    batch.Add((h, rk, nm));
                }
            }
        }

        if (best == null || batch.Count == 0) return [];

        int phase = PhaseRank(best.Tag);
        string baseTiming = phase switch
        {
            1 => $"第{best.SegIdx}轮 · BOSS",
            2 => $"第{best.SegIdx}轮 · BOSS后第{best.Battle}场",
            _ => $"第{best.SegIdx}轮 · 小怪第{best.Battle}场",
        };

        bool imminent = false;
        string suffix = "";
        if (best.SegIdx == currentRound1 && inMaze)
        {
            if (phase == 0)
            {
                int diff = best.Battle - deltaFights;
                if (diff == 1) { suffix = " · 下场即掉"; imminent = true; }
                else if (diff > 1) suffix = $" · 还差 {diff} 战";
            }
            else if (phase == 1)
            {
                int remPre = Math.Max(0, segP - deltaFights);
                if (remPre == 0) { suffix = " · 本场BOSS"; imminent = true; }
                else suffix = $" · 道中剩 {remPre} 战后打BOSS";
            }
            else
            {
                int postDone = bossDone ? Math.Max(0, deltaFights - segP) : 0;
                int diff = best.Battle - postDone;
                if (bossDone && diff == 1) { suffix = " · 下场即掉"; imminent = true; }
                else if (bossDone && diff > 1) suffix = $" · 后置还差 {diff} 战";
            }
        }

        string fullTiming = baseTiming + suffix;
        batch.Sort((a, b) => a.Hit.Pos.CompareTo(b.Hit.Pos));
        return batch
            .Select(x => new NextDropInfo(x.Rk, x.Nm, $"编队第 {x.Hit.Pos + 1} 位", fullTiming, imminent))
            .ToList();
    }

    private static int CompareBattle(RawHit a, RawHit b)
    {
        int c = a.SegIdx.CompareTo(b.SegIdx);
        if (c != 0) return c;
        static int Ph(string tag) => tag is "b" or "B" or "BOSS" ? 1 : (tag is "q" or "N后" ? 2 : 0);
        c = Ph(a.Tag).CompareTo(Ph(b.Tag));
        if (c != 0) return c;
        return a.Battle.CompareTo(b.Battle);
    }

    private static string DescribeFloor(
        FloorInfo f,
        SegmentMapMeta meta,
        SegSpec seg,
        FloorBattlePlan plan,
        int baseDone,
        bool inMaze,
        RouteEngine engine,
        GameData data,
        string lang)
    {
        string typeCn = GameData.MapTypeCn(f.Type).Replace("图", "");
        string norm = GameData.NormType(f.Type);
        var parts = new List<string>();

        if (f.IsFork && f.Candidates.Count > 1 && f.SelIdx >= 0 && f.SelIdx < f.Candidates.Count)
        {
            var sel = f.Candidates[f.SelIdx];
            string? ev = data.FieldEventText(sel.Type, f.SelIdx, lang);
            string forkTxt = $"分岔选第 {f.SelIdx + 1} 项({GameData.MapTypeCn(sel.Type)})" + (!string.IsNullOrEmpty(ev) ? $"「{ev}」" : "");
            parts.Add(forkTxt);
        }

        int bossFloor = meta.Floors.FirstOrDefault(x => x.Type == "Boss")?.Floor ?? 55;
        var row = plan.Rows.FirstOrDefault(r => r.Floor == f.Floor);
        bool isDetourPause = meta.Kind != "exit_only" && f.Floor < bossFloor && plan.TopupN > 0 && plan.DetourPauseFloors.Contains(f.Floor);

        if (norm == "Boss")
        {
            parts.Add(seg.Q > 0 ? $"打 BOSS 后继续 {bossFloor + 1}F+" : "打 BOSS 后撤退");
        }
        else if (norm == "MonsterHouse")
        {
            var (sOn, sTot) = data.SymbolsOf(f.Map);
            parts.Add(sTot > 0 ? $"怪屋无暗雷（最少 {sOn} 战 / 最多 {sTot} 战）" : "怪屋无暗雷");
            if (meta.Kind != "exit_only" && plan.TopupFloor.HasValue && f.Floor > plan.TopupFloor.Value && f.Floor < bossFloor && row != null)
            {
                int cLo = baseDone + row.TargetLo;
                int cHi = baseDone + row.TargetHi;
                string rng = cLo == cHi ? $"{cHi}" : $"{cLo}~{cHi}";
                parts.Add($"本层补到 {rng} 战");
            }
        }
        else
        {
            var (cap, capKind) = engine.FloorCap(f);
            if (cap.HasValue)
                parts.Add($"上限 {cap} 战({capKind})");
            if (isDetourPause && row != null)
            {
                int cLo = baseDone + row.TargetLo;
                int cHi = baseDone + row.TargetHi;
                string rng = cLo == cHi ? $"{cHi}" : $"{cLo}~{cHi}";
                if (plan.TopupFloor == f.Floor)
                {
                    int est = row.ExpTopup > 0 ? row.ExpTopup : plan.TopupN;
                    parts.Add(inMaze && row.TargetLo == 0
                        ? $"本层补到 {rng} 战（已达下限）"
                        : $"本层补到 {rng} 战（预计补约 {est} 战）");
                }
                else
                {
                    parts.Add($"本层补到 {rng} 战");
                }
            }
            if (f.Floor > bossFloor && seg.Q > 0)
                parts.Add($"BOSS 后补足 {seg.Q} 战");
            if (parts.Count == 0)
                parts.Add("正常推进");
        }

        if (meta.Kind == "exit_only" && meta.ExitFloor == f.Floor)
            parts.Add("打满即撤（首领前任意层均可凑满）");

        return $"{f.Floor}F {typeCn} · {string.Join(" · ", parts)}";
    }
}
