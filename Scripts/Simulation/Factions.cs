using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    /// <summary>
    /// The history/factions entry this country was founded from on the first day, or empty. A
    /// faction is a real power that held ground of its own on 1 January 2024 without being a
    /// recognised state - the Houthis in Sanaa, the Rapid Support Forces in Darfur - and the id
    /// is what lets the interface say so, and say who it is.
    /// </summary>
    public string FactionId = "";
}

/// <summary>One de facto power of the bookmark: who it is, whose ground it holds, and how it stands with that state.</summary>
public sealed class FactionDefinition
{
    public string Id = "";
    public string Tag = "";
    public string Name = "";
    public string Description = "";
    public string Parent = "";
    public string Colour = "#6E7B8B";
    public string Capital = "";
    public float CapitalLatitude = float.NaN;
    public float CapitalLongitude = float.NaN;
    /// <summary>Where the parent government actually sat, when the war had moved it: Port Sudan, Aden.</summary>
    public string ParentCapital = "";
    public float ParentCapitalLatitude = float.NaN;
    public float ParentCapitalLongitude = float.NaN;
    public string Government = "provisional_government";
    public string Ideology = "nationalism";
    public List<string> Peoples = new();
    /// <summary>Whole regions it owns.</summary>
    public List<string> Regions = new();
    /// <summary>Areas it owns: every province of the parent's whose middle lies inside one of these (longitude, latitude) rings.</summary>
    public List<(float Longitude, float Latitude)[]> Areas = new();
    /// <summary>Areas inside its regions that it does not own - a port the government still holds.</summary>
    public List<(float Longitude, float Latitude)[]> Except = new();
    /// <summary>Ground of the parent's it holds at war without owning it: the Rapid Support Forces in Khartoum.</summary>
    public List<string> HoldsRegions = new();
    public List<(float Longitude, float Latitude)[]> Holds = new();
    /// <summary>"war", "truce" or "peace".</summary>
    public string Relation = "war";
    public string WarName = "";
    public int TruceDays = 365;
    /// <summary>The share of the parent's formations that are the faction's on the first day, and the militia it stands up besides.</summary>
    public float ArmyShare;
    public int Militia;
    /// <summary>Fighters under arms of its own, stood up as formations of the parent's size: the parent's order of battle never counted them.</summary>
    public int Fighters;
    /// <summary>
    /// The people who live under the faction, when the data knows it better than the regions it
    /// is cut out of do ("population"). Zero: whatever its carved regions hold.
    /// </summary>
    public long Population;
    /// <summary>
    /// The economy under it in billions ("gdp"), when the parent's output per head says nothing about
    /// it: Gaza cut out of Israel came out with Israel's productivity, a hundred billion. Its treasury
    /// is the parent's in the same proportion. Unset: the parent's share by people.
    /// </summary>
    public float Gdp = float.NaN;
    /// <summary>Additional wartime formations stood up for the parent government when this civil war opens.</summary>
    public int ParentFighters;
    /// <summary>Factions against which this faction joins its parent's active war as a co-belligerent (e.g. STC fighting HTH alongside YEM).</summary>
    public List<string> CoBelligerentAgainst = new();
    public float Stability = 0.45f;
    public float WarSupport = 0.75f;
    /// <summary>A state it answers to, and how: the Syrian Interim Government and Turkey.</summary>
    public string Overlord = "";
    public string SubjectType = "";
    /// <summary>The countries that keep it going, whose opinion of it starts at "armed us" whether or not there is a war to arm it in.</summary>
    public List<string> Patrons = new();
    /// <summary>
    /// The states that list it as a terrorist organisation or sanction it as one. The computer in
    /// those capitals never arms it, whatever it thinks of the government it fights: the United
    /// States backing the Rapid Support Forces against Khartoum was the arithmetic of opinion
    /// and nothing else.
    /// </summary>
    public List<string> ListedBy = new();
    /// <summary>
    /// A condition of the parent's that the war it is losing had put on it, for the same years as
    /// the faction's own: Myanmar's army after Operation 1027, surrendering by the battalion.
    /// </summary>
    public string ParentModifier = "";
    /// <summary>Whether it fights on after losing most of its ground while it has an army: an insurgency, not a state.</summary>
    public bool Insurgency = true;
    /// <summary>
    /// Whether it means to rule the whole country rather than its own part of it: the Rapid
    /// Support Forces, the Houthis, the National Unity Government. Such a faction that takes the
    /// government's capital and most of its ground takes the state (Factions.TakeOver).
    /// </summary>
    public bool ClaimsState;
    /// <summary>
    /// The day it is founded when that is not the first morning (<c>"date": "1986-01-13"</c>): the
    /// Aden fighting of January 1986, which began twelve days into the scenario. Empty: the first morning.
    /// </summary>
    public string Date = "";
    /// <summary>
    /// The day it takes the state if it still stands at war with its parent then
    /// (<c>"takes_state_on": "1986-01-26"</c>): the National Resistance Army in Kampala. The history
    /// happens unless the play has already gone another way.
    /// </summary>
    public string TakesStateOn = "";
    /// <summary>
    /// Countries that fight on the parent's side from the day the war opens, each with fighters of its
    /// own stood up at the parent's capital (<c>"parent_allies": [{"tag": "SOV", "fighters": 108000}]</c>):
    /// the Soviet army in Afghanistan, the Vietnamese in Cambodia, the Cubans in Angola.
    /// </summary>
    public List<(string Tag, int Fighters)> ParentAllies = new();
    /// <summary>Countries that fight on the faction's side (<c>"allies"</c>, the same shape): South Africa with UNITA.</summary>
    public List<(string Tag, int Fighters)> Allies = new();
}

/// <summary>
/// The de facto powers the world of 2024 opened with: history/factions/2024.
///
/// The bookmark's map was the map of recognised states, and the wars that were actually being
/// fought on 1 January 2024 were mostly not between them. Sudan had been at war with the Rapid
/// Support Forces for nine months and the RSF held all of Darfur but one city; the Houthis had
/// governed Sanaa for nine years; Idlib, the north-east of Syria and the east of Libya were
/// run by somebody other than the government the map painted there; the Arakan Army and the
/// Kachin were taking towns from Myanmar's army every week. All of that was in the game only as
/// landless movements that had to rise from nothing - and a movement founded on a world that
/// does not know its war is already being fought spent its first years failing to start it.
///
/// A faction starts as what it was: a country with ground of its own, cut out of its parent by
/// region and, where a front ran through the middle of one, by province; with the part of the
/// parent's army that was really its army; and at war, in a truce or at peace with that parent
/// as it was that morning. It is a breakaway to the rules (<see cref="Reintegration"/>): the
/// state it holds ground of can write that ground back in when it wins, and does not hand it
/// over for a white peace while it is winning.
///
///   "factions": [{
///     "id": "rapid_support_forces", "tag": "RSF", "name": "Rapid Support Forces",
///     "parent": "SDN", "colour": "#8d6e63", "capital": "Nyala", "capital_at": [24.88, 12.05],
///     "government": "military_junta", "ideology": "nationalism", "peoples": ["arab_sudanese"],
///     "regions": ["sd_ds"], "areas": [[[lon, lat], ...]], "except": [...],
///     "holds_regions": ["sd_kh"], "holds": [...],
///     "relation": "war", "war_name": "Sudanese Civil War", "truce_days": 365,
///     "army_share": 0.4, "militia": 4, "stability": 0.4, "war_support": 0.8,
///     "population": 1900000,   // optional: the people under it; its regions are scaled to it, the parent gives the difference
///     "overlord": "TUR", "subject_type": "client", "patrons": ["ARE"]
///   }],
///   "tensions": [...], "sponsorships": [...]   (as history/conflicts, applied once the factions exist)
///
/// Founded once, on a new 2024 world, when its map is attached - before stability is calibrated,
/// so every faction's institutions are measured from the world it actually opens in. A save, or a
/// world a multiplayer client adopts, already has them.
/// </summary>
public static class Factions
{
    private static List<FactionDefinition> _catalog;
    private static readonly List<string> _documents = new();
    /// <summary>The history the catalogue was read for (<see cref="ScenarioHistory.Key"/>): another world reads its own.</summary>
    private static string _catalogKey;

    public static IReadOnlyList<FactionDefinition> All => Catalog();

    private static List<FactionDefinition> Catalog()
    {
        if (_catalog is not null && (ReferenceEquals(_catalogKey, ScenarioHistory.Key) || _catalogKey == ScenarioHistory.Key)) return _catalog;
        _catalogKey = ScenarioHistory.Key;
        return _catalog = Load();
    }

    public static FactionDefinition Of(Nation nation) =>
        nation is null || string.IsNullOrEmpty(nation.FactionId) ? null : All.FirstOrDefault(f => f.Id == nation.FactionId);

    public static void ResetCatalog() { _catalog = null; _documents.Clear(); }

    /// <summary>A mod's common/factions document, layered over the bookmark's.</summary>
    public static void Merge(JsonElement root, List<string> errors)
    {
        var json = root.GetRawText();
        Catalog();
        _documents.Add(json);
        Merge(_catalog, json, errors);
    }

    private static List<FactionDefinition> Load()
    {
        var result = new List<FactionDefinition>();
        _documents.Clear();
        foreach (var file in ScenarioHistory.Files("factions"))
        {
            if (file is null || !File.Exists(file)) continue;
            try
            {
                var json = StructuredData.ReadJson(file);
                _documents.Add(json);
                Merge(result, json, null);
            }
            catch (Exception exception)
            {
                DiagnosticLogs.Write("simulation", $"HISTORY_FACTIONS_FAILED file={Path.GetFileName(file)} error={exception.Message}");
            }
        }
        return result;
    }

