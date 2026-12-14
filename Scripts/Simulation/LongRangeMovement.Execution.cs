using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class LongRangeMovement
{
    /// <summary>
    /// One day of movement and deployment, for every country's formations, in id order: a step
    /// made, a column turned back by a road that fell, an arrival, a day of deployment, a cut-off
    /// formation looking again for a way out.
    /// </summary>
    public static void Advance(Campaign c)
    {
        foreach (var _ in AdvanceStages(c)) { }
    }

    internal static IEnumerable<int> AdvanceStages(Campaign c, bool skipSettle = false)
    {
        if (c?.ProvinceMap is null) yield break;
        if (!skipSettle) Settle(c);
        if (c.SupportFormations.Count == 0) yield break;
        var map = c.ProvinceMap;
        var controls = c.ProvinceController ?? map.ProvinceToNation;
        var pass = c.Caches.SupportPass;
        var formations = pass.MovementOrdered;
        InIdOrderInto(c, formations);
        var pool = c.Caches.SupportStep;
        Dictionary<int, Ground> grounds = null;
        BattleSet battles = null;
        MilitaryAccess.RouteRelations routeRelations = null;
        try
        {
            var ops = 0;
            for (var i = 0; i < formations.Count; i++)
            {
                var f = formations[i];
                // Most of the world's formations, most days: deployed on their own ground, nothing to do.
                if (f.Route.Count == 0 && f.DeployDaysLeft == 0 && !f.CutOff && !f.Overrun && f.ProvinceId > 0 &&
                    f.BaseProvinceId == f.ProvinceId && f.ProvinceId <= map.ProvinceCount &&
                    c.NationById(f.NationId) is { } owner && controls[f.ProvinceId] == owner.MapIndex) continue;
                if (!SupportTypeCatalog.TryGet(f.TypeId, out var type) || !SupportCore.Enabled(c, type)) continue;
                grounds ??= pool.WithdrawGrounds;
                battles ??= BattleProvincesPooled(c, pool);
                // A handful of routes is cheaper to read directly. Large passes make
                // many repeated reads against the same diplomatic tables.
                if (routeRelations is null && grounds.Count >= 4 && !grounds.ContainsKey(f.NationId))
                {
                    routeRelations = pool.AdvanceRelations;
                    routeRelations.Rebuild(c);
                    if (Campaign.StageOverdue()) yield return 0;
                }
                var g = GroundOf(c, f.NationId, grounds, battles, pool, routeRelations);
                if (g is null) continue;
                var at = At(f);
                if (!g.Valid(at)) continue;

                if (g.Enterable(at))
                {
                    // Back on ground of its own side: whatever was lost is lost, and nothing more is.
                    f.Overrun = false;
                    if (f.CutOff)
                    {
                        f.CutOff = false;
                        if (f.Route.Count == 0) StartDeploying(f, type);
                    }
                }
                else if (!OverWater(f) && (f.CutOff || !f.Overrun || f.Route.Count == 0 || !g.Passing(f, f.Route[0])))
                {
                    // Standing on ground it may not stand on: a fresh loss the hourly pass has not seen
                    // yet, or a cut-off formation looking for a way out again today.
                    WithdrawOne(c, g, f, type);
                    if (i + 1 < formations.Count && Campaign.StageOverdue()) yield return 0;
                }
                if (f.CutOff) continue;

                if (f.Route.Count > 0) Step(c, g, f, type);
                else if (f.DeployDaysLeft > 0)
                {
                    if (!g.Enterable(at)) continue;
                    f.DeployDaysLeft--;
                    if (f.DeployDaysLeft == 0) { f.BaseProvinceId = at; c.MarkStrategicChange(); }
                }
                else if (f.BaseProvinceId != at && g.Enterable(at))
                {
                    // Standing, not deploying, and no base: an old save's formation or one stopped on
                    // the road by a lost destination. It works from where it stands.
                    f.BaseProvinceId = at;
                }
                if ((++ops & 7) == 7 && i + 1 < formations.Count && Campaign.StageOverdue()) yield return 0;
            }
        }
        finally
        {
            formations.Clear();
            routeRelations?.Clear();
            if (grounds is not null) pool.ReturnGrounds(grounds);
        }
    }

    private static void StartDeploying(SupportFormation f, SupportTypeDefinition type)
    {
        f.BaseProvinceId = -1;
        f.MoveProgress = 0f;
        f.SeaCourseMask = 0;
        f.DeployDaysLeft = Math.Max(0, type.DeployDays);
        if (f.DeployDaysLeft == 0) f.BaseProvinceId = At(f);
    }

    private static void Step(Campaign c, Ground g, SupportFormation f, SupportTypeDefinition type)
    {
        if (f.RouteModes.Count != f.Route.Count) RepairModes(f);
        var at = At(f);
        var next = f.Route[0];
        var planned = (SupportMoveMode)f.RouteModes[0];
        // A passage not yet begun sails only if the water is still open to it today: a strait
        // shut since the order was given keeps the ship in port, and the way is looked for again.
        var sailing = planned == SupportMoveMode.Sea && f.MoveProgress <= 0f;
        var blocked = !g.Passing(f, next) || !g.Enterable(f.Route[^1]) || sailing && CourseOf(c, at, next, g.Shut) is null;
        if (blocked)
        {
            if (f.MoveProgress > 0f && g.Passing(f, next) && !g.Enterable(f.Route[^1]))
            {
                // Only the place it was going has fallen; the province, the harbour or the
                // airfield ahead is still its side's. It finishes the step it is on and deploys
                // there - a wing on the first hop of four does not fly back to where it set out
                // because the fourth airfield fell, nor a ship five days out sail five days home
                // past an open port.
                var mode0 = f.RouteModes[0];
                f.Route.Clear(); f.RouteModes.Clear();
                f.Route.Add(next); f.RouteModes.Add(mode0);
                DiagnosticLogs.Write("orders", $"SUPPORT_STOP_AHEAD formation={f.Id} nation={g.Nation.Tag} at={next}");
            }
            // A ship or a ferry flight with no harbour or airfield of its side behind it either goes
            // on: there is nowhere to turn back to, and it is dealt with where it comes ashore.
            else if (!(OverWater(f) && !g.Enterable(at)))
            {
                // The road ahead has fallen, or the place it was going and it is not yet on its
                // way. Find another way to the same place from here; with none, stop - and deploy
                // here if here is ours to stand on.
                Replan(c, g, f, type, at);
                return;
            }
        }
        if (sailing) f.SeaCourseMask = g.Shut;
        var pace = PaceOf(g, type, at, next, planned, out var mode, f.SeaCourseMask);
        f.RouteModes[0] = (int)mode;
        f.MoveProgress += pace;
        if (f.MoveProgress < Arrived) return;
        var land = mode is SupportMoveMode.Land or SupportMoveMode.Rail;
        var carry = land ? Math.Clamp(f.MoveProgress - 1f, 0f, MaxCarry) : 0f;
        f.ProvinceId = next;
        f.StateMapIndex = g.Map.ProvinceToState[next];
        f.SeaCourseMask = 0;
        f.Route.RemoveAt(0);
        f.RouteModes.RemoveAt(0);
        f.MoveProgress = land && f.Route.Count > 0 && (SupportMoveMode)f.RouteModes[0] is SupportMoveMode.Land or SupportMoveMode.Rail
            ? carry : 0f;
        if (f.Route.Count > 0) return;
        StartDeploying(f, type);
        c.MarkStrategicChange();
    }

    [ThreadStatic] private static List<int> _replanOnwardScratch;
    [ThreadStatic] private static List<int> _replanOnwardModesScratch;

    private static void Replan(Campaign c, Ground g, SupportFormation f, SupportTypeDefinition type, int at)
    {
        var goal = f.Route[^1];
        if (OverWater(f))
        {
            // Half-way across a sea or along a flight, the harbour or airfield ahead has fallen.
            // Dropping the share already made would put the card back in the port it left that
            // very day - a jump of up to a whole ocean. Instead it turns about where it is: the
            // fallen point becomes where it came from, the port it left where it is going, and
            // the share still to go back is the share already made. From there it goes on to
            // its destination another way, if it still has one.
            var ahead = f.Route[0];
            var mode = f.RouteModes[0];
            var back = M.Clamp(1f - f.MoveProgress, 0.0001f, 1f);
            f.ProvinceId = ahead;
            f.StateMapIndex = g.Map.ProvinceToState[ahead];
            f.Route.Clear(); f.RouteModes.Clear();
            f.Route.Add(at); f.RouteModes.Add(mode);
            f.MoveProgress = back;
            if (goal != at && g.Enterable(goal))
            {
                var onward = _replanOnwardScratch ??= new List<int>(16);
                var onwardModes = _replanOnwardModesScratch ??= new List<int>(16);
                onward.Clear();
                onwardModes.Clear();
                if (Plan(g, type, at, goal, onward, onwardModes, out _, corridor: f.Overrun).Length == 0)
                {
                    f.Route.AddRange(onward); f.RouteModes.AddRange(onwardModes);
                }
                onward.Clear();
                onwardModes.Clear();
            }
            DiagnosticLogs.Write("orders", $"SUPPORT_TURN_BACK formation={f.Id} nation={g.Nation.Tag} toward={at} goal={goal}");
            return;
        }
        f.Route.Clear(); f.RouteModes.Clear(); f.MoveProgress = 0f; f.SeaCourseMask = 0;
        if (g.Enterable(goal) && Plan(g, type, at, goal, f.Route, f.RouteModes, out _, corridor: f.Overrun).Length == 0 && f.Route.Count > 0) return;
        f.Route.Clear(); f.RouteModes.Clear();
        if (g.Enterable(at)) StartDeploying(f, type);
        else WithdrawOne(c, g, f, type);
    }

    // ------------------------------------------------------------------ withdrawal

    /// <summary>
    /// Every formation standing on ground it may not stand on that has not yet been dealt with:
    /// it pays the overrun once if the enemy took the ground, and leaves - by road to the nearest
    /// province of its own that does not touch the enemy, or by air within its ferry range - or,
    /// with no way out, is cut off where it stands. Replaces the jump of SupportRepatriation, and
    /// runs every step so that nothing projects from lost ground for even an hour.
    /// </summary>
    public static int Withdraw(Campaign c)
    {
        var map = c?.ProvinceMap;
        if (map is null) return 0;
        var formations = c.SupportFormations;
        var count = formations.Count;
        if (count == 0) return 0;
        var controls = c.ProvinceController ?? map.ProvinceToNation;
        var destroyed = map.DestroyedByProvince;
        var provinceCount = map.ProvinceCount;

        // Zero-alloc hourly fast path: if every formation is cut off, over water, or standing on
        // dry undestroyed ground it is allowed to enter (own ground or military access / coalition),
        // skip sorting, BattleSet bitset allocation, and full Ground construction completely.
        if (!AnyFormationNeedsWithdrawCheck(c, map, formations, controls, destroyed, provinceCount))
            return 0;

        var pool = c.Caches.SupportStep;
        Dictionary<int, Ground> grounds = null;
        BattleSet battles = null;
        var changed = 0;
        try
        {
            var ordered = InIdOrder(c);
            for (var i = 0; i < ordered.Count; i++)
            {
                var f = ordered[i];
                if (f.CutOff || OverWater(f)) continue;
                var at = At(f);
                if (at <= 0 || at > provinceCount) continue;
                var nation = c.NationById(f.NationId);
                if (nation is null) continue;
                var code = controls[at];
                if (!map.IsWater(at) && (destroyed is null || at >= destroyed.Length || !destroyed[at]) &&
                    (code == nation.MapIndex || MilitaryAccess.CanEnter(c, nation.Id, code)))
                    continue;
                if (!SupportTypeCatalog.TryGet(f.TypeId, out var type) || !SupportCore.Enabled(c, type)) continue;
                grounds ??= pool.WithdrawGrounds;
                battles ??= BattleProvincesPooled(c, pool);
                var g = GroundOf(c, f.NationId, grounds, battles, pool);
                if (g is null || g.Enterable(at)) continue;
                // Already leaving by a road that is still open: it has paid, and it is going.
                if (f.Route.Count > 0 && f.Overrun && g.Passing(f, f.Route[0])) continue;
                WithdrawOne(c, g, f, type);
                changed++;
            }
        }
        finally
        {
            if (grounds is not null) pool.ReturnGrounds(grounds);
        }
        return changed;
    }

    internal static IEnumerable<int> WithdrawStages(Campaign c)
    {
        var pass = c?.Caches.SupportPass;
        if (pass is not null) pass.LastWithdrawChanged = 0;
        var map = c?.ProvinceMap;
        if (map is null) yield break;
        var formations = c.SupportFormations;
        if (formations.Count == 0) yield break;
        var controls = c.ProvinceController ?? map.ProvinceToNation;
        var destroyed = map.DestroyedByProvince;
        var provinceCount = map.ProvinceCount;
        if (!AnyFormationNeedsWithdrawCheck(c, map, formations, controls, destroyed, provinceCount))
            yield break;

        var pool = c.Caches.SupportStep;
        var ordered = pass.MovementOrdered;
        InIdOrderInto(c, ordered);
        Dictionary<int, Ground> grounds = null;
        BattleSet battles = null;
        var changed = 0;
        try
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                var f = ordered[i];
                if (f.CutOff || OverWater(f)) continue;
                var at = At(f);
                if (at <= 0 || at > provinceCount) continue;
                var nation = c.NationById(f.NationId);
                if (nation is null) continue;
                var code = controls[at];
                if (!map.IsWater(at) && (destroyed is null || at >= destroyed.Length || !destroyed[at]) &&
                    (code == nation.MapIndex || MilitaryAccess.CanEnter(c, nation.Id, code)))
                    continue;
                if (!SupportTypeCatalog.TryGet(f.TypeId, out var type) || !SupportCore.Enabled(c, type)) continue;
                grounds ??= pool.WithdrawGrounds;
                battles ??= BattleProvincesPooled(c, pool);
                var g = GroundOf(c, f.NationId, grounds, battles, pool);
                if (g is null || g.Enterable(at)) continue;
                if (f.Route.Count > 0 && f.Overrun && g.Passing(f, f.Route[0])) continue;
                WithdrawOne(c, g, f, type);
                changed++;
                if (i + 1 < ordered.Count && Campaign.StageOverdue()) yield return 0;
            }
            pass.LastWithdrawChanged = changed;
        }
        finally
        {
            ordered.Clear();
            if (grounds is not null) pool.ReturnGrounds(grounds);
        }
    }

    private static bool AnyFormationNeedsWithdrawCheck(Campaign c, ProvinceTopology map,
        List<SupportFormation> formations, ushort[] controls, bool[] destroyed, int provinceCount)
    {
        for (var i = 0; i < formations.Count; i++)
        {
            var f = formations[i];
            if (f.CutOff || OverWater(f)) continue;
            var at = At(f);
            if (at <= 0 || at > provinceCount) continue;
            var nation = c.NationById(f.NationId);
            if (nation is null) continue;
            var code = controls[at];
            if (!map.IsWater(at) && (destroyed is null || at >= destroyed.Length || !destroyed[at]) &&
                (code == nation.MapIndex || MilitaryAccess.CanEnter(c, nation.Id, code)))
                continue;
            return true;
        }
        return false;
    }

    private static void EnsureCutOffCache(Campaign c, CampaignCaches.SupportPassCache pass, BattleSet battles)
    {
        var d = c.Defines;
        var map = c.ProvinceMap;
        var mapRev = c.MapRevision;
        var warRev = c.WarRevision;
        var allyRev = c.AllianceRevision;
        var protVer = DiplomaticRelation.ProtectorMutationVersion;
        var treatyVer = DiplomaticRelation.TreatyMutationVersion;
        var seaRev = SeaPassageCatalog.Revision;
        var destCount = c.DestroyedProvinces.Count;
        var battleWords = battles.Words;
        var wordCount = battleWords.Length;

        var mapChanged = !ReferenceEquals(pass.CutOffMap, map);
        var structureMatch = !mapChanged &&
            pass.CutOffMapRevision == mapRev &&
            pass.CutOffWarRevision == warRev &&
            pass.CutOffAllianceRevision == allyRev &&
            pass.CutOffProtectorVersion == protVer &&
            pass.CutOffTreatyVersion == treatyVer &&
            pass.CutOffSeaPassageRevision == seaRev &&
            pass.CutOffDestroyedCount == destCount &&
            pass.CutOffPortDays == d.LongRangePortDays &&
            pass.CutOffSeaKm == d.LongRangeSeaKmPerDay &&
            pass.CutOffAirKm == d.LongRangeAirKmPerDay &&
            pass.CutOffFerryFactor == d.LongRangeFerryRangeFactor &&
            pass.CutOffFerryMin == d.LongRangeFerryMinKm &&
            pass.CutOffFerryMax == d.LongRangeFerryMaxKm &&
            pass.CutOffSlackKm == d.LongRangeReachSlackKm;
        if (structureMatch &&
            pass.CutOffBattleWordCount == wordCount &&
            (wordCount == 0 || pass.CutOffBattleWords.AsSpan(0, wordCount).SequenceEqual(battleWords)))
            return;

        // If only active battles changed while map/diplomacy/straits stayed identical, new battles
        // can only close paths, never unblock a cut-off search that already failed. Only drop the
        // failure caches when at least one existing battle ended.
        var onlyNewBattles = false;
        if (structureMatch && pass.CutOffBattleWordCount == wordCount)
        {
            onlyNewBattles = true;
            var prev = pass.CutOffBattleWords;
            for (var wi = 0; wi < wordCount; wi++)
            {
                if ((prev[wi] & ~battleWords[wi]) != 0)
                {
                    onlyNewBattles = false;
                    break;
                }
            }
        }
        if (!onlyNewBattles)
        {
            pass.CutOffFailed.Clear();
            pass.CutOffOrder.Clear();
            pass.CutOffGlobalEpoch++;
            if (mapChanged)
            {
                pass.PocketCutOffFailed.Clear();
                pass.PocketCutOffOrder.Clear();
            }
        }
        pass.CutOffMap = map;
        pass.CutOffMapRevision = mapRev;
        pass.CutOffWarRevision = warRev;
        pass.CutOffAllianceRevision = allyRev;
        pass.CutOffProtectorVersion = protVer;
        pass.CutOffTreatyVersion = treatyVer;
        pass.CutOffSeaPassageRevision = seaRev;
        pass.CutOffDestroyedCount = destCount;
        pass.CutOffPortDays = d.LongRangePortDays;
        pass.CutOffSeaKm = d.LongRangeSeaKmPerDay;
        pass.CutOffAirKm = d.LongRangeAirKmPerDay;
        pass.CutOffFerryFactor = d.LongRangeFerryRangeFactor;
        pass.CutOffFerryMin = d.LongRangeFerryMinKm;
        pass.CutOffFerryMax = d.LongRangeFerryMaxKm;
        pass.CutOffSlackKm = d.LongRangeReachSlackKm;
        pass.CutOffBattleWordCount = wordCount;
        if (wordCount > 0)
        {
            if (pass.CutOffBattleWords.Length < wordCount)
                pass.CutOffBattleWords = new ulong[wordCount + 16];
            battleWords.CopyTo(pass.CutOffBattleWords);
        }
    }

    private const int MaxPocketCacheProvinces = 2048;
    [ThreadStatic] private static int[] _watchStamp;
    [ThreadStatic] private static int _watchGen;
    [ThreadStatic] private static List<int> _watchListScratch;

    private static int[] BuildWatchProvinces(ProvinceTopology map, List<int> reached)
    {
        var size = map.ProvinceCount + 1;
        if (_watchStamp is null || _watchStamp.Length < size)
        {
            _watchStamp = new int[size];
            _watchGen = 0;
        }
        if (++_watchGen == int.MaxValue)
        {
            Array.Clear(_watchStamp, 0, _watchStamp.Length);
            _watchGen = 1;
        }
        var gen = _watchGen;
        var list = _watchListScratch ??= new List<int>(512);
        list.Clear();
        var count = reached.Count;
        for (var i = 0; i < count; i++)
        {
            var p = reached[i];
            if (p > 0 && p < size && _watchStamp[p] != gen)
            {
                _watchStamp[p] = gen;
                list.Add(p);
            }
            foreach (var n in map.Neighbors[p])
            {
                if (n > 0 && n < size && _watchStamp[n] != gen)
                {
                    _watchStamp[n] = gen;
                    list.Add(n);
                }
            }
        }
        return list.ToArray();
    }

    private static ulong ComputeWatchStateHash(int[] watchProvinces, ushort[] controls, bool[] destroyed, BattleSet battles)
    {
        var hash = FnvOffsetBasis64;
        for (var i = 0; i < watchProvinces.Length; i++)
        {
            var p = watchProvinces[i];
            hash ^= (uint)p;
            hash *= FnvPrime64;
            hash ^= controls[p];
            hash *= FnvPrime64;
            var isDestroyed = destroyed is not null && p < destroyed.Length && destroyed[p] ? 1UL : 0UL;
            var inBattle = battles.Contains(p) ? 2UL : 0UL;
            hash ^= isDestroyed | inBattle;
            hash *= FnvPrime64;
        }
        return hash;
    }

    private static void StorePocketCutOff(CampaignCaches.SupportPassCache pass,
        CampaignCaches.SupportPassCache.PocketCutOffKey key,
        CampaignCaches.SupportPassCache.PocketCutOffEntry entry)
    {
        if (pass.PocketCutOffFailed.ContainsKey(key))
        {
            pass.PocketCutOffFailed[key] = entry;
            return;
        }
        while (pass.PocketCutOffFailed.Count >= CampaignCaches.SupportPassCache.MaxCutOffEntries &&
               pass.PocketCutOffOrder.Count > 0)
        {
            var oldest = pass.PocketCutOffOrder.Dequeue();
            pass.PocketCutOffFailed.Remove(oldest);
        }
        if (pass.PocketCutOffOrder.Count > CampaignCaches.SupportPassCache.MaxCutOffEntries * 4)
        {
            pass.PocketCutOffFailed.Clear();
            pass.PocketCutOffOrder.Clear();
        }
        pass.PocketCutOffFailed[key] = entry;
        pass.PocketCutOffOrder.Enqueue(key);
    }

    private static void StoreCutOffFailed(CampaignCaches.SupportPassCache pass,
        CampaignCaches.SupportPassCache.CutOffSearchKey key)
    {
        if (pass.CutOffFailed.Contains(key)) return;
        while (pass.CutOffFailed.Count >= CampaignCaches.SupportPassCache.MaxCutOffEntries &&
               pass.CutOffOrder.Count > 0)
        {
            var oldest = pass.CutOffOrder.Dequeue();
            pass.CutOffFailed.Remove(oldest);
        }
        if (pass.CutOffOrder.Count > CampaignCaches.SupportPassCache.MaxCutOffEntries * 4)
        {
            pass.CutOffFailed.Clear();
            pass.CutOffOrder.Clear();
        }
        pass.CutOffFailed.Add(key);
        pass.CutOffOrder.Enqueue(key);
    }

    internal static void WithdrawOne(Campaign c, Ground g, SupportFormation f, SupportTypeDefinition type)
    {
        var at = At(f);
        if (g.HostileHeld(at) && !f.Overrun)
        {
            f.Strength = M.Clamp01(f.Strength * (1f - M.Clamp01(c.Defines.LongRangeOverrunLoss)));
            Overruns++;
            DiagnosticLogs.Write("orders", $"SUPPORT_OVERRUN formation={f.Id} nation={g.Nation.Tag} province={at} strength={f.Strength:0.00}");
        }
        // Losing ground to a country that is merely no longer letting us in costs nothing but the move.
        f.Overrun = true;
        f.BaseProvinceId = -1;
        f.DeployDaysLeft = 0;
        // A road out that is still open is kept: the column is already on it.
        if (f.Route.Count > 0 && g.Passing(f, f.Route[0]) && g.Enterable(f.Route[^1])) { f.CutOff = false; return; }
        f.Route.Clear(); f.RouteModes.Clear(); f.MoveProgress = 0f; f.SeaCourseMask = 0;

        var pass = c.Caches.SupportPass;
        EnsureCutOffCache(c, pass, g.Battles);
        var ferryBits = type.Movement == SupportMoveMode.Air ? BitConverter.SingleToInt32Bits(FerryKm(c, type)) : 0;
        var seatSig = (g.Nation.GovernmentSeatProvinceId * 397) ^ g.Nation.CapitalProvinceId;

        CampaignCaches.SupportPassCache.PocketCutOffKey pocketKey = default;
        var usePocket = type.Movement != SupportMoveMode.Air;
        if (usePocket)
        {
            pocketKey = new CampaignCaches.SupportPassCache.PocketCutOffKey(g.Nation.Id, at, (int)type.Movement, g.Shut, seatSig);
            if (pass.PocketCutOffFailed.TryGetValue(pocketKey, out var pocket))
            {
                if ((!pocket.HadDepartures || pocket.GlobalEpoch == pass.CutOffGlobalEpoch) &&
                    pocket.PassableHash == g.PassableHash &&
                    pocket.HostileHash == g.HostileHash &&
                    ComputeWatchStateHash(pocket.WatchProvinces, g.Controls, g.Map.DestroyedByProvince, g.Battles) == pocket.WatchStateHash)
                {
                    if (!f.CutOff)
                    {
                        f.CutOff = true;
                        CutOffs++;
                        DiagnosticLogs.Write("orders", $"SUPPORT_CUT_OFF formation={f.Id} nation={g.Nation.Tag} province={at}");
                    }
                    return;
                }
                pass.PocketCutOffFailed.Remove(pocketKey);
            }
        }

        var cutKey = new CampaignCaches.SupportPassCache.CutOffSearchKey(g.Nation.Id, at, (int)type.Movement, g.Shut, seatSig, ferryBits);
        if (pass.CutOffFailed.Contains(cutKey))
        {
            if (!f.CutOff)
            {
                f.CutOff = true;
                CutOffs++;
                DiagnosticLogs.Write("orders", $"SUPPORT_CUT_OFF formation={f.Id} nation={g.Nation.Tag} province={at}");
            }
            return;
        }

        var near = NearbySafeProvince(g, type, at);
        int target;
        bool away;
        var hadDepartures = false;
        var checkedDepartures = false;
        if (near > 0)
        {
            target = near;
            if (type.Movement == SupportMoveMode.Air)
            {
                away = SupportCore.DistanceKm(c, at, target) > FerryKm(c, type)
                    ? FerryHops(g, type, at, target, f.Route, f.RouteModes)
                    : Plan(g, type, at, target, f.Route, f.RouteModes, out _, corridor: true).Length == 0;
            }
            else
            {
                var start = f.Route.Count;
                _outbound.PathTo(target, f.Route);
                AddLandModes(g, type, at, f.Route, start, f.RouteModes);
                away = true;
            }
        }
        else
        {
            var seat = CapitalCore.SupplyOriginProvinceId(g.Campaign, g.Nation);
            target = seat > 0 && seat != at && g.Enterable(seat) && !g.Battles.Contains(seat) ? seat : -1;
            if (target <= 0)
            {
                away = false;
            }
            else if (type.Movement == SupportMoveMode.Air)
            {
                away = SupportCore.DistanceKm(c, at, target) > FerryKm(c, type)
                    ? FerryHops(g, type, at, target, f.Route, f.RouteModes)
                    : Plan(g, type, at, target, f.Route, f.RouteModes, out _, corridor: true).Length == 0;
            }
            else
            {
                away = PlanSeaFromExistingOutbound(g, type, at, target, _outbound, f.Route, f.RouteModes, corridor: true, out hadDepartures).Length == 0;
                checkedDepartures = true;
            }
        }

        if (away && f.Route.Count > 0)
        {
            if (f.CutOff) f.CutOff = false;
            Withdrawals++;
            DiagnosticLogs.Write("orders", $"SUPPORT_WITHDRAW formation={f.Id} nation={g.Nation.Tag} from={at} to={target}");
            return;
        }
        f.Route.Clear(); f.RouteModes.Clear();
        if (usePocket && _outbound is not null && _outbound.Reached.Count <= MaxPocketCacheProvinces)
        {
            if (!checkedDepartures)
                hadDepartures = Ports(c, g.Shut, _outbound, CoastalOf(g.Map), _portsDepScratch ??= new List<(int, int)>(PortsConsidered)).Count > 0;
            var watchProvinces = BuildWatchProvinces(g.Map, _outbound.Reached);
            var watchHash = ComputeWatchStateHash(watchProvinces, g.Controls, g.Map.DestroyedByProvince, g.Battles);
            StorePocketCutOff(pass, pocketKey, new CampaignCaches.SupportPassCache.PocketCutOffEntry(
                g.PassableHash, g.HostileHash, hadDepartures, pass.CutOffGlobalEpoch, watchProvinces, watchHash));
        }
        else
        {
            StoreCutOffFailed(pass, cutKey);
        }
        if (!f.CutOff)
        {
            f.CutOff = true;
            CutOffs++;
            DiagnosticLogs.Write("orders", $"SUPPORT_CUT_OFF formation={f.Id} nation={g.Nation.Tag} province={at}");
        }
    }

    private static int NearbySafeProvince(Ground g, SupportTypeDefinition type, int at)
    {
        if (type.Movement == SupportMoveMode.Air)
        {
            var ferry = FerryKm(g.Campaign, type);
            var map = g.Map;
            var originLat = map.CenterOf(at).Latitude;
            int best = -1, fallback = -1, last = -1;
            float bestKm = float.MaxValue, fallbackKm = float.MaxValue, lastKm = float.MaxValue;
            foreach (var code in g.Passable)
            {
                var held = CampaignIntel.ProvincesHeldBy(g.Campaign, g.Controls, code);
                for (var i = 0; i < held.Length; i++)
                {
                    var p = held[i];
                    if (p == at || map.IsWater(p) || g.Destroyed(p) || g.Battles.Contains(p)) continue;
                    if (MathF.Abs(map.CenterOf(p).Latitude - originLat) * 111.0f > ferry) continue;
                    var km = SupportCore.DistanceKm(g.Campaign, at, p);
                    if (km > ferry) continue;
                    var quiet = !g.BordersEnemy(p);
                    if (g.Own(p) && quiet && (km < bestKm || (km == bestKm && p < best))) { best = p; bestKm = km; }
                    else if (quiet && (km < fallbackKm || (km == fallbackKm && p < fallback))) { fallback = p; fallbackKm = km; }
                    else if (g.Own(p) && (km < lastKm || (km == lastKm && p < last))) { last = p; lastKm = km; }
                }
            }
            return best > 0 ? best : fallback > 0 ? fallback : last;
        }
        var search = _outbound ??= new Search();
        search.Run(g, at, corridor: true, stopOnFirstOwnQuiet: true);
        int sideQuiet = -1, ownAny = -1;
        var reached = search.Reached;
        for (var i = 0; i < reached.Count; i++)
        {
            var p = reached[i];
            if (p == at || g.Battles.Contains(p) || !g.Enterable(p)) continue;
            var quiet = !g.BordersEnemy(p);
            if (g.Own(p) && quiet) return p;
            if (quiet && sideQuiet < 0) sideQuiet = p;
            if (g.Own(p) && ownAny < 0) ownAny = p;
        }
        return sideQuiet > 0 ? sideQuiet : ownAny;
    }

    /// <summary>
    /// Ferry legs home for a wing with nothing of its side within one flight: each leg to a city
    /// airfield on ground nobody we fight holds, within the ferry range and at least a hundred
    /// kilometres nearer home, the last onto the goal - the way a wing is really ferried, across
    /// neutral airfields. Cities rather than every province, because a cut-off wing asks again
    /// every day and a search over every province of the world each time would be the day's
    /// slowest thing. Fills the route; false when there is no such chain.
    /// </summary>
    private static bool FerryHops(Ground g, SupportTypeDefinition type, int from, int goal, List<int> route, List<int> modes)
    {
        var c = g.Campaign;
        var ferry = FerryKm(c, type);
        var airfields = CityCatalog.ProvincesOf(g.Map);
        var start = route.Count;
        var at = from;
        // Eight legs is a wing across the widest ocean the game has; more is no withdrawal.
        for (var leg = 0; leg < 8; leg++)
        {
            var left = SupportCore.DistanceKm(c, at, goal);
            if (left <= ferry)
            {
                route.Add(goal); modes.Add((int)SupportMoveMode.Air);
                return true;
            }
            int next = -1; var nextLeft = left - 100f;
            foreach (var p in airfields)
            {
                if (p <= 0 || p > g.Map.ProvinceCount || p == at || !g.Crossable(p) || g.Battles.Contains(p)) continue;
                if (SupportCore.DistanceKm(c, at, p) > ferry) continue;
                var remaining = SupportCore.DistanceKm(c, p, goal);
                if (remaining < nextLeft || remaining == nextLeft && p < next) { next = p; nextLeft = remaining; }
            }
            if (next <= 0) break;
            route.Add(next); modes.Add((int)SupportMoveMode.Air);
            at = next;
        }
        route.RemoveRange(start, route.Count - start);
        modes.RemoveRange(start, modes.Count - start);
        return false;
    }

    // ------------------------------------------------------------------ the computer

    /// <summary>
    /// Where the computer's formations stand, reviewed every <see cref="Defines.AiLongRangeRepositionDays"/>
    /// days for every country at war that nobody plays - the whole coalition, not its two leaders:
    ///
    ///   - a formation whose reach covers no battle and no front province of its wars goes to the
    ///     nearest province (by days on the road, or straight for a wing) from which it would,
    ///     standing back <see cref="Defines.AiLongRangeStandoffShare"/> of its reach so the next
    ///     fortnight's front does not walk out of it; never on the front itself unless it is a
    ///     gun of less than <see cref="Defines.AiLongRangeFrontlineMaxRangeKm"/> km;
    ///   - a SAM brigade covering no ground the enemy's strike arm can reach goes to the most
    ///     populous region that the enemy can and nobody covers yet.
    /// One order per formation per review, by the same command as a player's, and nothing on the
    /// road is re-planned. At peace nothing moves: the review is for wars.
    /// </summary>
    internal sealed class RepositionScratch
    {
        public int LastRoadChosen;
        public int LastDriveOrdered;
        public int LastSeaChosen;
        public int LastAirOrdered;
        public int LastAirNearest;
        public readonly int[] SeaTopProvs = new int[4];
        public readonly float[] SeaTopKm = new float[4];
        public float[] Near = Array.Empty<float>();
        public readonly List<int> Within = new();
        public float[] RoadDays = Array.Empty<float>();
        public readonly List<int> RoadTouched = new();
        public readonly PriorityQueue<int, (float, int)> Queue = new();
        public readonly Dictionary<(int Origin, float Standoff, bool MayTouch, float Speed), int> RoadMemo = new();
        public readonly Dictionary<(int Origin, float Standoff, bool MayTouch), int> SeaMemo = new();
        public readonly Dictionary<(int Origin, float Standoff, bool MayTouch, float Ferry), List<int>> AirMemo = new();
        public readonly Dictionary<(int, int), CachedGroundPlan> PlanMemo = new();
        public ulong[] TargetBits = Array.Empty<ulong>();
        public readonly List<int> Targets = new();
        public readonly List<(SupportFormation Formation, SupportTypeDefinition Type)> Idle = new();
        public readonly List<(SupportFormation Formation, SupportTypeDefinition Type)> Sams = new();
        public readonly LongRangeStrikes.Plan StrikePlan = new();
        public readonly Dictionary<int, LongRangeStrikes.Sides> StrikeSides = new();
        public readonly List<(ushort OwnerMap, int Province, float Reach, float Lat)> AllStrikers = new();
        public readonly Dictionary<int, List<ScenarioState>> StatesByOwnerMap = new();
        public readonly Stack<List<ScenarioState>> StatesListPool = new();
        public readonly List<(SupportFormation Formation, SupportTypeDefinition Type)> CoverSpare = new();
        public readonly List<(int Province, float Reach, float Lat)> CoverStrikers = new();
        public readonly Dictionary<int, List<int>> CoverHeld = new();
        public readonly List<ScenarioState> CoverRegions = new();
        public readonly List<(int Province, float Reach, float Lat)> CoverGuarded = new();
        public readonly Dictionary<int, int> CoverAnchors = new();
        public readonly Dictionary<int, (int Anchor, float Lat, bool Eligible)> CoverRegionAnchors = new();
        public readonly RelocatePreview PreviewScratch = new();
        public readonly Dictionary<(int Comp, float Standoff, bool MayTouch), bool> CompSuitMemo = new();
        public readonly Dictionary<(float Standoff, bool MayTouch), (int Count, int FirstProv)> SuitSummaryMemo = new();
        public readonly Stack<List<int>> AirPool = new();
        public readonly Stack<CachedGroundPlan> PlanPool = new();
        public bool HasStrikeSides;
        public bool HasAllStrikers;
        public bool HasStatesByOwnerMap;

        public void ResetPlanMemo()
        {
            if (PlanMemo.Count == 0) return;
            foreach (var entry in PlanMemo.Values)
            {
                entry.Route.Clear();
                entry.Modes.Clear();
                entry.Args = Array.Empty<object>();
                entry.Refusal = "";
                if (PlanPool.Count < 256) PlanPool.Push(entry);
            }
            PlanMemo.Clear();
        }

        public void ResetAirMemo()
        {
            if (AirMemo.Count == 0) return;
            foreach (var list in AirMemo.Values)
            {
                list.Clear();
                if (AirPool.Count < 256) AirPool.Push(list);
            }
            AirMemo.Clear();
        }

        public List<int> RentAirHops()
        {
            var list = AirPool.Count > 0 ? AirPool.Pop() : new List<int>(4);
            list.Clear();
            return list;
        }
    }

    internal static float[] Rules(Defines d) => new[]
    {
        d.LongRangeSeaKmPerDay, d.LongRangePortDays, d.LongRangeAirKmPerDay, d.LongRangeFerryRangeFactor,
        d.LongRangeFerryMinKm, d.LongRangeFerryMaxKm, d.LongRangeOverrunLoss, d.LongRangeReachSlackKm,
        d.LongRangeBasingBase, d.LongRangeBasingPerBarracks, d.LongRangeBasingPerCity, d.SupportTrainingSlots,
        d.AiLongRangeRepositionDays, d.AiLongRangeStandoffShare, d.AiLongRangeFrontlineMaxRangeKm
    };

    internal static readonly float[] DefaultRules = Rules(new Defines());
}
