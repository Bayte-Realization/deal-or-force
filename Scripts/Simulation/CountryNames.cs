using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

// Shared by the cache and every still-visible immutable frame using this wording.
internal sealed record CountryCaption(string Title, string Short);

/// <summary>
/// What a country is called: stable keys, specific politics before the neutral identity,
/// and the player's own preference before either.
///
/// Three questions are asked in order, and they are different questions.
///
/// WHAT HAS THIS COUNTRY BECOME. A republic that proclaims an empire is not called what it
/// was called, and a proclaimed union is not called after its founder, so the government,
/// the ideology and the formable identity are asked first and the most specific row wins.
///
/// HOW DOES THIS PLAYER SPELL IT. Some countries have two names in the same language and no
/// amount of research settles which is right, because the argument is not about research.
/// Belarus and Белоруссия are the same place; which one appears on the map is a matter of
/// who is looking at it. So a country may have a <em>variant</em> - an option on the settings
/// screen, `country_name_&lt;tag&gt;`, whose value is a suffix on the localisation key:
///
///     country_name_blr = "belarus"      ->  country.BLR.name.belarus
///     country_name_blr = "belorussia"   ->  country.BLR.name.belorussia
///
/// It is data all the way down. A mod that wants the same for Ireland, Macedonia, Côte
/// d'Ivoire or the Persian Gulf adds one setting to `common/settings` and two rows to its
/// localisation, and writes no code. A variant with no row behind it changes nothing, which
/// is a feature rather than an oversight: an option can exist purely so that somebody can be
/// told their feelings have been taken into account.
///
/// AND FAILING BOTH, the plain name - which is what nearly every country uses, because
/// nearly every country's name is not an argument.
/// </summary>
public static class CountryNames
{
    /// <summary>The settings id that declares a naming variant: `country_name_blr`.</summary>
    public const string VariantPrefix = "country_name_";

    private static Dictionary<string, string> _variants;
    private static int _catalogVersion;

    /// <summary>The spelling chosen for each country that offers a choice, by tag.</summary>
    public static IReadOnlyDictionary<string, string> Variants => _variants ??= Build();

    /// <summary>
    /// Read the choices again. Called when a naming option changes and when the settings
    /// catalogue is rebuilt, so the map redraws under the new spelling immediately rather
    /// than at the next start.
    /// </summary>
    public static void Refresh()
    {
        _variants = Build();
        InvalidateDisplayNames();
    }

    internal static void InvalidateDisplayNames() => System.Threading.Interlocked.Increment(ref _catalogVersion);

    /// <summary>
    /// The language and the naming choices every country name is read in, as one number: when it
    /// changes, any name read before may read differently now. Read it BEFORE reading names, so a
    /// change in between leaves an older stamp on newer names rather than the other way round.
    /// </summary>
    internal static long SpellingStamp =>
        ((long)Loc.Revision << 32) | (uint)System.Threading.Volatile.Read(ref _catalogVersion);

    /// <summary>Reuses resolved names between render snapshots of the same campaign.</summary>
    internal sealed class DisplayNameCache
    {
        // ForDisplay reads these mutable fields. Catalog edits and language changes
        // clear the entries separately, including rules reached through a founded name recipe.
        private readonly record struct NameInputs(
            string Tag, string Name, string CustomName, string FormableId,
            string FoundKind, string FoundId, string FoundForm, string FoundBase,
            string Government, string Ideology, string StartGovernment, string StartIdeology,
            string Religion, string Culture, bool HasMovement, string ActiveMovementId, string MovementOrigin,
            string LocalHome, string Headquarters,
            bool HasTakeoverRecipe, bool ExplicitName, string EvolutionRule, bool AtlasEligible);

        private readonly record struct Entry(NameInputs Inputs, string Name, CountryCaption Caption);

        private readonly NameCachePages<Entry> _entries = new();
        private int _localizationVersion = -1;
        private int _nameCatalogVersion = -1;
        private int _movementVersion = -1;
        private Func<string, string, string> _textAdapter;

        internal int Capacity => _entries.Capacity;

        public void Prepare(int count)
        {
            var localizationVersion = Loc.Revision;
            var nameCatalogVersion = System.Threading.Volatile.Read(ref _catalogVersion);
            var textAdapter = Loc.TextAdapter;
            bool invalidate = localizationVersion != _localizationVersion ||
                nameCatalogVersion != _nameCatalogVersion || _movementVersion != MovementCatalog.Version ||
                !ReferenceEquals(textAdapter, _textAdapter);
            _entries.Prepare(count, invalidate);
            if (!invalidate) return;
            _localizationVersion = localizationVersion;
            _nameCatalogVersion = nameCatalogVersion;
            _movementVersion = MovementCatalog.Version;
            _textAdapter = textAdapter;
        }

        public string Get(Nation nation, int row) => Get(nation, row, out _);

        public string Get(Nation nation, int row, out string atlasLabel)
        {
            var name = ReadForSnapshot(nation, row, out var caption);
            atlasLabel = caption?.Short;
            return name;
        }

        internal string ReadForSnapshot(Nation nation, int row, out CountryCaption caption)
        {
            var local = nation.Movement is { Landless: true, Exile: false, Homeland.Count: 1 };
            var inputs = new NameInputs(nation.Tag, nation.Name, nation.CustomName, nation.FormedNationId,
                nation.FoundNameKind, nation.FoundNameId, nation.FoundNameForm, nation.FoundNameBase,
                nation.Government, nation.Ideology, nation.StartGovernment, nation.StartIdeology,
                nation.DeclaredReligion, nation.DeclaredCulture, nation.Movement is not null, LandlessMovementId(nation),
                MovementOriginId(nation), local ? nation.Movement.Homeland[0] : null, local ? nation.CapitalName : null,
                HasTakeoverRecipe(nation), nation.ExplicitCampaignName, StateEvolution.Key(nation),
                CountryAtlasNames.Eligible(nation));
            ref var entry = ref _entries[row];
            if (entry.Name is null || !entry.Inputs.Equals(inputs))
            {
                var name = nation.DisplayName;
                var label = CountryAtlasNames.Candidate(nation, name);
                entry = new Entry(inputs, name, label is null ? null : new CountryCaption(name, label));
            }
            caption = entry.Caption;
            return entry.Name;
        }
    }