    /// <summary>Read one document's factions into the list; a later entry with the same id replaces the earlier.</summary>
    public static void Merge(List<FactionDefinition> into, string json, List<string> errors)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("factions", out var rows) ||
            rows.ValueKind != JsonValueKind.Array) return;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var definition = new FactionDefinition
            {
                Id = Text(row, "id"),
                Tag = Text(row, "tag").ToUpperInvariant(),
                Name = Text(row, "name"),
                Description = Text(row, "description"),
                Parent = Text(row, "parent").ToUpperInvariant(),
                Capital = Text(row, "capital"),
                Relation = Text(row, "relation", "war").ToLowerInvariant(),
                WarName = Text(row, "war_name"),
                Government = Text(row, "government", "provisional_government"),
                Ideology = Text(row, "ideology", "nationalism"),
                Overlord = Text(row, "overlord").ToUpperInvariant(),
                SubjectType = Text(row, "subject_type")
            };
            if (definition.Id.Length == 0) definition.Id = definition.Tag.ToLowerInvariant();
            if (definition.Tag.Length == 0 || definition.Parent.Length == 0)
            {
                errors?.Add($"history/factions: '{definition.Id}' needs a tag and a parent.");
                continue;
            }
            if (Text(row, "colour") is { Length: > 0 } colour) definition.Colour = colour;
            if (row.TryGetProperty("capital_at", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() == 2)
            {
                definition.CapitalLongitude = at[0].GetSingle();
                definition.CapitalLatitude = at[1].GetSingle();
            }
            definition.ParentCapital = Text(row, "parent_capital");
            if (row.TryGetProperty("parent_capital_at", out var seat) && seat.ValueKind == JsonValueKind.Array && seat.GetArrayLength() == 2)
            {
                definition.ParentCapitalLongitude = seat[0].GetSingle();
                definition.ParentCapitalLatitude = seat[1].GetSingle();
            }
            definition.Peoples = Strings(row, "peoples");
            definition.Regions = Strings(row, "regions");
            definition.HoldsRegions = Strings(row, "holds_regions");
            definition.Patrons = Strings(row, "patrons").Select(tag => tag.ToUpperInvariant()).ToList();
            definition.ListedBy = Strings(row, "listed_by").Select(tag => tag.ToUpperInvariant()).ToList();
            definition.ParentModifier = Text(row, "parent_modifier");
            if (row.TryGetProperty("insurgency", out var insurgency) && insurgency.ValueKind is JsonValueKind.True or JsonValueKind.False)
                definition.Insurgency = insurgency.GetBoolean();
            if (row.TryGetProperty("claims_state", out var claims) && claims.ValueKind is JsonValueKind.True or JsonValueKind.False)
                definition.ClaimsState = claims.GetBoolean();
            definition.Date = Text(row, "date");
            definition.TakesStateOn = Text(row, "takes_state_on");
            foreach (var (key, date) in new[] { ("date", definition.Date), ("takes_state_on", definition.TakesStateOn) })
                if (date.Length > 0 && !TryDay(date, out _))
                    errors?.Add($"history/factions: '{definition.Id}' {key} '{date}' is not a date (yyyy-mm-dd).");
            definition.ParentAllies = Belligerents(row, "parent_allies");
            definition.Allies = Belligerents(row, "allies");
            definition.Areas = Rings(row, "areas");
            definition.Except = Rings(row, "except");
            definition.Holds = Rings(row, "holds");
            if (row.TryGetProperty("truce_days", out var truce) && truce.TryGetInt32(out var days)) definition.TruceDays = Math.Max(1, days);
            if (row.TryGetProperty("militia", out var militia) && militia.TryGetInt32(out var count)) definition.Militia = Math.Max(0, count);
            if (Number(row, "army_share") is { } share) definition.ArmyShare = M.Clamp01(share);
            if (row.TryGetProperty("fighters", out var fighters) && fighters.TryGetInt32(out var men)) definition.Fighters = Math.Max(0, men);
            if (row.TryGetProperty("population", out var people) && people.TryGetInt64(out var living)) definition.Population = Math.Max(0, living);
            if (Number(row, "gdp") is { } gdp) definition.Gdp = MathF.Max(Nation.GdpEpsilon, gdp);
            if (row.TryGetProperty("parent_fighters", out var parentFighters) && parentFighters.TryGetInt32(out var parentMen)) definition.ParentFighters = Math.Max(0, parentMen);
            definition.CoBelligerentAgainst = Strings(row, "co_belligerent_against").Select(tag => tag.ToUpperInvariant()).ToList();
            if (Number(row, "stability") is { } stability) definition.Stability = M.Clamp01(stability);
            if (Number(row, "war_support") is { } support) definition.WarSupport = M.Clamp01(support);
            into.RemoveAll(existing => existing.Id == definition.Id);
            into.Add(definition);
        }
    }

    /// <summary>
    /// Found every faction the world of 2024 has, on a world nobody has played yet. Order is
    /// the file's: a province goes to the first faction that asks for it, so a narrow strip
    /// one faction holds inside a region another holds whole is written first.
    /// </summary>
    public static int Found(Campaign campaign)
    {
        if (campaign?.ProvinceMap is null || !ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions) || campaign.ElapsedDays != 0 ||
            campaign.InitialDeploymentCompleted || !campaign.FeatureEnabled("de_facto_factions")) return 0;
        var founded = new List<Nation>();
        foreach (var definition in All)
        {
            if (campaign.NationByTag(definition.Tag) is not null || NotYet(campaign, definition)) continue;
            var born = Found(campaign, definition);
            if (born is not null) founded.Add(born);
        }
        if (founded.Count == 0) return 0;
        foreach (var born in founded) SettlePopulation(campaign, born);

        campaign.LocateCapitals(preserveExisting: true);
        // The tensions and the backers that name a faction, which could not be read before it existed.
        foreach (var json in _documents)
        {
            var errors = new List<string>();
            ConflictHistory.Apply(campaign, json, errors);
            foreach (var error in errors) DiagnosticLogs.Write("simulation", $"HISTORY_FACTIONS {error}");
        }
        campaign.MarkStrategicChange();
        campaign.MarkMapChanged();
        return founded.Count;
    }

    /// <summary>
    /// A faction's written population over the regions it was cut from, the difference taken from
    /// (or given back to) the country it was cut out of, so the country and its factions together
    /// keep the people the scenario wrote for them.
    ///
    /// The regions of a civil war are authored as their provinces were before it, and a faction's
    /// piece is cut by ground: the strip of northern Aleppo the Syrian Interim Government holds took
    /// a share of Aleppo's towns, two and a half times its real people, while Idlib - where three and
    /// a half million live, most of them displaced from elsewhere - was left with a third of a million.
    /// Every group is scaled alike on both sides, within bounds.
    /// </summary>
    private static void SettlePopulation(Campaign campaign, Nation born)
    {
        if (Of(born) is not { Population: > 0 } definition) return;
        var parent = campaign.NationById(born.SecededFromId) ?? campaign.NationByTag(definition.Parent);
        if (parent is null) return;
        var mine = campaign.StatesOf(born);
        var theirs = campaign.StatesOf(parent);
        var have = mine.Sum(state => state.Population);
        var parentHave = theirs.Sum(state => state.Population);
        if (have <= 0 || parentHave <= 0) return;
        var target = Math.Clamp(definition.Population, have / 5, have * 8);
        var delta = target - have;
        // The parent gives at most a quarter of what it has.
        if (delta > parentHave / 4) { delta = parentHave / 4; target = have + delta; }
        Scale(mine, (double)target / have);
        Scale(theirs, (double)(parentHave - delta) / parentHave);
        born.Population = mine.Sum(state => state.Population);
        parent.Population = theirs.Sum(state => state.Population);

        static void Scale(ScenarioState[] regions, double factor)
        {
            foreach (var region in regions)
            {
                if (region.PopulationGroups.Count == 0) { region.Population = (long)Math.Round(region.Population * factor); continue; }
                foreach (var group in region.PopulationGroups) group.Size = (long)Math.Round(group.Size * factor);
                region.Population = region.PopulationGroups.Sum(group => group.Size);
            }
        }
    }

    // ------------------------------------------------------------------ the fall of a capital

    /// <summary>
    /// The week a faction that claims the state has the government's capital and most of its
    /// ground, the government falls: Kabul in August 2021, Damascus in December 2024. The faction
    /// takes every province the government still had, its name, its seat and its colour, and the
    /// civil war is over; the government that fell goes into exile or is gone the way any
    /// country that loses the last of its ground does (MovementFall). The state's other wars end
    /// with it - the side that won one war does not inherit the loser's others.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, List<Nation>> _weeklyFactionScratch = new();

    /// <summary>The same weekly faction pass, yielded between factions.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (campaign?.ProvinceMap is null) yield break;
        Calendar(campaign);
        foreach (var _ in SettleDefenselessRebelRemnantsStages(campaign)) yield return 0;
        if (Campaign.StageOverdue()) yield return 0;
        if (ReviewDelay(campaign.ElapsedDays) != 0 || !campaign.FeatureEnabled("de_facto_factions")) yield break;
        var factions = _weeklyFactionScratch.GetOrCreateValue(campaign);
        factions.Clear();
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var n = nations[i];
            if (n.SecededFromId >= 0 && !campaign.Fallen.Contains(n.Id)) factions.Add(n);
        }
        if (factions.Count == 0) yield break;
        var ticked = 0;
        for (var i = 0; i < factions.Count; i++)
        {
            var faction = factions[i];
            if (++ticked % 2 == 0 || Campaign.StageOverdue()) yield return 0;
            var parent = campaign.NationById(faction.SecededFromId);
            var war = TakeoverWar(campaign, faction, parent, preview: false);
            if (war is not null) TakeOver(campaign, faction, parent, war);
        }
        factions.Clear();
    }

    private static int ReviewDelay(int day) => (4 + 7 - day % 7) % 7;

    private static StrategicWar TakeoverWar(Campaign campaign, Nation faction, Nation parent, bool preview)
    {
        if (parent is null || parent.Movement is not null ||
            campaign.Fallen.Contains(parent.Id) || campaign.Fallen.Contains(faction.Id)) return null;
        // The simulation's live board also retires fronts. Reading an alert must not do that.
        var wars = preview ? Warfare.OpenWars(campaign) : Warfare.LiveWars(campaign);
        for (var i = 0; i < wars.Count; i++)
            if (ContestsTheState(campaign, wars[i], faction, parent))
                return HoldsTheState(campaign, faction, parent) ? wars[i] : null;
        return null;
    }

    // Only the local seat's own occupied capital can produce this warning.
    internal static (StrategicWar War, Nation Claimant, int Days) PendingTakeover(Campaign c, Nation parent)
    {
        if (!ReferenceEquals(c.Player, parent) || !c.IsHumanControlled(parent) ||
            c.ProvinceMap is not { } map || c.ProvinceController is not { } control) return default;
        var capital = parent.CapitalProvinceId;
        if (capital <= 0 || capital > map.ProvinceCount || capital >= control.Length ||
            map.ProvinceToNation[capital] != parent.MapIndex || control[capital] == parent.MapIndex) return default;
        var faction = c.NationByMapIndex(control[capital]);
        if (faction is null || faction.SecededFromId != parent.Id || !c.FeatureEnabled("de_facto_factions")) return default;
        var war = TakeoverWar(c, faction, parent, preview: true);
        if (war is null || !CanRecoverCapital(c, war, parent)) return default;
        // The day's review has already run when the player sees the completed day.
        return (war, faction, 1 + ReviewDelay(c.ElapsedDays + 1));
    }

    private static bool CanRecoverCapital(Campaign c, StrategicWar war, Nation parent)
    {
        if (c.ProvinceController.AsSpan().Contains((ushort)parent.MapIndex) ||
            Partisans.DetachmentsInHiding(c, parent) > 0) return true;

        // A change in the alert must not disclose a hidden allied army or reserve.
        bool attacking = war.IsAttacking(parent.Id);
        foreach (var army in c.Armies)
            if (army.Strength > 0f && (attacking ? war.IsAttacking(army.NationId) : war.IsDefending(army.NationId)) &&
                CampaignIntel.CanSeeArmy(c, parent.Id, army)) return true;
        return false;
    }

    // A named contender may fight as part of a coalition. Shared culture alone
    // must not let a junior in someone else's war inherit the entire state.
    private static bool ContestsTheState(Campaign campaign, StrategicWar war, Nation faction, Nation parent)
    {
        if (war.Ended || !war.Opposes(faction.Id, parent.Id)) return false;
        if (Of(faction) is { ClaimsState: true }) return true;
        return war.EnemyLeaderOf(parent.Id) == faction.Id && war.EnemyLeaderOf(faction.Id) == parent.Id &&
               Reintegration.ClaimsParentState(campaign, war, faction, parent);
    }

    /// <summary>Whether the faction stands in the government's capital and on most of the government's ground.</summary>
    public static bool HoldsTheState(Campaign campaign, Nation faction, Nation parent)
    {
        var map = campaign.ProvinceMap;
        var control = campaign.ProvinceController;
        if (map is null || control is null || parent.CapitalProvinceId <= 0 || parent.CapitalProvinceId > map.ProvinceCount) return false;
        if (control[parent.CapitalProvinceId] != (ushort)faction.MapIndex) return false;
        var owned = 0;
        var held = 0;
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (map.ProvinceToNation[province] != (ushort)parent.MapIndex || map.IsWater(province)) continue;
            owned++;
            if (control[province] == (ushort)faction.MapIndex) held++;
        }
        var shareNeeded = parent.Stability < 0.40f ? 0.22f : campaign.Defines.FactionTakeOverShare;
        return owned > 0 && held >= owned * shareNeeded;
    }

    public static void TakeOver(Campaign campaign, Nation faction, Nation parent, StrategicWar war)
    {
        var map = campaign.ProvinceMap;
        var whole = Reintegration.Everything(campaign, parent);
        foreach (var province in whole) campaign.SetProvinceController(province, (ushort)faction.MapIndex);
        StatePartition.Annex(campaign, whole, faction, asConquest: false);

        war.Ended = true;
        campaign.MarkWarsChanged();
        war.EndedDay = campaign.ElapsedDays;
        war.WinnerId = faction.Id;
        war.AnnexedProvinces = whole.Count;
        war.PeaceSummary = $"{faction.Name} took power in all of {parent.Name}.";

        // The fallen government's other wars end with it. What its enemies held of its ground they
        // give back to the new government, which never fought them.
        // Looking up a rival occupation refreshes the live list in place
        // after the previous side war ends. Do not skip its next neighbour.
        var live = Warfare.LiveWars(campaign).ToArray();
        for (var wi = 0; wi < live.Length; wi++)
        {
            var other = live[wi];
            if (other.Ended || !other.Involves(parent.Id)) continue;
            foreach (var (province, was) in other.OriginalController)
                if (PeaceOccupation.MaySettle(campaign, other, province))
                    campaign.SetProvinceController(province, was == (ushort)parent.MapIndex ? (ushort)faction.MapIndex : was);
            other.Ended = true;
            other.EndedDay = campaign.ElapsedDays;
            other.WinnerId = -1;
            other.PeaceSummary = $"Ended with the fall of the government of {parent.Name}.";
            foreach (var enemyId in other.EnemiesOf(parent.Id))
            {
                if (CampaignDiplomacy.Peek(campaign, faction.Id, enemyId) is not { Stance: DiplomaticStance.AtWar } stance) continue;
                var stillFighting = false;
                for (var oi = 0; oi < live.Length; oi++)
                {
                    var w = live[oi];
                    if (!w.Ended && w.Opposes(faction.Id, enemyId)) { stillFighting = true; break; }
                }
                if (!stillFighting) stance.Stance = DiplomaticStance.Neutral;
            }
        }

        // Third countries written into this war stand down with it: left at war with a side that has no war
        // to make peace in, their troops would never go home.
        if (Of(faction) is { } written && written.ParentAllies.Count + written.Allies.Count > 0)
            foreach (var (tag, other) in written.ParentAllies.Select(a => (a.Tag, faction)).Concat(written.Allies.Select(a => (a.Tag, parent))))
            {
                if (campaign.NationByTag(tag) is not { } ally || Warfare.LiveWars(campaign).Any(w => !w.Ended && w.Opposes(ally.Id, other.Id))) continue;
                if (CampaignDiplomacy.Peek(campaign, ally.Id, other.Id) is { Stance: DiplomaticStance.AtWar } stance)
                    stance.Stance = DiplomaticStance.Neutral;
            }

        // It is the state now: its name, its seat, its colour, and the peoples it is for.
        var formerName = faction.Name;
        InheritState(campaign, faction, parent);
        foreach (var people in parent.FoundedCultures)
            if (!faction.FoundedCultures.Contains(people, StringComparer.OrdinalIgnoreCase)) faction.FoundedCultures.Add(people);
        if (faction.FoundedCultures.Count > 0) DemographyCatalog.Declare(faction.Tag, faction.FoundedCultures);
        faction.Treasury += MathF.Max(0f, parent.Treasury) * 0.5f;
        parent.Treasury *= 0.5f;
        if (!campaign.HasOwnedLand(parent) && parent.Movement is null)
        {
            parent.Population = 0;
            parent.Gdp = 0f;
            parent.GrossOutput = 0f;
            parent.WeeklyTaxIncome = parent.WeeklyExpenses = parent.WeeklyBalance = 0f;
        }

        campaign.LocateCapitals(preserveExisting: true);
        Warfare.RebuildFronts(campaign);
        campaign.Chronicle.Record(campaign, "regime_change", faction.Id, parent.Id, place: formerName);
        campaign.MarkStrategicChange();
        campaign.MarkMapChanged();
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("simulation", $"TAKEOVER faction={faction.Tag} former={formerName} state={parent.Tag} provinces={whole.Count}");
    }

    /// <summary>
    /// When a civil-war opposition, de-facto faction, or breakaway wins or settles a war,
    /// consolidate its state identity if it completely replaced its parent, or shed its temporary
    /// "rising:..." front label and provisional status so it becomes a regular state.
    /// </summary>
    /// <summary>
    /// Whether a side that rose against a state rose on that state's own homeland - a civil war,
    /// whose winner becomes the state - rather than on its own, whose winner stays itself and
    /// only takes the ground. A faction of the state - the Houthis of Yemen - is the state's own
    /// civil war wherever it stands. With no homeland on record, the old answer: yes.
    /// </summary>
    internal static bool RoseOnHomelandOf(Campaign campaign, Nation participant, Nation parent)
    {
        if (participant.FactionId.Length > 0) return true;
        if (!campaign.Homelands.TryGetValue(participant.Id, out var home) || home is not { Count: > 0 }) return true;
        // Most of it, not any of it: a region the front cut in two is the homeland of both sides,
        // and one such piece of Donetsk would make all of Ukraine Russia's.
        var shared = 0;
        foreach (var index in home)
        {
            var region = index > 0 ? campaign.StateByMapIndex(index)
                : campaign.States.Find(state => state.MapIndex == index);
            if (region is not null && TerritorialClaims.TitleOf(campaign, parent, region) == TerritorialTitle.Homeland &&
                ++shared > home.Count / 2) return true;
        }
        return false;
    }

    private static void InheritState(Campaign campaign, Nation successor, Nation parent)
    {
        using (new Loc.StoredNameScope())
            successor.CustomName = NationNaming.TakeoverName(campaign, successor, parent);
        successor.ExplicitCampaignName = false;
        successor.Name = parent.Name;
        successor.NameProclaimed = true;
        successor.FoundNameKind = "tag";
        successor.FoundNameId = parent.Tag;
        successor.FoundNameBase = "";
        successor.NameSettledDay = campaign.ElapsedDays;
        InheritOrSeparateParentColor(campaign, successor, parent);
        successor.CapitalName = parent.CapitalName;
        successor.CapitalLatitude = parent.CapitalLatitude;
        successor.CapitalLongitude = parent.CapitalLongitude;
        successor.CapitalProvinceId = successor.CapitalStateMapIndex = successor.GovernmentSeatProvinceId = 0;
        successor.SecededFromId = -1;
        successor.FactionId = "";
        successor.PoliticsChangedDay = campaign.ElapsedDays;
    }

    private static void InheritOrSeparateParentColor(Campaign campaign, Nation successor, Nation parent)
    {
        successor.Color = parent.Color;
        if (campaign.HasOwnedLand(parent) || SecessionColours.ClashesWithLivingExceptParent(campaign, successor, parent))
            successor.Color = SecessionColours.Choose(campaign, parent, successor.Tag,
                campaign.StatesOf(successor).Select(s => s.MapIndex));
    }

    public static void SettleCivilWarSurvivors(Campaign campaign, StrategicWar war) =>
        SettleCivilWarSurvivors(campaign, war, preserveRemnant: false);

    internal static void SettleCivilWarSurvivors(Campaign campaign, StrategicWar war, bool preserveRemnant)
    {
        if (campaign is null || war is null) return;
        foreach (var participantId in war.Side(true).Concat(war.Side(false)))
        {
            var participant = campaign.NationById(participantId);
            if (participant is null) continue;
            if (!campaign.HasOwnedLand(participant))
            {
                if (participant.Movement is null)
                {
                    participant.Gdp = 0f;
                    participant.GrossOutput = 0f;
                    participant.WeeklyTaxIncome = participant.WeeklyExpenses = participant.WeeklyBalance = 0f;
                }
                continue;
            }
            if (participant.Name.StartsWith("rising:", StringComparison.Ordinal))
            {
                var parts = participant.Name.Split(':', 4);
                var parentTag = parts.Length >= 3 ? parts[2] : "";
                var hasUnwrapped = CountryNames.TryUnwrapRisingBase(participant.Name, out var innerParentTag, out var cleanFallback);
                var parent = campaign.NationByTag(parentTag) ?? campaign.NationById(participant.SecededFromId) ??
                             (!string.IsNullOrEmpty(innerParentTag) ? campaign.NationByTag(innerParentTag) : null);
                if (war.WinnerId == participant.Id && parent is not null && !campaign.HasOwnedLand(parent) &&
                    RoseOnHomelandOf(campaign, participant, parent))
                {
                    var formerName = hasUnwrapped && !string.IsNullOrWhiteSpace(cleanFallback)
                        ? cleanFallback
                        : CountryNames.SanitizeRisingText(parts.Length >= 4 ? parts[3] : participant.Name);
                    InheritState(campaign, participant, parent);
                    if (string.IsNullOrEmpty(participant.FormedNationId))
                    {
                        participant.FormedNationId = FormableRestorations.Prefix + parent.Tag.ToLowerInvariant();
                        FormableRestorations.Invalidate(campaign);
                    }
                    campaign.LocateCapitals(preserveExisting: true);
                    campaign.Chronicle.Record(campaign, "regime_change", participant.Id, parent.Id, place: formerName);
                }
                else
                {
                    SecessionEvents.AssignDistinctSurvivorIdentity(campaign, participant, parent, cleanFallback);
                }
                if (participant.Government == "provisional_government")
                    PoliticsCore.SetRegime(campaign, participant, participant.Ideology switch
                    {
                        "communism" or "socialism" => "one_party_state",
                        "nationalism" or "fascism" => "presidential_republic",
                        "theocratic_rule" => "theocracy",
                        _ => "parliamentary_republic"
                    }, null, RegimeCause.CivilWar);
            }
            else if (participant.SecededFromId >= 0 && war.WinnerId == participant.Id &&
                     campaign.NationById(participant.SecededFromId) is { } parent &&
                     !campaign.HasOwnedLand(parent) && RoseOnHomelandOf(campaign, participant, parent))
            {
                var formerName = participant.Name;
                InheritState(campaign, participant, parent);
                foreach (var people in parent.FoundedCultures)
                    if (!participant.FoundedCultures.Contains(people, StringComparer.OrdinalIgnoreCase))
                        participant.FoundedCultures.Add(people);
                if (participant.FoundedCultures.Count > 0)
                    DemographyCatalog.Declare(participant.Tag, participant.FoundedCultures);
                if (participant.Government == "provisional_government")
                    PoliticsCore.SetRegime(campaign, participant, participant.Ideology switch
                    {
                        "communism" or "socialism" => "one_party_state",
                        "nationalism" or "fascism" => "presidential_republic",
                        "theocratic_rule" => "theocracy",
                        _ => "parliamentary_republic"
                    }, null, RegimeCause.CivilWar);
                campaign.LocateCapitals(preserveExisting: true);
                campaign.Chronicle.Record(campaign, "regime_change", participant.Id, parent.Id, place: formerName);
            }
            // The former parent must actually be on the winning side against
            // this participant. A neutral country and a ceasefire without a winner
            // would both answer "not attacking", even in a wholly unrelated war.
            else if (!preserveRemnant && participant.SecededFromId >= 0 && war.WinnerId >= 0 &&
                     war.Opposes(war.WinnerId, participant.Id) &&
                     campaign.NationById(participant.SecededFromId) is { } defeatedBy &&
                     war.Opposes(defeatedBy.Id, participant.Id))
            {
                var survivingArmies = campaign.Armies.Count(a => a.NationId == participant.Id && a.Strength > 0.05f);
                var remainingStates = campaign.StatesOf(participant);
                // A side of the war of the weak that came out of the peace with ground of its own and
                // the formations it fights on with is a small statelet, not a rump to fold back in:
                // Idlib, the Wa hills. The rule below took the Arakan Army whole, eight formations
                // and its two regions, the day after a deadlock had left it both (SimBench 730
                // --pockets, seed 20260830, 17 November 2026). Two regions and no army still is.
                var holdsOn = campaign.Defines.RisingsFightOnWithoutGround && survivingArmies > 0 &&
                              campaign.HasOwnedLand(participant) && HoldsOnByArms(campaign, participant);
                if (!holdsOn && (survivingArmies == 0 || remainingStates.Length <= 2 || !campaign.HasOwnedLand(participant)))
                {
                    var whole = Reintegration.Everything(campaign, participant);
                    // This fallback cannot take back a province deliberately
                    // left to a separate, still active front by the treaty.
                    if (whole.Any(p => !PeaceOccupation.MaySettle(campaign, war, p))) continue;
                    if (whole.Count > 0)
                    {
                        foreach (var p in whole) campaign.SetProvinceController(p, (ushort)defeatedBy.MapIndex);
                        StatePartition.Annex(campaign, whole, defeatedBy, asConquest: false);
                    }
                    participant.Population = 0;
                    participant.Gdp = 0f;
                    participant.GrossOutput = 0f;
                    participant.WeeklyTaxIncome = participant.WeeklyExpenses = participant.WeeklyBalance = 0f;
                    campaign.Chronicle.Record(campaign, "reintegration", defeatedBy.Id, participant.Id, place: participant.DisplayName);
                    DiagnosticLogs.Write("simulation", $"REBEL_REINTEGRATED rebel={participant.Tag} parent={defeatedBy.Tag} provinces={whole.Count}");
                }
            }
            else if (participant.Government == "provisional_government" && !string.IsNullOrEmpty(participant.FoundedInRevolt))
            {
                PoliticsCore.SetRegime(campaign, participant, participant.Ideology switch
                {
                    "communism" or "socialism" => "one_party_state",
                    "theocratic_rule" => "theocracy",
                    _ => "parliamentary_republic"
                }, null, RegimeCause.CivilWar);
            }
        }
        // Who stands is settled: a rising a power armed to the end and that stands as its own country has
        // seceded with that power's backing (II.12, the second path to land).
        ForeignSway.SecessionStands(campaign, war);
    }

    [ThreadStatic] private static List<Nation> _rebelCandidatesScratch;

    /// <summary>
    /// If an uprising, civil-war rebel, or breakaway has lost its army (0 divisions) and holds
    /// only a tiny rump actually occupied by its parent in their active war, settle that
    /// military defeat. Having no divisions is NOT consent to annexation: a peaceful,
    /// protected or newly founded country may legitimately have no standing army.
    /// </summary>
    internal static void SettleDefenselessRebelRemnants(Campaign campaign)
    {
        foreach (var _ in SettleDefenselessRebelRemnantsStages(campaign)) { }
    }

    internal static IEnumerable<int> SettleDefenselessRebelRemnantsStages(Campaign campaign)
    {
        if (campaign?.ProvinceMap is null || campaign.ElapsedDays < 10) yield break;
        var candidates = _rebelCandidatesScratch ??= new List<Nation>();
        candidates.Clear();
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var n = nations[i];
            if (n.IsHuman) continue;
            if (n.SecededFromId < 0 && string.IsNullOrEmpty(n.FoundedInRevolt) &&
                !n.Name.StartsWith("rising:", StringComparison.Ordinal)) continue;
            candidates.Add(n);
        }
        if (candidates.Count == 0) yield break;

        var liveWars = Warfare.LiveWars(campaign);
        for (var ci = 0; ci < candidates.Count; ci++)
        {
            if (ci > 0 && Campaign.StageOverdue()) yield return 0;
            var rebel = candidates[ci];
            if (!campaign.HasOwnedLand(rebel)) continue;
            var rebelStates = campaign.StatesOf(rebel);
            if (rebelStates.Length == 0 || rebelStates.Length > 2) continue;
            var parent = campaign.NationById(rebel.SecededFromId);
            if (parent is null && !string.IsNullOrEmpty(rebel.FoundedInRevolt))
            {
                if (rebelStates.Length > 0 && rebelStates[0].CoreTags.Count > 0)
                    parent = campaign.NationByTag(rebelStates[0].CoreTags[0]);
            }
            if (parent is null && rebel.Name.StartsWith("rising:", StringComparison.Ordinal))
            {
                if (rebelStates.Length > 0 && rebelStates[0].CoreTags.Count > 0)
                {
                    var coreTags = rebelStates[0].CoreTags;
                    for (var ki = 0; ki < coreTags.Count; ki++)
                    {
                        if (campaign.NationByTag(coreTags[ki]) is { } candidate && candidate.Id != rebel.Id && campaign.HasOwnedLand(candidate))
                        {
                            parent = candidate;
                            break;
                        }
                    }
                }
            }
            if (parent is null || parent.Id == rebel.Id || !campaign.HasOwnedLand(parent)) continue;
            StrategicWar war = null;
            for (var wi = 0; wi < liveWars.Count; wi++)
            {
                var w = liveWars[wi];
                if (!w.Ended && w.Opposes(parent.Id, rebel.Id)) { war = w; break; }
            }
            if (war is null) continue;
            // A country whose ground is its homeland and not the parent's is a
            // state that threw off an overlord, not the rump of a rising. Liechtenstein, Monaco
            // and San Marino, subjects for a few years, broke free and were "reabsorbed" the next
            // day because they have no army: twenty-five years on, every microstate in Europe was gone.
            var rebelHomeland = false;
            var parentHomeland = false;
            for (var si = 0; si < rebelStates.Length; si++)
            {
                var st = rebelStates[si];
                if (!rebelHomeland && TerritorialClaims.TitleOf(campaign, rebel, st) == TerritorialTitle.Homeland) rebelHomeland = true;
                if (!parentHomeland && TerritorialClaims.TitleOf(campaign, parent, st) == TerritorialTitle.Homeland) parentHomeland = true;
            }
            if (rebelHomeland && !parentHomeland) continue;

            // Nobody in the field and nobody in hiding who could take it again (Partisans).
            var hasArmies = false;
            var armies = campaign.Armies;
            for (var ai = 0; ai < armies.Count; ai++)
            {
                var a = armies[ai];
                if (a.NationId == rebel.Id && a.Strength > 0.05f) { hasArmies = true; break; }
            }
            if (hasArmies || Partisans.DetachmentsInHiding(campaign, rebel) > 0) continue;

            var foreignWars = false;
            for (var wi = 0; wi < liveWars.Count; wi++)
            {
                var w = liveWars[wi];
                if (!w.Ended && w.Involves(rebel.Id) && !w.Involves(parent.Id)) { foreignWars = true; break; }
            }
            if (foreignWars) continue;

            var isRebel = rebel.SecededFromId == parent.Id ||
                          !string.IsNullOrEmpty(rebel.FoundedInRevolt) ||
                          rebel.Name.StartsWith("rising:", StringComparison.Ordinal);
            if (!isRebel) continue;

            var whole = Reintegration.Everything(campaign, rebel);
            // Never manufacture victory by painting over the defender's own or a
            // protector's troops. An unopposed capture must still exist in the war ledger.
            if (whole.Count == 0 || campaign.ProvinceController is null) continue;
            var allHeldByParent = true;
            var anyOriginalRebel = false;
            for (var pi = 0; pi < whole.Count; pi++)
            {
                var p = whole[pi];
                if (campaign.ProvinceController[p] != parent.MapIndex) { allHeldByParent = false; break; }
                if (!anyOriginalRebel && war.OriginalController.TryGetValue(p, out var before) && before == rebel.MapIndex)
                    anyOriginalRebel = true;
            }
            if (!allHeldByParent || !anyOriginalRebel) continue;
            if (whole.Count > 0)
            {
                foreach (var p in whole) campaign.SetProvinceController(p, (ushort)parent.MapIndex);
                StatePartition.Annex(campaign, whole, parent, asConquest: false);
            }
            rebel.Population = 0;
            rebel.Gdp = 0f;
            rebel.GrossOutput = 0f;
            rebel.WeeklyTaxIncome = rebel.WeeklyExpenses = rebel.WeeklyBalance = 0f;
            campaign.Chronicle.Record(campaign, "reintegration", parent.Id, rebel.Id, place: rebel.DisplayName);
            campaign.MarkStrategicChange();
            campaign.MarkMapChanged();
            Warfare.RebuildFronts(campaign);
            if (DiagnosticLogs.Enabled)
                DiagnosticLogs.Write("simulation", $"REBEL_REMNANT_REABSORBED rebel={rebel.Tag} parent={parent.Tag} provinces={whole.Count}");
        }
        candidates.Clear();
    }

    /// <summary>Whether that state lists this faction as a terrorist or sanctioned organisation.</summary>
    public static bool ListedBy(Nation faction, Nation state) =>
        faction is not null && state is not null && Of(faction) is { } definition && definition.ListedBy.Contains(state.Tag);

    /// <summary>
    /// Whether a faction that has lost most of its ground goes on fighting: an insurgency with
    /// formations still in the field does, until they are gone or nobody believes in the war.
    /// The Kachin Independence Army has lost towns for sixty years without surrendering once.
    /// </summary>
    public static bool FightsOn(Campaign campaign, Nation faction, float held)
    {
        if (!WagesAWarOfTheWeak(campaign, faction)) return false;
        var standing = Standing(campaign, faction);
        var enough = Math.Max(1, campaign.Defines.FactionFightOnFormations);
        // A side that holds none of its own ground needs twice the conviction to go on - when it
        // is down to its last two or three formations. With twice the least it fights on with,
        // in the field or in hiding, the ordinary bar is enough: that is how a war of the weak
        // goes on when the strong hold the towns. Under this clause alone the Arakan Army gave up
        // with fifty-five thousand men in hiding, the ADF with seven formations in the field and
        // HTS with eleven, each with a third of its people still for the war (SimBench --pockets,
        // November 2026).
        if (held >= 0.999f && standing < 2 * enough &&
            faction.WarSupport <= campaign.Defines.FactionFightOnSupport * 2f) return false;
        if (faction.WarSupport <= campaign.Defines.FactionFightOnSupport) return false;
        return standing >= campaign.Defines.FactionFightOnFormations;
    }

    /// <summary>
    /// Whether this side fights the war of the weak: every rising and breakaway, not only the
    /// insurgencies the 2024 history names - a war of the weak is not given up because the
    /// strong hold the towns (GuerrillaWar).
    /// </summary>
    public static bool WagesAWarOfTheWeak(Campaign campaign, Nation faction) =>
        campaign is not null && faction is not null &&
        (Of(faction) is { Insurgency: true } ||
         campaign.Defines.RisingsFightOn && (faction.SecededFromId >= 0 || !string.IsNullOrEmpty(faction.FoundedInRevolt) ||
                                             faction.Name.StartsWith("rising:", StringComparison.Ordinal)));

    /// <summary>
    /// Its formations in the field, and the detachments it could still field from hiding: a
    /// rising whose last formation scattered into the villages this week has not given up.
    /// </summary>
    public static int Standing(Campaign campaign, Nation faction)
    {
        if (campaign is null || faction is null) return 0;
        var standing = Partisans.DetachmentsInHiding(campaign, faction);
        foreach (var army in campaign.Armies)
            if (army.NationId == faction.Id && army.Strength > 0f) standing++;
        return standing;
    }

    /// <summary>
    /// A side of the war of the weak with at least the formations it fights on with, in the
    /// field or in hiding (<see cref="FightsOn"/>). Its home front reads its fighters, not its
    /// towns (WarWeariness.MoodOf).
    /// </summary>
    public static bool HoldsOnByArms(Campaign campaign, Nation faction) =>
        WagesAWarOfTheWeak(campaign, faction) && Standing(campaign, faction) >= Math.Max(1, campaign.Defines.FactionFightOnFormations);

    /// <summary>
    /// A side of the war of the weak with no region of its own left that is still at war and
    /// still fights on as a side holding nothing does (<see cref="FightsOn"/> with all of it
    /// lost): the formations, in the field or in hiding, and the people behind the war. The
    /// three rules that end a country which owns no ground - its fall (MovementFall.Decide),
    /// the war ended for it that week (MovementFall.EndLostWars) and its army laid down with
    /// its state (CapitalCore) - ask this first, and leave such a side to be beaten in the field.
    ///
    /// They were written for a state overrun, and they read a rising's last town as its last
    /// soldier. HTS, ten formations in the field and war support 0.95, capitulated the week the
    /// government took Idlib, and its formations laid down their arms where they stood - where it
    /// had held out to the end of the run before this branch (SimBench 730 --pockets, seed 4242,
    /// 17 November 2026). A war of the weak is lost when the fighters or the will are gone; the
    /// day either goes, this answers no and the old rules end it the same week.
    /// </summary>
    public static bool FightsOnWithoutGround(Campaign campaign, Nation faction)
    {
        if (campaign?.Defines is not { RisingsFightOnWithoutGround: true } || faction is null) return false;
        // A named Movement returning to exile/underground when its last province falls
        // lives on through MovementFall.GoIntoExile rather than staying a headless state.
        if ((Movements.BaseDefinitionOf(faction) is not null || !string.IsNullOrEmpty(faction.GraduatedMovementId)) &&
            Of(faction) is not { Insurgency: true })
            return false;
        var atWar = false;
        var wars = Warfare.LiveWars(campaign);
        for (var index = 0; index < wars.Count && !atWar; index++)
            atWar = !wars[index].Ended && wars[index].Involves(faction.Id);
        return atWar && FightsOn(campaign, faction, 1f);
    }

    /// <summary>
    /// Whether the peace of a deadlock in this war - the line as the border
    /// (PeaceTerms.StatusQuo) - would leave this side nothing: no province of its own kept and
    /// none gained once the line is drawn into whole regions (PeaceNegotiation.StatusQuoLeavesNothing),
    /// while it is a side of the war of the weak that would fight on with nothing
    /// (<see cref="FightsOnWithoutGround"/>). To it that peace is a capitulation under a kinder
    /// name, and a computer in its place neither offers it nor accepts it (AiStatecraft.Negotiate,
    /// PeaceNegotiation.Acceptance).
    ///
    /// Without this the fall that <see cref="FightsOnWithoutGround"/> held off came back by the
    /// treaty: HTS, kept in the war with ten formations and war support 0.93, signed "each side
    /// keeps the ground it held" on day 543 holding none, and its formations fell with it three
    /// days later (SimBench 730 --pockets, seed 4242, 17 November 2026). A white peace, which
    /// gives ground back, is still a peace it may take.
    /// </summary>
    public static bool KeepsNothingByTheLine(Campaign campaign, StrategicWar war, Nation side) =>
        FightsOnWithoutGround(campaign, side) && PeaceNegotiation.StatusQuoLeavesNothing(campaign, war, side);

    /// <summary>
    /// Whether any computer-run member of one side of this war would keep nothing by the line
    /// (<see cref="KeepsNothingByTheLine"/>). A coalition's leader signs for all of it, and the
    /// Arakan Army, eight formations and war support 0.81, was signed out of existence by the
    /// National Unity Government's last formation accepting the line for the whole side (SimBench
    /// 730 --pockets, seed 20260830, 17 November 2026). The member who would lose everything
    /// holds the side back from that peace.
    /// </summary>
    public static bool SideKeepsNothingByTheLine(Campaign campaign, StrategicWar war, bool attackers)
    {
        if (campaign is null || war is null) return false;
        foreach (var id in war.Side(attackers))
            if (campaign.NationById(id) is { IsHuman: false } member && KeepsNothingByTheLine(campaign, war, member))
                return true;
        return false;
    }

    private static Nation Found(Campaign campaign, FactionDefinition definition)
    {
        var topology = campaign.ProvinceMap;
        var parent = campaign.NationByTag(definition.Parent);
        if (parent is null) { Log(definition, "no parent"); return null; }

        var ground = Ground(campaign, parent, definition.Regions, definition.Areas, definition.Except);
        if (ground.Count == 0) { Log(definition, "no ground"); return null; }
        var mapIndex = SecessionEvents.FreeMapIndex(campaign);
        if (mapIndex <= 0) { Log(definition, "no map index"); return null; }

        var touched = new HashSet<int>();
        foreach (var province in ground) touched.Add(topology.ProvinceToState[province]);
        var parentPopulation = Math.Max(1L, campaign.StatesOf(parent).Sum(state => Math.Max(0L, state.Population)));

        var born = campaign.AddNation(PoliticsCore.Founded(campaign, new Nation
        {
            Tag = definition.Tag,
            Iso = definition.Tag,
            Name = definition.Name.Length > 0 ? definition.Name : definition.Tag,
            Continent = parent.Continent,
            Region = parent.Region,
            Color = definition.Colour,
            MapIndex = mapIndex,
            CapitalName = definition.Capital,
            OutputScale = parent.OutputScale,
            StandardOfLiving = parent.StandardOfLiving,
            Literacy = parent.Literacy,
            LiteracyOffset = parent.LiteracyOffset,
            Productivity = parent.Productivity,
            Urbanisation = parent.Urbanisation,
            AgricultureShare = parent.AgricultureShare,
            TaxRate = parent.TaxRate,
            WelfareSpending = parent.WelfareSpending,
            EducationSpending = parent.EducationSpending,
            Stability = definition.Stability,
            WarSupport = definition.WarSupport,
            PoliticsChangedDay = -3650
        }, definition.Government, definition.Ideology, RegimeCause.CivilWar, parent.Id));
        born.FactionId = definition.Id;
        born.SecededFromId = parent.Id;
        born.RevoltParentId = parent.Id;
        if (definition.ParentCapital.Length > 0 && !float.IsNaN(definition.ParentCapitalLatitude))
        {
            parent.CapitalName = definition.ParentCapital;
            parent.CapitalLatitude = definition.ParentCapitalLatitude;
            parent.CapitalLongitude = definition.ParentCapitalLongitude;
            // This is an authored change of city (Marib / Port Sudan), not a saved
            // government's lost capital. The final locate pass must place the new city.
            parent.CapitalProvinceId = parent.CapitalStateMapIndex = parent.GovernmentSeatProvinceId = 0;
        }
        if (!float.IsNaN(definition.CapitalLatitude))
        {
            born.CapitalLatitude = definition.CapitalLatitude;
            born.CapitalLongitude = definition.CapitalLongitude;
        }

        StatePartition.Annex(campaign, ground, born, asConquest: false);
        // The faction's authored ground is its homeland from day one, so the fall flow can
        // see it if it ever loses all of it (a faction that falls is a faction that ended).
        var own = campaign.StatesOf(born);
        campaign.Homelands[born.Id] = own.Select(state => state.MapIndex).ToList();
        var people = own.Sum(state => Math.Max(0L, state.Population));
        var share = M.Clamp01(people / (float)parentPopulation);
        born.Population = people;
        born.Gdp = float.IsNaN(definition.Gdp) ? MathF.Max(Nation.GdpEpsilon, parent.Gdp * share) : definition.Gdp;
        born.Treasury = MathF.Max(0f, parent.Treasury * (float.IsNaN(definition.Gdp) ? share : M.Clamp01(definition.Gdp / MathF.Max(Nation.GdpEpsilon, parent.Gdp))));
        born.ManpowerReserve = parent.ManpowerReserve * share;
        if (own.Length > 0) born.Urbanisation = own.Average(state => state.Urbanization);
        SecessionResearch.Inherit(campaign, parent, born, own, parentPopulation);

        var peoples = definition.Peoples.Count > 0 ? definition.Peoples : new List<string>(parent.FoundedCultures);
        born.FoundedCultures.Clear();
        born.FoundedCultures.AddRange(peoples);
        if (peoples.Count > 0) DemographyCatalog.Declare(born.Tag, peoples);

        var formations = TakeFormations(campaign, parent, born, definition.ArmyShare) +
                         StandUp(campaign, born, definition.Fighters);
        if (definition.ParentFighters > 0)
            StandUp(campaign, parent, definition.ParentFighters);
        var raised = 0;
        var regions = own.OrderByDescending(state => state.Population).ToList();
        for (var attempt = 0; attempt < definition.Militia && regions.Count > 0; attempt++)
            if (MilitiaCore.Found(campaign, born, regions[attempt % regions.Count])) raised++;

        Stand(campaign, definition, parent, born);
        // Years of fighting on its own ground are what it has instead of a general staff.
        if (definition.Insurgency && definition.Relation != "peace")
            ModifierSystem.Grant(campaign, born, "seasoned_insurgency", Math.Max(1, campaign.Defines.FactionSeasonedDays));
        if (definition.ParentModifier.Length > 0)
            ModifierSystem.Grant(campaign, parent, definition.ParentModifier, Math.Max(1, campaign.Defines.FactionSeasonedDays));
        if (definition.Overlord.Length > 0) Answer(campaign, definition, born);
        foreach (var tag in definition.Patrons)
            if (campaign.NationByTag(tag) is { } patron && patron.Id != born.Id)
            {
                OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, patron.Id, born.Id), "armed_us");
                OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, patron.Id, parent.Id), "armed_our_enemy");
            }

        DiagnosticLogs.Write("simulation",
            $"FACTION {born.Tag} parent={parent.Tag} provinces={ground.Count} regions={own.Length} touched={touched.Count} " +
            $"people={people} formations={formations} militia={raised} relation={definition.Relation}");
        return born;
    }

    /// <summary>How the faction and its parent stand on the first day.</summary>
    private static void Stand(Campaign campaign, FactionDefinition definition, Nation parent, Nation born)
    {
        var relation = CampaignDiplomacy.Get(campaign, parent.Id, born.Id);
        OpinionSystem.Remember(campaign, relation, "seceded_from_us");
        switch (definition.Relation)
        {
            case "war":
            {
                relation.Stance = DiplomaticStance.AtWar;
                OpinionSystem.Remember(campaign, relation, "fought_a_war");
                parent.WarSupport = MathF.Max(parent.WarSupport, definition.WarSupport * 0.9f);
                var claimed = campaign.States.FirstOrDefault(state => state.NationMapIndex == born.MapIndex &&
                                  string.Equals(state.Name, definition.Capital, StringComparison.OrdinalIgnoreCase)) ??
                              campaign.StatesOf(born).OrderByDescending(state => state.Population).FirstOrDefault();
                var war = new StrategicWar
                {
                    Id = campaign.Wars.Count == 0 ? 0 : campaign.Wars.Max(other => other.Id) + 1,
                    Name = definition.WarName.Length > 0 ? definition.WarName : $"{parent.DisplayName}–{born.DisplayName} War",
                    AttackerId = parent.Id,
                    DefenderId = born.Id,
                    StartedDay = campaign.ElapsedDays,
                    CivilConflict = true,
                    AiNegotiationUnlockDay = campaign.ElapsedDays + Math.Max(0, campaign.Defines.CivilWarNegotiationDays),
                    ClaimedStateMapIndex = claimed?.MapIndex ?? -1
                };
                campaign.Wars.Add(war);
                campaign.MarkWarsChanged();
                // What it holds of the parent's own ground besides: occupied, not owned, so that
                // a peace is what decides whose it is.
                var held = Ground(campaign, parent, definition.HoldsRegions, definition.Holds, new());
                foreach (var province in held) campaign.SetProvinceController(province, (ushort)born.MapIndex);
                break;
            }
            case "truce":
                relation.Stance = DiplomaticStance.Truce;
                relation.TruceUntil = campaign.ElapsedDays + definition.TruceDays;
                OpinionSystem.Remember(campaign, relation, "fought_a_war");
                break;
        }
        if (definition.CoBelligerentAgainst.Count > 0)
        {
            relation.Stance = DiplomaticStance.Allied;
            relation.AllianceSinceDay = campaign.ElapsedDays;
            campaign.NoteAllianceChange();
            foreach (var enemyTag in definition.CoBelligerentAgainst)
            {
                var enemy = campaign.NationByTag(enemyTag);
                if (enemy is null || enemy.Id == born.Id) continue;
                var war = Warfare.OpenWars(campaign).FirstOrDefault(w => !w.Ended && w.Involves(parent.Id) && w.Involves(enemy.Id) && w.Opposes(parent.Id, enemy.Id));
                if (war is null) continue;
                if (war.IsAttacking(parent.Id)) war.AttackerAllies.Add(born.Id);
                else war.DefenderAllies.Add(born.Id);
                var enemyRelation = CampaignDiplomacy.Get(campaign, born.Id, enemy.Id);
                enemyRelation.Stance = DiplomaticStance.AtWar;
                OpinionSystem.Remember(campaign, enemyRelation, "fought_a_war");
                campaign.MarkWarsChanged();
            }
        }
    }

    /// <summary>
    /// The third countries of every faction's war, or of one faction's. After the opening deployment on
    /// purpose: a country at war is deployed with its whole army to that war, and the Union's would have
    /// stood in Afghanistan to the last division. It joins afterwards, its army stays where it was posted,
    /// and only the expeditionary brigades written for it stand at the front.
    /// </summary>
    internal static void JoinAllies(Campaign campaign, Nation only = null)
    {
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var born = nations[i];
            if (only is not null && born.Id != only.Id) continue;
            if (Of(born) is not { } definition || definition.ParentAllies.Count + definition.Allies.Count == 0) continue;
            if (campaign.NationById(born.SecededFromId) is not { } parent) continue;
            var war = Warfare.LiveWars(campaign).FirstOrDefault(w => !w.Ended && w.Opposes(parent.Id, born.Id));
            if (war is null) continue;
            foreach (var (tag, fighters) in definition.ParentAllies) Join(campaign, war, tag, fighters, parent, born);
            foreach (var (tag, fighters) in definition.Allies) Join(campaign, war, tag, fighters, born, parent);
        }
    }

    /// <summary>Brigades stood up after the opening deployment have no province yet: they stand at the capital given.</summary>
    private static void Post(Campaign campaign, int from, Nation at)
    {
        for (var index = from; index < campaign.Armies.Count; index++)
        {
            var army = campaign.Armies[index];
            if (army.ProvinceId > 0) continue;
            army.Latitude = at.CapitalLatitude;
            army.Longitude = at.CapitalLongitude;
            if (at.CapitalProvinceId <= 0) continue;
            army.ProvinceId = at.CapitalProvinceId;
            army.StateMapIndex = at.CapitalStateMapIndex;
        }
    }

    /// <summary>
    /// A country that fights a faction's war from its first day on one side (<paramref name="side"/>)
    /// against the other: at war with it, in the war's coalition, and with fighters of its own stood
    /// up at the capital of the side it fights for - Soviet divisions round Kabul.
    /// </summary>
    private static void Join(Campaign campaign, StrategicWar war, string tag, int fighters, Nation side, Nation enemy)
    {
        var ally = campaign.NationByTag(tag);
        if (ally is null || ally.Id == side.Id || ally.Id == enemy.Id || war.Involves(ally.Id)) return;
        if (war.IsAttacking(side.Id)) war.AttackerAllies.Add(ally.Id);
        else war.DefenderAllies.Add(ally.Id);
        var relation = CampaignDiplomacy.Get(campaign, ally.Id, enemy.Id);
        relation.Stance = DiplomaticStance.AtWar;
        OpinionSystem.Remember(campaign, relation, "fought_a_war");
        campaign.MarkWarsChanged();
        if (fighters <= 0) return;
        var first = campaign.Armies.Count;
        StandUp(campaign, ally, fighters);
        Post(campaign, first, side);
    }

    private static void Answer(Campaign campaign, FactionDefinition definition, Nation born)
    {
        var overlord = campaign.NationByTag(definition.Overlord);
        if (overlord is null || overlord.Id == born.Id || !SubjectCatalog.Knows(definition.SubjectType)) return;
        born.OverlordId = overlord.Id;
        born.SubjectType = definition.SubjectType;
        born.SubjectSinceDay = campaign.ElapsedDays - 1500;
        born.LibertyDesire = 0f;
        OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, overlord.Id, born.Id), "historic_friendship");
    }

    /// <summary>
    /// The part of the parent's army that was the faction's: every n-th formation by id, so it
    /// gets a cross-section of what the parent had rather than its best or its worst. The
    /// deployment pass that follows posts them on the faction's own ground.
    /// </summary>
    private static int TakeFormations(Campaign campaign, Nation parent, Nation born, float share)
    {
        if (share <= 0f) return 0;
        var theirs = campaign.Armies.Where(army => army.NationId == parent.Id && army.EmbarkedFleetId < 0)
            .OrderBy(army => army.Id).ToList();
        var wanted = (int)MathF.Round(theirs.Count * share);
        if (wanted <= 0) return 0;
        var step = theirs.Count / (float)wanted;
        var moved = 0;
        for (var index = 0; index < wanted; index++)
        {
            var army = theirs[Math.Min(theirs.Count - 1, (int)(index * step))];
            if (army.NationId == born.Id) continue;
            army.NationId = born.Id;
            army.AssignedWarId = -1;
            army.ArmyGroupId = -1;
            army.FrontLineId = -1;
            army.OrderKind = ArmyOrder.Manual;
            army.Route.Clear();
            army.PlannedRoute.Clear();
            army.DirectOrder = false;
            moved++;
        }
        return moved;
    }

    /// <summary>
    /// Its own fighters as formations. Battle-hardened and badly equipped - an insurgency's
    /// army - and posted with everybody else's by the deployment pass that follows.
    /// </summary>
    private static int StandUp(Campaign campaign, Nation born, int fighters)
    {
        if (fighters <= 0) return 0;
        const int size = (int)MilitaryBootstrap.DivisionSize;
        var count = 1 + (fighters - 1) / size;
        var left = fighters;
        var id = campaign.Armies.Count == 0 ? 0 : campaign.Armies.Max(army => army.Id);
        for (var index = 0; index < count; index++)
        {
            // Leave a viable last brigade when possible, without inventing fighters.
            var men = index == count - 1 ? left : Math.Min(size, left - 1000);
            left -= men;
            var variation = (born.MapIndex * 97 + index * 37) & 255;
            campaign.Armies.Add(new Army
            {
                Id = ++id,
                NationId = born.Id,
                Divisions = 1f,
                Name = $"{index + 1}. {born.Tag} Brigade",
                TemplateId = "line_infantry",
                ArmyGroupId = -1,
                Personnel = men,
                MaxPersonnel = size,
                Strength = men / MilitaryBootstrap.DivisionSize,
                Experience = 0.30f + variation % 21 / 100f,
                Equipment = 0.50f + variation % 15 / 100f,
                Cohesion = 0.72f + variation % 15 / 100f,
                Recon = 0.45f,
                Engineers = 0.30f,
                Artillery = 0.25f,
                Latitude = born.CapitalLatitude,
                Longitude = born.CapitalLongitude,
                OrderKind = ArmyOrder.Manual
            });
        }
        return count;
    }

    /// <summary>The parent's land provinces in these regions or inside these rings, less the ones inside an exception.</summary>
    private static List<int> Ground(Campaign campaign, Nation parent, List<string> regions,
        List<(float Longitude, float Latitude)[]> areas, List<(float Longitude, float Latitude)[]> except)
    {
        var topology = campaign.ProvinceMap;
        var wanted = new HashSet<int>();
        foreach (var id in regions)
            if (Movements.StateById(campaign, id) is { } state) wanted.Add(state.MapIndex);
        var result = new List<int>();
        if (wanted.Count == 0 && areas.Count == 0) return result;
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            if (topology.ProvinceToNation[province] != (ushort)parent.MapIndex || topology.IsWater(province)) continue;
            var centre = topology.CenterOf(province);
            var inside = wanted.Contains(topology.ProvinceToState[province]) ||
                         areas.Any(ring => Inside(ring, centre.Longitude, centre.Latitude));
            if (!inside || except.Any(ring => Inside(ring, centre.Longitude, centre.Latitude))) continue;
            result.Add(province);
        }
        // A ring smaller than a province holds no province's centre, and which it holds changes
        // at every recut of the map: the Wa hills and Djugu came out with nothing. Such a ring
        // takes the parent's province nearest its middle, within a degree.
        foreach (var ring in areas)
        {
            if (ring is null || ring.Length < 3) continue;
            if (result.Any(province => Inside(ring, topology.CenterOf(province).Longitude, topology.CenterOf(province).Latitude))) continue;
            var nearest = NearbyProvince(topology, parent, ring, except);
            if (nearest > 0 && !result.Contains(nearest)) result.Add(nearest);
        }
        return result;
    }

    // Only the fallback for a ring with no province centre. A nearby district should
    // not take the parent capital outside the ring when another district is available.
    // Keep an explicit claim on the city, and the previous single-province fallback.
    private static int NearbyProvince(ProvinceTopology topology, Nation parent,
        (float Longitude, float Latitude)[] ring, List<(float Longitude, float Latitude)[]> except)
    {
        float midLon = 0f, midLat = 0f;
        foreach (var (lon, lat) in ring) { midLon += lon; midLat += lat; }
        midLon /= ring.Length;
        midLat /= ring.Length;
        var scale = MathF.Cos(midLat * MathF.PI / 180f);
        var nearest = -1;
        var capital = -1;
        var best = 1f;
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            if (topology.ProvinceToNation[province] != (ushort)parent.MapIndex || topology.IsWater(province)) continue;
            var centre = topology.CenterOf(province);
            var dLat = centre.Latitude - midLat;
            var dLon = (centre.Longitude - midLon) * scale;
            var distance = MathF.Sqrt(dLat * dLat + dLon * dLon);
            if (distance >= best || except.Any(cut => Inside(cut, centre.Longitude, centre.Latitude))) continue;
            if (province == parent.CapitalProvinceId && !Inside(ring, parent.CapitalLongitude, parent.CapitalLatitude))
            {
                capital = province;
                continue;
            }
            best = distance;
            nearest = province;
        }
        return nearest > 0 ? nearest : capital;
    }

    /// <summary>Whether a point is inside a ring, by the even-odd rule.</summary>
    public static bool Inside((float Longitude, float Latitude)[] ring, float longitude, float latitude)
    {
        if (ring is null || ring.Length < 3) return false;
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var (xi, yi) = ring[i];
            var (xj, yj) = ring[j];
            if ((yi > latitude) != (yj > latitude) &&
                longitude < (xj - xi) * (latitude - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }

    private static void Log(FactionDefinition definition, string why) =>
        DiagnosticLogs.Write("simulation", $"FACTION_SKIPPED {definition.Tag} parent={definition.Parent} reason={why}");

    private static string Text(JsonElement row, string key, string fallback = "") =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    private static float? Number(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.TryGetSingle(out var number) ? number : null;

    private static List<string> Strings(JsonElement row, string key)
    {
        var result = new List<string>();
        if (!row.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                result.Add(item.GetString());
        return result;
    }

    private static List<(float Longitude, float Latitude)[]> Rings(JsonElement row, string key)
    {
        var result = new List<(float, float)[]>();
        if (!row.TryGetProperty(key, out var rings) || rings.ValueKind != JsonValueKind.Array) return result;
        foreach (var ring in rings.EnumerateArray())
        {
            if (ring.ValueKind != JsonValueKind.Array) continue;
            var points = new List<(float, float)>();
            foreach (var point in ring.EnumerateArray())
                if (point.ValueKind == JsonValueKind.Array && point.GetArrayLength() == 2)
                    points.Add((point[0].GetSingle(), point[1].GetSingle()));
            if (points.Count >= 3) result.Add(points.ToArray());
        }
        return result;
    }

    /// <summary><c>[{"tag": "SOV", "fighters": 108000}]</c>, or a plain list of tags for countries that send nobody of their own.</summary>
    private static List<(string Tag, int Fighters)> Belligerents(JsonElement row, string key)
    {
        var result = new List<(string, int)>();
        if (!row.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } plain) result.Add((plain.ToUpperInvariant(), 0));
            else if (item.ValueKind == JsonValueKind.Object && Text(item, "tag") is { Length: > 0 } tag)
                result.Add((tag.ToUpperInvariant(), item.TryGetProperty("fighters", out var men) && men.TryGetInt32(out var count) ? Math.Max(0, count) : 0));
        }
        return result;
    }

    /// <summary>A "yyyy-mm-dd" date as the day it names.</summary>
    private static bool TryDay(string text, out DateTime day) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out day);

    private static DateTime Today(Campaign campaign)
    {
        var year = Math.Clamp(campaign.Date.Year, 1, 9999);
        var month = Math.Clamp(campaign.Date.Month, 1, 12);
        return new DateTime(year, month, Math.Clamp(campaign.Date.Day, 1, DateTime.DaysInMonth(year, month)));
    }

    /// <summary>Whether a dated faction is not yet due on the day the world is at.</summary>
    private static bool NotYet(Campaign campaign, FactionDefinition definition) =>
        definition.Date.Length > 0 && TryDay(definition.Date, out var day) && Today(campaign) < day;

    // ------------------------------------------------------------------ the calendar

    /// <summary>
    /// The factions with a day of their own (<see cref="FactionDefinition.Date"/>,
    /// <see cref="FactionDefinition.TakesStateOn"/>), looked at every day; none in 2024's history,
    /// where this returns at once. A dated faction is founded on its day, or in the month after it
    /// when its ground was not to be had that morning; on the day it takes the state, a faction that
    /// still stands at war with its parent takes it. What the play has already changed stays changed:
    /// a faction gone by then takes nothing, and one founded early by a mod is not founded twice.
    /// </summary>
    private static void Calendar(Campaign campaign)
    {
        if (campaign.ElapsedDays <= 0) return;
        var catalog = All;
        List<FactionDefinition> dated = null;
        for (var i = 0; i < catalog.Count; i++)
            if (catalog[i].Date.Length > 0 || catalog[i].TakesStateOn.Length > 0) (dated ??= new()).Add(catalog[i]);
        if (dated is null) return;
        var today = Today(campaign);
        foreach (var definition in dated)
        {
            if (definition.Date.Length > 0 && TryDay(definition.Date, out var founding) && today >= founding &&
                today <= founding.AddDays(30) && campaign.NationByTag(definition.Tag) is null &&
                campaign.FeatureEnabled("de_facto_factions") && ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions))
            {
                var brigades = campaign.Armies.Count;
                var born = Found(campaign, definition);
                if (born is not null)
                {
                    SettlePopulation(campaign, born);
                    campaign.LocateCapitals(preserveExisting: true);
                    campaign.InvalidateStateIndex();
                    Post(campaign, brigades, born);
                    JoinAllies(campaign, born);
                    foreach (var war in Warfare.LiveWars(campaign).Where(w => !w.Ended && w.Involves(born.Id)).ToList())
                        FrontPlanner.ReassignAi(campaign, war);
                    campaign.MarkStrategicChange();
                    campaign.MarkMapChanged();
                    DiagnosticLogs.Write("simulation", $"FACTION_DATED {born.Tag} parent={definition.Parent} day={campaign.ElapsedDays}");
                }
            }
            if (definition.TakesStateOn.Length > 0 && TryDay(definition.TakesStateOn, out var takeover) && today >= takeover &&
                campaign.NationByTag(definition.Tag) is { SecededFromId: >= 0 } faction && !campaign.Fallen.Contains(faction.Id) &&
                // Not the player's country: their war is theirs to lose, whatever the date in history.
                campaign.NationById(faction.SecededFromId) is { IsHuman: false } parent && !campaign.Fallen.Contains(parent.Id) && parent.Movement is null &&
                Warfare.LiveWars(campaign).FirstOrDefault(w => !w.Ended && w.Involves(faction.Id) && w.Involves(parent.Id) &&
                                                               w.Opposes(faction.Id, parent.Id)) is { } civilWar)
            {
                // Ground of the faction's own that the government's troops still occupy is the faction's again.
                // The takeover moves what the government owns; left in its name, an occupied province let the
                // government in exile walk back the same day (Restoration takes ground it "controls", and the
                // rest of the homeland with it): Okello was in Kampala again by evening.
                for (var province = 1; province <= campaign.ProvinceMap.ProvinceCount; province++)
                    if (campaign.ProvinceController[province] == (ushort)parent.MapIndex &&
                        campaign.ProvinceMap.ProvinceToNation[province] == (ushort)faction.MapIndex)
                        campaign.SetProvinceController(province, (ushort)faction.MapIndex);
                TakeOver(campaign, faction, parent, civilWar);
                DiagnosticLogs.Write("simulation", $"FACTION_TOOK_STATE {faction.Tag} parent={parent.Tag} day={campaign.ElapsedDays}");
            }
        }
    }
}
