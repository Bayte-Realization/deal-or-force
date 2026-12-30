// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

// The dynasty may be part of a country's usual name. Only a dated, authored
// alternative permits dropping it. Never feed that spelling into saved names.
internal static class FormerCrownTitles
{
    private readonly record struct Roster(string Id, string Year)
    {
        public string Original => Loc.TextIn(Loc.DefaultLanguage, Id + ".name");
        public string Dated => Loc.TextIn(Loc.DefaultLanguage, Id + ".name." + Year);
        public string Land => Loc.RawText(Id + ".after_crown.name." + Year);

        public bool AppliesTo(Nation n) =>
            !string.IsNullOrEmpty(Original) && (n.Name == n.Tag || Recognizes(n.Name));

        public string Override(string suffix) =>
            Loc.TryCountryNameOverride(Id + suffix, out var value) ? value : null;

        public bool Renamed => Loc.TryCountryNameOverride(Id + ".name", out _) ||
            Loc.TryCountryNameOverride(Id + ".name." + Year, out _);

        public bool Recognizes(string text)
        {
            if (string.IsNullOrEmpty(text) || text == Original) return true;
            if (text == Dated) return true;
            using var stored = new Loc.StoredNameScope();
            return NationNaming.StoredForm(text, Original) is not null;
        }

        public string Title(string form, string land)
        {
            if (string.IsNullOrEmpty(form)) return null;
            var role = form[(form.LastIndexOf('.') + 1)..];
            var key = Id + ".after_crown." + role + ".name." + Year;
            if (Loc.RawText(key) is { } exact) return exact;
            return Loc.Has(form) ? Loc.Format(form, land) : null;
        }
    }

    internal static string Display(Nation n, EvolutionRule rule)
    {
        if (Loc.StoringName || rule is { NameKey.Length: > 0 }) return null;
        var tag = Source(n);
        if (string.IsNullOrEmpty(tag) || CountryNames.Variants.ContainsKey(tag)) return null;
        var roster = new Roster("country." + tag, ScenarioHistory.IdentityFolder);
        if (roster.Land is not { Length: > 0 } land || roster.Renamed) return null;
        if (!CountryAtlasNames.Eligible(n)) return null;
        return Caption(n, rule, roster, land);
    }

    private static string Source(Nation n)
    {
        if (n is null or { ExplicitCampaignName: true } or { FormedNationId.Length: > 0 }) return null;
        if (n.FoundNameKind == "tag") return n.FoundNameId;
        if (HasCustomIdentity(n) || !LeftCrown(n)) return null;
        return n.Tag;
    }

    private static bool HasCustomIdentity(Nation n) =>
        !string.IsNullOrEmpty(n.FoundNameKind) || !string.IsNullOrWhiteSpace(n.CustomName);

    private static bool LeftCrown(Nation n) =>
        !Monarchy(n.Government) && (string.IsNullOrEmpty(n.StartGovernment) || Monarchy(n.StartGovernment));

    private static bool Monarchy(string government) => StateEvolution.SameRegime(government, "absolute_monarchy");

    private static string Caption(Nation n, EvolutionRule rule, Roster roster, string land)
    {
        if (!roster.AppliesTo(n)) return null;
        if (n.FoundNameKind == "tag") return roster.Title(Inherited(n, roster), land);
        return Style(rule, roster) ?? Authored(n, roster) ?? roster.Title(Constitution(n), land);
    }

    private static string Style(EvolutionRule rule, Roster roster)
    {
        if (rule is null) return null;
        var key = roster.Id + ".style." + rule.Style + ".name";
        return Loc.RawText(key + "." + roster.Year) ?? Loc.RawText(key);
    }

    private static string Authored(Nation n, Roster roster)
    {
        var gov = ".government." + n.Government;
        var ideology = ".ideology." + n.Ideology + ".name";
        var custom = roster.Override(gov + ideology) ?? roster.Override(gov + ".name") ?? roster.Override(ideology);
        if (custom != null) return custom;
        // The modern roster already names its council and people's republic.
        if (roster.Dated is not null) return null;
        if (n.Government == "military_junta") return Loc.RawText(roster.Id + gov + ".name");
        return n.Ideology == "communism" ? Loc.RawText(roster.Id + ideology) : null;
    }

    private static string Constitution(Nation n)
    {
        var form = CountryNames.Form(n);
        if (form.Length > 0) return form;
        return n.Government switch
        {
            "parliamentary_republic" or "presidential_republic" or "direct_democracy" or "one_party_state" => "name.form.republic",
            "military_junta" => "name.found.junta",
            "provisional_government" => "name.form.provisional",
            "federation" or "technocracy" or "theocracy" => FoundingStyle(n),
            _ => null
        };
    }

    private static string Inherited(Nation n, Roster roster)
    {
        if (!roster.Recognizes(n.FoundNameBase)) return null;
        var key = SavedForm(n, roster);
        return key is "name.found.kingdom" or "name.found.emirate" or "name.found.sultanate" or "name.found.khanate"
            ? null : key;
    }

    private static string SavedForm(Nation n, Roster roster)
    {
        using var stored = new Loc.StoredNameScope();
        if (!string.IsNullOrWhiteSpace(n.CustomName))
            return CountryNames.HasTakeoverRecipe(n) ? NationNaming.StoredForm(n.CustomName, roster.Original) : null;
        if (!string.IsNullOrWhiteSpace(n.FoundNameForm)) return "name.found." + n.FoundNameForm;
        return NationNaming.StoredForm(n.Name ?? "", roster.Original) ?? FoundingStyle(n);
    }

    private static string FoundingStyle(Nation n) =>
        "name.found." + NationNaming.FormFor(n.Government, n.Ideology, n.DeclaredReligion, n.DeclaredCulture);

    internal static bool BeforeChange(Nation n, int day)
    {
        return day < ChangeDay(n) && Display(n, StateEvolution.Current(n)) is not null;
    }

    private static int ChangeDay(Nation n) => n.FoundNameKind == "tag" ? n.NameSettledDay :
        n.LastRevolutionDay >= 0 ? n.LastRevolutionDay : n.PoliticsChangedDay;
}