    private static Dictionary<string, string> Build()
    {
        // Built once and swapped in whole rather than asked per label. `Resolve` runs for
        // every country on the map every time the map is relabelled, and a per-call lookup
        // would be 261 settings scans and 261 lowercase allocations for an answer that only
        // changes when a player clicks something.
        var built = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in SettingsCatalog.All)
        {
            if (definition.Id.Length <= VariantPrefix.Length ||
                !definition.Id.StartsWith(VariantPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var tag = definition.Id[VariantPrefix.Length..];
            var chosen = SettingsCatalog.Chosen(definition.Id);
            if (chosen.Length > 0) built[tag] = chosen;
        }
        return built;
    }

    /// <summary>
    /// A country's name from its tag alone, for the places that hold a tag rather than a
    /// country - a stored trade instruction, a saved war goal, a line in a log.
    ///
    /// Goes through the same rows as everything else, so a country renamed in data or spelled
    /// differently by a player's own setting reads the same here as it does on the map.
    /// </summary>
    public static string Of(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return "";
        if (!Loc.StoringName && Variants.TryGetValue(tag, out var variant) &&
            !string.IsNullOrEmpty(variant) && Loc.TryGet($"country.{tag}.name.{variant}", out var vText))
            return vText;
        return Loc.TryGet($"country.{tag}.name", out var text) ? text : tag;
    }

    /// <summary>
    /// Whose rows a country's name is read from: its own, the state it has proclaimed itself -
    /// or, for a country brought back (FormableRestorations), the country it brought back, so
    /// a restored Montenegro is called Montenegro in every form its politics can give it.
    /// </summary>
    private static string Identity(Nation nation)
    {
        var restored = FormableRestorations.RestoredTag(nation.FormedNationId);
        if (restored is not null) return "country." + restored;
        return string.IsNullOrEmpty(nation.FormedNationId) ? "country." + nation.Tag : "formable." + nation.FormedNationId;
    }

    // Only the presentation layer may prefer a historical roster to a generic
    // political title. Resolve is also used in simulation decisions and must not
    // change the names it compares for uniqueness or restoration.
    internal static bool HasOpeningIdentity(Nation nation) =>
        nation is not null && nation.Movement is null && string.IsNullOrEmpty(nation.FormedNationId) &&
        string.IsNullOrEmpty(nation.FoundNameKind) &&
        (string.IsNullOrEmpty(nation.StartGovernment) ||
            nation.StartGovernment == nation.Government && nation.StartIdeology == nation.Ideology);

    // Only the presentation name evolves. History, restoration and uniqueness
    // tests continue to compare the underlying identities.
    internal static string Evolved(Nation n, EvolutionRule rule)
    {
        if (rule is null || n.Movement is not null || !string.IsNullOrWhiteSpace(n.CustomName)) return "";
        var id = Identity(n);
        var tagged = !FlagCatalog.UsesAllocatedFlagTag(n) && string.IsNullOrEmpty(n.FoundNameKind);
        if (Variants.TryGetValue(n.Tag ?? "", out var variant) &&
            Loc.TryGet(id + ".name." + variant, out var preferred)) return preferred;
        if (rule.NameKey.Length != 0 && Loc.TryGet(rule.NameKey, out var named)) return named;
        // While a faction still contests power, its organisation's translated
        // name is not a territory to prefix with "Republic of".
        if (!string.IsNullOrEmpty(n.FactionId) && string.IsNullOrEmpty(n.FormedNationId) &&
            !string.IsNullOrEmpty(n.Name) && !HasOpeningIdentity(n) && !Loc.Has(id + ".name") &&
            !HasPoliticsOverride(id) && Loc.TryGet(n.Name, out var faction)) return faction;
        // A formable, restored state or secession must not borrow its founder's
        // arms or its founder's spelling. Only an explicit row may replace it.
        if (!tagged && string.IsNullOrEmpty(n.FormedNationId)) return "";
        var stem = id + ".style.";
        if (Loc.TextIn(Loc.Language, stem + rule.Style + ".name." + ScenarioHistory.IdentityFolder) is { Length: > 0 } dated) return dated;
        if (Loc.TryGet(stem + rule.Style + ".name", out var exact)) return exact;
        if (!string.IsNullOrEmpty(n.FormedNationId) || rule.Style == "political") return "";

        var baseKey = stem + "national.name." + ScenarioHistory.IdentityFolder;
        var basis = Loc.TextIn(Loc.Language, baseKey) ?? Loc.TextIn(Loc.Language, stem + "national.name");
        // Preserve the country's own constitutional wording when supplied.
        if (rule.Reason == "government" && HasPoliticsOverride(id))
        {
            var gov = id + ".government." + n.Government;
            if (TryRoleKey(gov + ".ideology." + n.Ideology, ".name", variant, false, out var pair)) return pair;
            if (TryRoleKey(gov, ".name", variant, false, out var constitution)) return constitution;
        }
        if (string.IsNullOrEmpty(basis))
        {
            basis = Plain(n, true, id + ".map", variant, useDatedName: false);
            if (string.IsNullOrWhiteSpace(basis) || NationNaming.LooksLikeKey(basis) ||
                NationNaming.CarriesStateForm(basis) ||
                NationNaming.CarriesStateForm(Loc.TextIn(Loc.DefaultLanguage, id + ".name"))) return "";
        }
        var format = "state.style." + rule.Style;
        if (Loc.Has(format)) return Loc.Format(format, basis);
        return "";
    }

    private static string LandlessMovementId(Nation nation) =>
        nation?.Movement is { Landless: true, Dissolved: false, Exile: false } movement ? movement.Id : "";

    private static string MovementOriginId(Nation nation) =>
        nation.Movement is { Exile: false, Id.Length: > 0 } m &&
        !m.Id.StartsWith(MovementCatalog.UndergroundPrefix, StringComparison.Ordinal) ? m.Id : nation.GraduatedMovementId;

    // A dormant movement's tag can already belong to an unrelated state when it
    // tries to emerge. Its own catalogue id survives graduation and a later exile.
    // Only an authored pair of names can follow it through that transition.
    internal static bool TryMovementName(Nation nation, out string origin, out string name)
    {
        origin = MovementOriginId(nation);
        name = "";
        if (string.IsNullOrEmpty(origin) || !string.IsNullOrEmpty(nation.FormedNationId) ||
            !string.IsNullOrEmpty(nation.FoundNameKind) || !string.IsNullOrWhiteSpace(nation.CustomName) ||
            MovementCatalog.Of(origin) is not { Template: false, Name.Length: > 0, StateName.Length: > 0 } source ||
            !string.Equals(source.Tag, nation.Tag, StringComparison.OrdinalIgnoreCase) ||
            (nation.Name != source.Name && nation.Name != source.StateName)) return false;
        if (!Loc.TryGet($"movement.{origin}.name", out var civic) ||
            !Loc.TryGet($"movement.{origin}.state_name", out var state) ||
            string.IsNullOrWhiteSpace(civic) || string.IsNullOrWhiteSpace(state)) return false;
        name = nation.Movement is { Landless: true, Exile: false } current && current.Id == origin ? civic : state;
        return true;
    }

    // A charter changes the powers of the same crown. A generic kingdom
    // template must not promote a duchy or turn an existing empire into a kingdom.
    // Old saves may have the starting government but no daily assessment yet.
    private static bool ContinuesCrown(Nation n, EvolutionRule rule) =>
        n.StartGovernment != n.Government && StateEvolution.SameRegime(n.StartGovernment, n.Government) &&
        ScenarioHistory.IdentityFolder is "1619" or "1854" && n.Movement is null &&
        string.IsNullOrEmpty(n.FormedNationId) && string.IsNullOrEmpty(n.FoundNameKind) &&
        string.IsNullOrEmpty(n.FactionId) &&
        (rule is null || rule is { Condition: "changed_government", NameKey: "", Style: "kingdom" or "constitutional_monarchy" });

    private static string CharterName(Nation n, string folder)
    {
        var style = n.Government == "absolute_monarchy" ? "kingdom" : "constitutional_monarchy";
        var exact = $"country.{n.Tag}.style.{style}.name";
        var government = $"country.{n.Tag}.government.{n.Government}";
        if (Loc.RawText(exact + "." + folder) is { Length: > 0 } dated) return dated;
        if (Loc.TryCountryNameOverride(exact, out var titled)) return titled;
        if (Loc.TryCountryNameOverride(government + ".ideology." + n.Ideology + ".name", out var pair)) return pair;
        return Loc.TryCountryNameOverride(government + ".name", out var name) ? name : "";
    }

    internal static string ForDisplay(Nation nation)
    {
        // A civic movement can already have its future state's constitution. Show the
        // organisation until it holds land, leaving simulation name comparisons alone.
        if (LandlessMovementId(nation) is { Length: > 0 } id && string.IsNullOrWhiteSpace(nation.CustomName))
        {
            var movementKey = $"movement.{id}.name";
            if (Loc.TryGet(movementKey, out var movementName) && movementName != movementKey) return movementName;
        }
        // Two committees of the same people can have identical prospective state
        // names. Until they govern, distinguish them by their own recorded locality.
        // No sponsoring government, current owner or support estimate belongs here.
        if (nation?.Movement is { Landless: true, Exile: false, Homeland.Count: 1 } state &&
            string.IsNullOrWhiteSpace(nation.CustomName) && string.IsNullOrEmpty(nation.FormedNationId) &&
            MovementCatalog.Of(state.Id) is null && Movements.HasKinRecord(nation))
        {
            var place = Loc.TryGet($"region.{state.Homeland[0]}.name", out var region)
                ? region : Loc.Get(nation.CapitalName ?? "");
            if (!string.IsNullOrWhiteSpace(place) && !NationNaming.LooksLikeKey(place))
                return Loc.Format("Movement · {0}", place);
        }
        var rule = StateEvolution.Current(nation);
        var charter = ContinuesCrown(nation, rule);
        if (!charter && (FormerCrownTitles.Display(nation, rule) ?? Evolved(nation, rule)) is { Length: > 0 } display)
            return display;
        var folder = ScenarioHistory.IdentityFolder;
        if (folder is not ("1619" or "1854") || string.IsNullOrEmpty(nation.Tag) ||
            !string.IsNullOrWhiteSpace(nation.CustomName))
        {
            var title = Resolve(nation, false);
            // Several movements store a translatable literal instead of a country key.
            // Keep simulation identities, authored names and prior political choices intact.
            return string.IsNullOrEmpty(nation.CustomName) && title == nation.Name &&
                Loc.TryGet(title, out var translated) ? translated : title;
        }
        // A change of regime can revoke the opening title even without a specific
        // translation for the new regime. Build its title from the plain country
        // name instead of wrapping a new state form around the old dynasty.
        if (!charter && !HasOpeningIdentity(nation))
            return Resolve(nation, false, useDatedName: !string.IsNullOrEmpty(nation.FormedNationId) ||
                !string.IsNullOrEmpty(nation.FoundNameKind) || nation.Movement is not null);

        var key = $"country.{nation.Tag}.name";
        if (Variants.TryGetValue(nation.Tag, out var variant) &&
            Loc.TryGet(key + "." + variant, out var preferred)) return preferred;
        if (charter && CharterName(nation, folder) is { Length: > 0 } custom) return custom;
        if (Loc.TryGet(key + "." + folder, out var dated)) return dated;

        // Some tags denote different states in the two rosters. A generic row
        // translating 1619's Duchy of Bavaria is not 1854's Kingdom of Bavaria.
        if (!string.IsNullOrWhiteSpace(nation.Name) && !NationNaming.LooksLikeKey(nation.Name) &&
            !string.Equals(nation.Name, nation.Tag, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(nation.Name, Loc.TextIn(Loc.DefaultLanguage, key), StringComparison.OrdinalIgnoreCase))
            return Loc.Get(nation.Name);
        return Loc.TryGet(key, out var own) ? own : Resolve(nation, false);
    }

    public static string Resolve(Nation nation, bool map) => Resolve(nation, map, useDatedName: true);

    // Older civil wars saved the generated label in CustomName. Recognise only
    // a settled, automatic takeover with the source tag recipe. Never edit a save
    // or erase a player's name just to repair a map label.
    internal static bool HasTakeoverRecipe(Nation n) =>
        n.NameProclaimed && n.FoundNameKind == "tag" && !string.IsNullOrEmpty(n.FoundNameId) &&
        string.IsNullOrEmpty(n.FoundNameBase) && n.NameSettledDay >= 0 &&
        (n.NameConvention is "" or "auto" or "historic") && (n.ReleasedFromId >= 0 || n.RevoltParentId >= 0);

    private static bool InheritedTitle(Nation n, out string title)
    {
        title = "";
        if (n.ExplicitCampaignName || !HasTakeoverRecipe(n)) return false;
        var basis = NationNaming.WithoutFormOfState(n.CustomName);
        if (!NationNaming.IsCompleteTitle(basis)) return false;
        if (string.Equals(basis, n.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(basis, Loc.Get(n.Name), StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(n.FormedNationId) || n.FormedNationDay < n.NameSettledDay) title = Loc.Get(n.Name);
            return true;
        }
        // A later proclamation replaced Name but not the old automatic label.
        // Match a known title rather than discarding arbitrary player text.
        if (string.IsNullOrEmpty(n.FormedNationId)) return false;
        // A civil-war restoration can inherit a tag without a proclamation date.
        if (n.FormedNationDay < n.NameSettledDay &&
            !(n.FormedNationDay < 0 && string.Equals(FormableRestorations.RestoredTag(n.FormedNationId),
                n.FoundNameId, StringComparison.OrdinalIgnoreCase))) return false;
        foreach (var definition in FormableNations.All)
            if (string.Equals(basis, definition.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(basis, Loc.Get(definition.Name), StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static string Resolve(Nation nation, bool map, bool useDatedName)
    {
        if (nation is not null && !string.IsNullOrWhiteSpace(nation.CustomName))
        {
            if (nation.ExplicitCampaignName) return nation.CustomName;
            if (!InheritedTitle(nation, out var title))
            {
                if (HasTakeoverRecipe(nation) &&
                    NationNaming.TakeoverCaption(nation) is { Length: > 0 } translated) return translated;
                return Loc.Get(nation.CustomName);
            }
            if (title.Length > 0) return title;
        }
        // A state the campaign founded carries the name its people, ground and politics
        // call for. A proclaimed formable or a restoration still wins over it: the new
        // proclamation is what the country has become, and the name it took at birth is
        // what it was.
        if (nation is not null && string.IsNullOrEmpty(nation.FormedNationId) &&
            NationNaming.Render(null, nation, map) is { Length: > 0 } founded)
            return founded;
        var identity = Identity(nation);
        var role = map ? ".map" : ".name";
        string variant = null;
        if (!Loc.StoringName) Variants.TryGetValue(nation.Tag ?? "", out variant);
        if (HasPoliticsOverride(identity))
        {
            if (TryRoleKey(identity + ".government." + nation.Government + ".ideology." + nation.Ideology, role, variant, map, out var govIdeo))
                return govIdeo;
            if (TryRoleKey(identity + ".government." + nation.Government, role, variant, map, out var govOnly))
                return govOnly;
            // An ideology's own name is for a country that has come to it: the liberal Britain of the first morning
            // is the United Kingdom, not a federal republic. What it began with is written down on the first day;
            // before that nothing has changed yet.
            if (!string.IsNullOrEmpty(nation.StartGovernment) &&
                (nation.Ideology != nation.StartIdeology || nation.Government != nation.StartGovernment) &&
                TryRoleKey(identity + ".ideology." + nation.Ideology, role, variant, map, out var ideoOnly))
                return ideoOnly;
        }
        // No name written for what it has become: the name it had, in the form its new
        // politics give a state - a France gone communist is a People's Republic. Not on the
        // map, where the short name is the label.
        var historical = !useDatedName && !map && string.IsNullOrEmpty(variant)
            ? HistoricalCountryTitles.ReformedIdentity(nation, identity) : null;
        var plain = historical ?? Plain(nation, map, identity + role, variant, useDatedName);
        // A name that already says what kind of state it is does not need a second coat of
        // paint: "Republic of United Republic of Tanzania" is the same joke as "ATM machine".
        if (!map && Form(nation) is { Length: > 0 } form && !NationNaming.CarriesStateForm(plain) &&
            !NationNaming.IsCompleteTitle(historical ?? Loc.TextIn(Loc.DefaultLanguage, identity + ".name") ?? nation.Name))
            return Loc.Format(form, plain);
        return plain;
    }

    private sealed class PoliticsStemsSnapshot
    {
        public readonly int Revision;
        public readonly HashSet<string> Stems;

        public PoliticsStemsSnapshot(int revision, HashSet<string> stems)
        {
            Revision = revision;
            Stems = stems;
        }
    }

    private static readonly object PoliticsStemsGate = new();
    private static volatile PoliticsStemsSnapshot _politicsSnapshot;

    private static bool HasPoliticsOverride(string identity)
    {
        var rev = Loc.Revision;
        var snap = _politicsSnapshot;
        if (snap is null || snap.Revision != rev)
        {
            lock (PoliticsStemsGate)
            {
                rev = Loc.Revision;
                snap = _politicsSnapshot;
                if (snap is null || snap.Revision != rev)
                {
                    var next = new HashSet<string>(StringComparer.Ordinal);
                    Loc.CollectPoliticsStems(next);
                    snap = new PoliticsStemsSnapshot(rev, next);
                    _politicsSnapshot = snap;
                }
            }
        }
        return snap.Stems.Contains(identity);
    }

    private static bool TryRoleKey(string stem, string role, string variant, bool map, out string result)
    {
        var key = stem + role;
        if (!string.IsNullOrEmpty(variant) && Loc.TryGet(key + "." + variant, out result)) return true;
        if (Loc.TryGet(key, out result)) return true;
        if (map)
        {
            var named = stem + ".name";
            if (!string.IsNullOrEmpty(variant) && Loc.TryGet(named + "." + variant, out result)) return true;
            if (Loc.TryGet(named, out result)) return true;
        }
        result = null;
        return false;
    }

    /// <summary>The name with no form of state in it: the country's row, or its own name.</summary>
    private static string Plain(Nation nation, bool map, string key, string variant, bool useDatedName)
    {
        if (!string.IsNullOrEmpty(variant) && Loc.TryGet(key + "." + variant, out var vText)) return vText;
        // A world of another year calls some countries what they were called then: "country.DEU.name.1986"
        // is West Germany, and 2024's world keeps "country.DEU.name".
        if (useDatedName && !ScenarioHistory.IsBase && Loc.TryGet(key + "." + ScenarioHistory.IdentityFolder, out var thenText)) return thenText;
        if (Loc.TryGet(key, out var kText)) return kText;
        if (TryMovementName(nation, out _, out var movement)) return movement;
        if (map) return Plain(nation, false, key[..^".map".Length] + ".name", variant, useDatedName);
        // A proclaimed state whose identity row was never written is still the state its
        // catalogue names. Eighty-one of the eighty-six formables carry a name in their data
        // and no localisation row, and the row's absence used to put the key itself on the
        // map: "formable.gulf_union.name" where a country's name belonged.
        if (FormableNameOf(key) is { Length: > 0 } formable) return formable;
        // An armed opposition is named for what it wants and the country it wants it in:
        // "rising:salvation_front:ETH" reads "National Salvation Front of Ethiopia" in the
        // reader's own language, with the country's own translated name (CivilWarOutbreak).
        if (TryResolveRising(nation.Name, out var rising)) return rising;
        return NameOfRecord(nation);
    }

    /// <summary>
    /// The name stored on the nation, translated where it can be and never handed back as a
    /// key. A save written while the name had been stored as a recipe - the old Gulf Union
    /// card - must open as a country, not as "formable.gulf_union.name".
    /// </summary>
    private static string NameOfRecord(Nation nation)
    {
        if (TryResolveRising(nation.Name, out var rising)) return rising;
        var raw = SanitizeRisingText(nation.Name ?? "");
        if (NationNaming.TryTranslate(raw, out var translated)) return translated;
        if (FormableNameOf(raw) is { Length: > 0 } formable) return formable;
        // Nothing left but the country's own row, and failing that its tag. A tag is short,
        // ugly and true; a key is none of those things.
        if (Loc.TryGet($"country.{nation.Tag}.name", out var own) && own.Length > 0) return own;
        if (!string.IsNullOrWhiteSpace(nation.Tag)) return nation.Tag;
        return NationNaming.LooksLikeKey(raw) || HasRisingRecipe(raw) ? "" : raw;
    }

    /// <summary>The catalogue name behind a "formable.&lt;id&gt;.name" key, or nothing.</summary>
    private static string FormableNameOf(string key)
    {
        if (string.IsNullOrEmpty(key) || !key.StartsWith("formable.", StringComparison.Ordinal)) return "";
        var id = key["formable.".Length..];
        if (id.EndsWith(".name", StringComparison.Ordinal)) id = id[..^".name".Length];
        else if (id.EndsWith(".map", StringComparison.Ordinal)) id = id[..^".map".Length];
        var definition = FormableNations.Find(id);
        return definition is { Name.Length: > 0 } ? Loc.GetOr(definition.Name, definition.Name) : "";
    }

    /// <summary>
    /// A name written into history or a war's record, read back for the player: translated
    /// where a row exists, the catalogue's name where the record holds a key, and nothing
    /// rather than a key when neither can answer. Chronicle entries outlive the language and
    /// the catalogue version that wrote them, so both routes are needed at read time.
    /// </summary>
    public static string Recorded(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (TryResolveRising(text, out var rising)) return rising;
        if (HasRisingRecipe(text))
        {
            var cleaned = SanitizeRisingText(text);
            return string.IsNullOrEmpty(cleaned) || NationNaming.LooksLikeKey(cleaned) ? "" : cleaned;
        }
        if (Loc.Has(text)) return Loc.Get(text);
        if (FormableNameOf(text) is { Length: > 0 } formable) return formable;
        return NationNaming.LooksLikeKey(text) ? "" : text;
    }

    /// <summary>
    /// Iteratively peels nested <c>rising:template:TAG:Label</c> prefixes (up to depth 8)
    /// until the innermost country tag and clean base label are reached.
    /// </summary>
    public static bool TryUnwrapRisingBase(string raw, out string tag, out string label)
    {
        tag = "";
        label = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var current = raw.Trim();
        if (!current.StartsWith("rising:", StringComparison.Ordinal)) return false;

        var innerTag = "";
        var innerLabel = "";
        for (var depth = 0; depth < 8; depth++)
        {
            if (!current.StartsWith("rising:", StringComparison.Ordinal)) break;
            var parts = current.Split(':', 4);
            if (parts.Length < 3) break;
            var candidateTag = parts[2].Trim();
            if (candidateTag.Length > 0 && !candidateTag.StartsWith("rising:", StringComparison.Ordinal))
                innerTag = candidateTag;
            var candidateLabel = parts.Length >= 4 ? parts[3].Trim() : "";
            var nestedIdx = candidateLabel.IndexOf("rising:", StringComparison.Ordinal);
            if (nestedIdx >= 0 && (nestedIdx == 0 || nestedIdx + 7 == candidateLabel.Length ||
                                   !char.IsWhiteSpace(candidateLabel[nestedIdx + 7])))
            {
                current = candidateLabel[nestedIdx..];
                continue;
            }
            innerLabel = candidateLabel;
            break;
        }

        if (HasRisingRecipe(innerLabel)) innerLabel = "";
        innerTag = innerTag.Replace(':', ' ').Trim();

        string resolved;
        if (innerTag.Length > 0 && Loc.Has("country." + innerTag + ".name"))
            resolved = Loc.Get("country." + innerTag + ".name");
        else if (FormableNameOf(innerLabel) is { Length: > 0 } formable)
            resolved = formable;
        else if (innerLabel.Length > 0)
            resolved = Loc.Get(innerLabel);
        else
            resolved = "";

        if (HasRisingRecipe(resolved) || NationNaming.LooksLikeKey(resolved)) resolved = "";

        tag = innerTag;
        label = resolved.Trim();
        return tag.Length > 0 || label.Length > 0;
    }

    /// <summary>
    /// Extracts the innermost parent tag and clean country name from <paramref name="parent"/>
    /// before building a new <c>rising:</c> identifier, preventing nested prefixes.
    /// </summary>
    public static (string Tag, string Name) RisingParent(Nation parent)
    {
        if (parent is null) return ("", "");
        if (!string.IsNullOrEmpty(parent.Name) &&
            parent.Name.StartsWith("rising:", StringComparison.Ordinal) &&
            TryUnwrapRisingBase(parent.Name, out var innerTag, out var innerLabel))
        {
            var resolved = !string.IsNullOrWhiteSpace(innerLabel)
                ? innerLabel
                : !string.IsNullOrWhiteSpace(innerTag) ? Of(innerTag) : "";
            return (innerTag, SanitizeRisingText(resolved));
        }
        if (parent.FoundNameKind == "tag" &&
            !string.IsNullOrEmpty(parent.FoundNameId) &&
            !HasRisingRecipe(parent.FoundNameId))
            return (parent.FoundNameId, SanitizeRisingText(Of(parent.FoundNameId)));
        var cleanName = SanitizeRisingText(parent.Name ?? "");
        if (string.IsNullOrWhiteSpace(cleanName) && !string.IsNullOrWhiteSpace(parent.Tag))
            cleanName = SanitizeRisingText(Of(parent.Tag));
        return (parent.Tag ?? "", cleanName);
    }

    /// <summary>
    /// Resolves any <c>rising:...</c> string (including nested and <c>template@regId@regName</c>
    /// variants) using the innermost country base, never returning raw <c>rising:</c> text.
    /// </summary>
    public static bool TryResolveRising(string raw, out string resolved)
    {
        resolved = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("rising:", StringComparison.Ordinal)) return false;
        var parts = trimmed.Split(':', 4);
        if (parts.Length < 2) return false;

        var country = TryUnwrapRisingBase(trimmed, out var innerTag, out var innerLabel)
            ? (!string.IsNullOrWhiteSpace(innerLabel) ? innerLabel : !string.IsNullOrWhiteSpace(innerTag) ? Of(innerTag) : "")
            : "";
        if (HasRisingRecipe(country)) country = "";

        var templateSpec = parts[1].Trim();
        var templateParts = templateSpec.Split('@', 3);
        string candidate;
        if (templateParts.Length == 3)
        {
            var regionKey = templateParts[1].Trim();
            var regionFallback = SanitizeRisingText(templateParts[2].Trim());
            var region = !string.IsNullOrEmpty(regionKey) && Loc.Has("region." + regionKey + ".name")
                ? Loc.Get("region." + regionKey + ".name")
                : !string.IsNullOrEmpty(regionFallback) ? Loc.Get(regionFallback) : "";
            if (string.IsNullOrWhiteSpace(country) && string.IsNullOrWhiteSpace(region)) return false;
            var locKey = "rising." + templateParts[0].Trim();
            candidate = Loc.Has(locKey)
                ? Loc.Format(locKey, country, region)
                : (!string.IsNullOrWhiteSpace(region)
                    ? (!string.IsNullOrWhiteSpace(country) ? $"{region} ({country})" : region)
                    : country);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(country)) return false;
            var locKey = "rising." + templateSpec;
            candidate = Loc.Has(locKey) ? Loc.Format(locKey, country) : country;
        }

        candidate = candidate.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || HasRisingRecipe(candidate) || NationNaming.LooksLikeKey(candidate))
            return false;
        resolved = candidate;
        return true;
    }

    /// <summary>
    /// Strips or unwraps any leading or embedded <c>rising:...</c> text into a clean label,
    /// never returning raw <c>rising:</c>.
    /// </summary>
    public static string SanitizeRisingText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw ?? "";
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("rising:", StringComparison.Ordinal))
        {
            if (TryUnwrapRisingBase(trimmed, out var tag, out var label))
            {
                var clean = !string.IsNullOrWhiteSpace(label) ? label : !string.IsNullOrWhiteSpace(tag) ? Of(tag) : "";
                return HasRisingRecipe(clean) ? "" : clean;
            }
            return "";
        }
        var idx = trimmed.IndexOf("rising:", StringComparison.Ordinal);
        if (idx >= 0 && (idx + 7 == trimmed.Length || !char.IsWhiteSpace(trimmed[idx + 7])))
        {
            var tail = trimmed[idx..];
            if (TryUnwrapRisingBase(tail, out var tag, out var label))
            {
                var replacement = !string.IsNullOrWhiteSpace(label) ? label : !string.IsNullOrWhiteSpace(tag) ? Of(tag) : "";
                if (string.IsNullOrWhiteSpace(replacement) || HasRisingRecipe(replacement)) return "";
                return (trimmed[..idx] + replacement).Trim();
            }
            return "";
        }
        return raw;
    }

    internal static bool HasRisingRecipe(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var idx = text.IndexOf("rising:", StringComparison.Ordinal);
        if (idx < 0) return false;
        return idx == 0 || idx + 7 == text.Length || !char.IsWhiteSpace(text[idx + 7]);
    }

    /// <summary>
    /// The form of state a change of politics gives a name ("name.form.*" rows), or nothing.
    /// Only a change: a country is called what it was called in 2024 until it becomes
    /// something else, and Spain is not renamed the Kingdom of Spain on the first morning.
    /// </summary>
    public static string Form(Nation nation)
    {
        var restored = FormableRestorations.RestoredTag(nation?.FormedNationId);
        if (nation is null || nation.Movement is not null ||
            (!string.IsNullOrEmpty(nation.FormedNationId) && restored is null) ||
            (nation.Name?.StartsWith("rising:", StringComparison.Ordinal) == true) ||
            string.IsNullOrEmpty(nation.StartGovernment)) return "";
        static string RowKey(string key) => Loc.Has(key) ? key : "";
        if (nation.Ideology != nation.StartIdeology)
        {
            if (nation.Ideology == "communism") return RowKey("name.form.communism");
            if (nation.Ideology == "fascism") return RowKey("name.form.fascism");
        }
        if (nation.Government == nation.StartGovernment) return "";
        static bool Monarchy(string government) => government is "absolute_monarchy" or "constitutional_monarchy";
        static bool Republic(string government) => government is "parliamentary_republic" or "presidential_republic" or "direct_democracy";
        if (Monarchy(nation.Government)) return Monarchy(nation.StartGovernment) ? "" : RowKey("name.form.kingdom");
        if (Monarchy(nation.StartGovernment) && Republic(nation.Government)) return RowKey("name.form.republic");
        return nation.Government switch
        {
            "theocracy" => RowKey(Muslim(nation) ? "name.form.islamic_republic" : "name.form.holy_state"),
            "federation" => RowKey("name.form.federation"),
            "technocracy" => RowKey("name.form.technate"),
            "provisional_government" => RowKey("name.form.provisional"),
            _ => ""
        };
    }

    private static bool Muslim(Nation nation)
    {
        if (!string.IsNullOrWhiteSpace(nation.DeclaredReligion) && !StateIdentity.IsSecular(nation.DeclaredReligion))
            return nation.DeclaredReligion is "sunni" or "shia" or "ibadi" or "sufi";
        var tag = FormableRestorations.RestoredTag(nation.FormedNationId) ?? nation.Tag;
        var culture = DemographyCatalog.Culture(DemographyCatalog.PrimaryCulture(tag));
        if (culture is null) return false;
        var share = 0f;
        foreach (var (faith, weight) in culture.Religions)
            if (faith is "sunni" or "shia" or "ibadi" or "sufi") share += weight;
        return share >= 0.5f;
    }

    /// <summary>What every country was on the day it was first seen, for <see cref="Form"/>.</summary>
    public static void Remember(Campaign campaign)
    {
        foreach (var nation in campaign.Nations)
        {
            if (!string.IsNullOrEmpty(nation.StartGovernment)) continue;
            nation.StartGovernment = nation.Government ?? "";
            nation.StartIdeology = nation.Ideology ?? "";
        }
    }

    private static Dictionary<string, CityDefinition> _citiesByName;
    private static IReadOnlyList<CityDefinition> _citiesFrom;

    /// <summary>
    /// A country's capital in the reader's language. A capital is a city, so this is that city's
    /// name exactly as the map letters it (city.&lt;id&gt;.name) - the dossier said "Warsaw" under a
    /// map that said "Варшава", and after a government had moved it said the name of a region.
    /// With a campaign it is the city the government sits in today, which in a war may be a
    /// temporary one. Only a capital the map has no city for goes by a name: see
    /// <see cref="CapitalByName"/>.
    /// </summary>
    public static string Capital(Nation nation, Campaign campaign = null)
    {
        if (nation is null) return "";
        if (campaign is null)
            return CapitalCore.City(nation) is { } city ? CapitalCityName(nation, city) : CapitalByName(nation.CapitalName);
        var seat = CapitalCore.EffectiveName(campaign, nation);
        return string.IsNullOrWhiteSpace(seat) ? Loc.Get("No government seat") : seat;
    }

    /// <summary>
    /// What a country calls the city its capital is: the city's name as the map letters it,
    /// unless the country's data gave the capital a name of its own (CapitalCore.OwnName - a
    /// mod's "capital_name": "Londinium" over London), which is then read the way a capital's
    /// name always was.
    /// </summary>
    public static string CapitalCityName(Nation nation, CityDefinition city) =>
        CapitalCityName(nation, city, null);

    public static string CapitalCityName(Nation nation, CityDefinition city, Campaign campaign) =>
        CapitalCore.OwnName(nation) is { } own ? CapitalByName(own) : CityCatalog.DisplayName(campaign, city) ?? "";

    /// <summary>
    /// A capital that is not one of the map's cities, in the reader's language: its own row
    /// ("capital.&lt;name&gt;"), else a city of that name, whose translation the map already reads,
    /// else the name as a key. The capital of Guernsey stood on the Russian map as "Saint Peter
    /// Port".
    /// </summary>
    private static string CapitalByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        if (Loc.Has("capital." + name)) return Loc.Get("capital." + name);
        var cities = CityCatalog.All;
        if (!ReferenceEquals(cities, _citiesFrom) || _citiesByName is null)
        {
            // The first written of a name: the cities go from the most to the least prominent.
            var byName = new Dictionary<string, CityDefinition>(StringComparer.OrdinalIgnoreCase);
            foreach (var city in cities) byName.TryAdd(city.Name, city);
            _citiesByName = byName;
            _citiesFrom = cities;
        }
        // The city's translation when it has one; otherwise the name itself as a key, which is
        // how the capitals' own table (41_capitals) translates the rest.
        return _citiesByName.TryGetValue(name, out var found) && Loc.Has($"city.{found.Id}.name")
            ? found.DisplayName
            : Loc.Get(name);
    }

    public static string CapitalTitle(Campaign campaign, Nation nation) =>
        campaign is not null && !CapitalCore.HasSeat(campaign, nation) ? "Government seat" :
        nation?.GovernmentSeatProvinceId > 0 ? "Temporary government seat" : "Capital";

    /// <summary>Optional localized short identity for narrow HUD columns. A formed
    /// state's identity wins over its founder; full names remain in dossiers/tooltips.</summary>
    public static string Compact(Nation nation)
    {
        if (nation is null) return "";
        // A tag's generic abbreviation may refer to a different historical state.
        if (ScenarioHistory.IdentityFolder is "1619" or "1854" || !string.IsNullOrWhiteSpace(nation.CustomName) ||
            !string.IsNullOrEmpty(nation.FoundNameKind)) return nation.DisplayName;
        if (StateEvolution.Current(nation) is not null) return nation.DisplayName;
        var identity = Identity(nation);
        return Loc.GetOr(identity + ".short_name", nation.DisplayName);
    }
}

public sealed partial class Nation
{
    /// <summary>The government and ideology the country had when first seen (CountryNames.Form).</summary>
    public string StartGovernment = "";
    public string StartIdeology = "";
    /// <summary>Optional player or restoration custom name override.</summary>
    public string CustomName = "";
    // Old files have no provenance bit. Only explicit player edits set it.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExplicitCampaignName;
    /// <summary>Optional arbitrary flag sprite override (e.g. flag_rus_communism).</summary>
    public string CustomFlag = "";
    /// <summary>One campaign-local flag design in the ordinary flag_designs envelope.</summary>
    public string CustomFlagDesignJson = "";
    /// <summary>First original map colour while an explicit campaign override is active.</summary>
    public string MapColorBeforeOverride = "";
}

public sealed class SetNationalCosmeticsCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetNationId { get; init; } = -1;
    public string CustomName { get; init; } = "";
    public string CustomFlag { get; init; } = "";
    /// <summary>Null keeps the campaign design; empty clears it.</summary>
    public string CustomFlagDesignJson { get; init; }
    /// <summary>Null keeps the map colour; empty restores the first original colour.</summary>
    public string MapColor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        Refusal = "";
        var issuer = campaign?.NationById(IssuerId);
        var target = TargetNationId >= 0 ? campaign?.NationById(TargetNationId) : issuer;
        if (!CampaignCosmetics.CanEdit(campaign, issuer, target))
        { Refusal = "Choose your own country or one of your direct subjects."; return; }
        var name = (CustomName ?? "").Trim();
        var sprite = (CustomFlag ?? "").Trim();
        if (!CampaignCosmetics.IsPrintableName(CustomName ?? ""))
        { Refusal = "Country names must contain at most 96 printable characters."; return; }
        if (sprite.Length > 0 && !CampaignCosmetics.IsSafeSpriteId(sprite))
        { Refusal = "Choose a flag sprite ID, not a file path."; return; }
        var document = target.CustomFlagDesignJson ?? "";
        if (CustomFlagDesignJson is not null && !CampaignCosmetics.TryNormaliseFlagDesign(
                CustomFlagDesignJson, target.Id, out document, out var designRefusal))
        { Refusal = designRefusal; return; }
        var colour = target.Color;
        var backup = target.MapColorBeforeOverride ?? "";
        if (MapColor is not null)
        {
            if (MapColor.Length == 0)
            {
                if (backup.Length > 0)
                {
                    if (FlagDesign.Normalise(backup) is null)
                    { Refusal = "The original map colour is invalid and cannot be restored."; return; }
                    colour = backup;
                    backup = "";
                }
            }
            else
            {
                colour = FlagDesign.Normalise(MapColor);
                if (colour is null)
                { Refusal = "Map colours must be written as #rgb or #rrggbb."; return; }
                if (backup.Length == 0)
                {
                    if (FlagDesign.Normalise(target.Color) is null)
                    { Refusal = "The current map colour is invalid and cannot be backed up."; return; }
                    backup = target.Color;
                }
            }
        }
        // Validate the whole package before the first write: a bad colour must not
        // leave the name or flag half-applied. Legacy name/sprite defaults stay resets.
        if (target.CustomName == name && target.CustomFlag == sprite && target.CustomFlagDesignJson == document &&
            target.Color == colour && target.MapColorBeforeOverride == backup) return;
        if (target.CustomName != name) target.ExplicitCampaignName = name.Length != 0;
        target.CustomName = name;
        target.CustomFlag = sprite;
        target.CustomFlagDesignJson = document;
        target.Color = colour;
        target.MapColorBeforeOverride = backup;
        campaign.MarkStrategicChange();
        campaign.MarkMapChanged();
    }
}
