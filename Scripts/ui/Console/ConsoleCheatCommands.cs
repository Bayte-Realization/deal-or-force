using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using static DealOrForce.ConsoleText;

namespace DealOrForce;

/// <summary>
/// Console commands that change the world directly, for any country: the figures, the map, wars,
/// treaties and armies. Every one is marked a cheat on the table, so a network game refuses it
/// before it runs; each runs under the world's write gate, on a step boundary, so the simulation
/// thread never sees half of it. None draws a random number: the same command on the same world
/// leaves the same world.
/// </summary>
internal static class ConsoleCheatCommands
{
    public static void Register(ConsoleWorld world, ConsoleCommandTable table)
    {
        RegisterConsoleCommand add = table.Add;

        add("set", "COUNTRY", "set TAG FIELD VALUE",
            "Set one figure of any country: treasury or debt in billions, stability, warsupport, literacy or liberty as a share (75 or 0.75), manpower, notoriety, or inflation in percent. With only a country named, its current figures.",
            a => Set(world, a), "setcountry");
        add("setregion", "PEOPLE", "setregion REGION FIELD VALUE",
            "Set a region's stability, radicalism or literacy, as a share (75 or 0.75). Radicalism is set for every group of its people too.",
            a => SetRegion(world, a), "setstate");
        add("cede", "WAR", "cede REGION TAG",
            "Hand a whole region to a country for good: ownership, not only control. Example: cede Alsace DEU.",
            a => Cede(world, a), "give");
        add("control", "WAR", "control REGION|#PROVINCE [TAG]",
            "Put a region or one province under a country's control, as an occupation would, without changing who owns it. Your country unless one is named.",
            a => Control(world, a), "occupyfor");
        add("makesubject", "DIPLOMACY", "makesubject SUBJECT OVERLORD [KIND]",
            "Make any country answer to any other. A subject of somebody else is released first. The kinds come from common/subjects.",
            a => MakeSubject(world, a), "vassal");
        add("forcewar", "WAR", "forcewar ATTACKER DEFENDER",
            "Make one country declare war on another. A truce or a non-aggression pact between them is lifted first; anything else that forbids the war is reported.",
            a => ForceWar(world, a), "startwar");
        add("settle", "WAR", "settle WAR [white|statusquo|ceasefire] · settle WAR capitulate TAG",
            "End any war now, whatever its age, on the terms named: a white peace unless told otherwise. WAR is #ID, a country, or two countries. With capitulate, the country named gives up.",
            a => Settle(world, a), "forcepeace");
        add("truce", "DIPLOMACY", "truce TAG TAG [DAYS|off]",
            "Start a truce between two countries at peace, four years unless a number of days is given, or lift one with off.",
            a => Truce(world, a));
        add("treaty", "DIPLOMACY", "treaty TAG TAG alliance|pact|trade|guarantee|embargo [off]",
            "Sign or tear up a treaty between any two countries. Guarantee and embargo run from the first country to the second.",
            a => Treaty(world, a), "forcetreaty");
        add("raise", "ARMIES", "raise TAG [N] [REGION] [TEMPLATE]",
            "Raise N divisions for any country, fully formed, in a region it holds - its capital unless one is named. One to fifty; line infantry unless a template is named.",
            a => Raise(world, a), "spawnfor");

        table.MarkCheat(ConsoleCheat.Always,
            "set", "setregion", "cede", "control", "makesubject", "forcewar", "settle", "truce", "treaty", "raise");
    }

    // ---------------------------------------------------------------- COUNTRY

    private static readonly string[] Fields =
        { "treasury", "debt", "stability", "warsupport", "literacy", "liberty", "manpower", "notoriety", "inflation" };

    private static string Set(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length == 0) return L("Usage: set FRA stability 80. Fields: {0}.", string.Join(", ", Fields));
        if (words.Length == 1)
            return world.Read(campaign =>
            {
                var nation = ConsoleWorld.NationNamed(campaign, words[0]);
                if (nation is null) return ConsoleInspectCommands.NoCountry(words[0]);
                return Escape(L("{0} ({1}): treasury {2} · debt {3} · stability {4} · war support {5} · literacy {6} · manpower {7} · notoriety {8} · inflation {9}{10}",
                    nation.Name, nation.Tag, Fmt.Money(nation.Treasury), Fmt.Money(nation.PublicDebt), nation.Stability.ToString("P0"),
                    nation.WarSupport.ToString("P0"), nation.Literacy.ToString("P0"), nation.ManpowerReserve.ToString("N0"),
                    nation.Notoriety.ToString("0"), nation.Inflation.ToString("P1"),
                    nation.IsSubject ? " · " + L("liberty {0}", nation.LibertyDesire.ToString("P0")) : ""));
            });
        if (words.Length != 3) return L("Usage: set FRA stability 80. Fields: {0}.", string.Join(", ", Fields));

        var field = words[1].ToLowerInvariant() switch
        {
            "money" or "cash" => "treasury",
            "ws" or "war_support" => "warsupport",
            "liberty_desire" or "independence" => "liberty",
            var typed => Fields.FirstOrDefault(name => name.StartsWith(typed, StringComparison.Ordinal))
        };
        if (field is null) return L("No field '{0}'. Fields: {1}.", Escape(words[1]), string.Join(", ", Fields));
        if (!TryFloat(words[2].TrimEnd('%'), out var number) || !float.IsFinite(number))
            return L("'{0}' is not a number.", Escape(words[2]));
        TryShare(words[2], out var share);

        return world.Write(campaign =>
        {
            var nation = ConsoleWorld.NationNamed(campaign, words[0]);
            if (nation is null) return ConsoleInspectCommands.NoCountry(words[0]);
            string shown;
            switch (field)
            {
                case "treasury": nation.Treasury = number; shown = Fmt.Money(nation.Treasury); break;
                case "debt": nation.PublicDebt = MathF.Max(0f, number); shown = Fmt.Money(nation.PublicDebt); break;
                case "stability": nation.Stability = share; shown = share.ToString("P0"); break;
                case "warsupport": nation.WarSupport = share; shown = share.ToString("P0"); break;
                case "literacy":
                    nation.Literacy = share;
                    foreach (var state in campaign.StatesOf(nation)) state.Literacy = share;
                    shown = share.ToString("P0");
                    break;
                case "liberty":
                    if (!nation.IsSubject) return L("{0} answers to nobody, so it has no liberty desire.", nation.Tag);
                    nation.LibertyDesire = share;
                    shown = share.ToString("P0");
                    break;
                case "manpower": nation.ManpowerReserve = MathF.Max(0f, number); shown = nation.ManpowerReserve.ToString("N0"); break;
                case "notoriety": nation.Notoriety = MathF.Max(0f, number); shown = nation.Notoriety.ToString("0"); break;
                default: nation.Inflation = number / 100f; shown = nation.Inflation.ToString("P1"); break;
            }
            campaign.MarkStrategicChange();
            return L("{0}: {1} is now {2}.", nation.Tag, field, shown);
        });
    }

    private static readonly string[] RegionFields = { "stability", "radicalism", "literacy" };

    private static string SetRegion(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 3) return L("Usage: setregion Bavaria radicalism 60. Fields: {0}.", string.Join(", ", RegionFields));
        var field = RegionFields.FirstOrDefault(name => name.StartsWith(words[^2].ToLowerInvariant(), StringComparison.Ordinal));
        if (field is null) return L("No field '{0}'. Fields: {1}.", Escape(words[^2]), string.Join(", ", RegionFields));
        if (!TryShare(words[^1], out var share)) return L("'{0}' is not a number.", Escape(words[^1]));
        var name = string.Join(' ', words[..^2]);

        return world.Write(campaign =>
        {
            var state = ConsoleWorld.RegionNamed(campaign, name);
            if (state is null) return L("No region called '{0}'.", Escape(name));
            switch (field)
            {
                case "stability": state.Stability = share; break;
                case "radicalism":
                    state.Radicalism = share;
                    foreach (var group in state.PopulationGroups) group.Radicalism = share;
                    break;
                default: state.Literacy = share; break;
            }
            campaign.MarkStrategicChange();
            return Escape(L("{0}: {1} is now {2}.", state.DisplayName, field, share.ToString("P0")));
        });
    }

    // ---------------------------------------------------------------- MAP

    private static string Cede(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 2) return L("Usage: cede Alsace DEU - the region, then the country that gets it.");
        return world.Write(campaign =>
        {
            var (name, nation) = ConsoleWorld.SplitTrailingNation(campaign, words);
            if (nation is null) return L("The last word has to be a country's tag: '{0}' is not one.", Escape(words[^1]));
            var state = ConsoleWorld.RegionNamed(campaign, name);
            if (state is null) return L("No region called '{0}'.", Escape(name));
            if (state.NationMapIndex == nation.MapIndex) return Escape(L("{0} already belongs to {1}.", state.DisplayName, nation.Tag));
            var provinces = ConsoleWorld.ProvincesOf(campaign, state);
            if (provinces.Count == 0) return Escape(L("{0} has no land to hand over.", state.DisplayName));
            var former = campaign.NationByMapIndex(state.NationMapIndex);
            var regionName = state.DisplayName;
            StatePartition.Annex(campaign, provinces, nation, asConquest: false);
            campaign.MarkMapChanged();
            campaign.MarkStrategicChange();
            return Escape(L("{0} now belongs to {1}: {2} province(s), taken from {3}.", regionName, nation.Tag,
                provinces.Count.ToString("N0"), former?.Tag ?? "-"));
        });
    }

    private static string Control(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length == 0) return L("Usage: control Alsace DEU · control #1234 - your country unless a tag ends the line.");
        return world.Write(campaign =>
        {
            if (campaign.ProvinceMap is null || campaign.ProvinceController is null) return L("This world has no map.");
            var (target, nation) = ConsoleWorld.SplitTrailingNation(campaign, words);
            nation ??= campaign.Player;
            if (nation is null) return L("Name the country that takes control.");
            List<int> provinces;
            string place;
            if (ConsoleWorld.TryProvince(campaign, target, out var province) && (target.StartsWith('#') || target.All(char.IsDigit)))
            {
                provinces = new List<int> { province };
                place = L("province #{0}", province.ToString("N0"));
            }
            else
            {
                var state = ConsoleWorld.RegionNamed(campaign, target);
                if (state is null) return L("No region called '{0}'.", Escape(target));
                provinces = ConsoleWorld.ProvincesOf(campaign, state);
                place = state.DisplayName;
            }
            var changed = provinces.Count(id => campaign.SetProvinceController(id, (ushort)nation.MapIndex));
            if (changed == 0) return Escape(L("{0} already holds {1}.", nation.Tag, place));
            campaign.MarkMapChanged();
            campaign.MarkStrategicChange();
            return Escape(L("{0} now holds {1}: {2} province(s) changed hands.", nation.Tag, place, changed.ToString("N0")));
        });
    }

    // ---------------------------------------------------------------- DIPLOMACY

    private static string MakeSubject(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 2)
            return L("Usage: makesubject LUX FRA [KIND]. Kinds: {0}.", string.Join(", ", SubjectCatalog.All.Select(kind => kind.Id)));
        var kindId = words.Length > 2 ? words[2] : "puppet";
        if (!SubjectCatalog.Knows(kindId))
            return L("No subject kind '{0}'. Kinds: {1}.", Escape(kindId), string.Join(", ", SubjectCatalog.All.Select(kind => kind.Id)));
        return world.Write(campaign =>
        {
            var subject = ConsoleWorld.NationNamed(campaign, words[0]);
            if (subject is null) return ConsoleInspectCommands.NoCountry(words[0]);
            var overlord = ConsoleWorld.NationNamed(campaign, words[1]);
            if (overlord is null) return ConsoleInspectCommands.NoCountry(words[1]);
            if (subject.Id == overlord.Id) return L("A country cannot answer to itself.");
            var released = "";
            if (subject.IsSubject && subject.OverlordId != overlord.Id)
            {
                released = " " + L("It no longer answers to {0}.", campaign.NationById(subject.OverlordId)?.Tag ?? "?");
                SubjectSystem.Release(campaign, subject);
            }
            if (!SubjectSystem.Subjugate(campaign, overlord, subject, kindId, out var refusal))
                return L("Refused: {0}", Escape(refusal)) + released;
            return L("{0} answers to {1} as a {2}.", subject.Tag, overlord.Tag, SubjectCatalog.Of(kindId)?.Name ?? kindId) + released;
        });
    }

    private static string Truce(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 2) return L("Usage: truce FRA DEU [DAYS|off]");
        var off = words.Length > 2 && words[2].Equals("off", StringComparison.OrdinalIgnoreCase);
        var days = PeaceConference.StandardTruceDays;
        if (words.Length > 2 && !off && (!int.TryParse(words[2], out days) || days is < 1 or > 36500))
            return L("Usage: truce FRA DEU [DAYS|off]");
        return world.Write(campaign =>
        {
            if (!Pair(campaign, words, out var first, out var second, out var problem)) return problem;
            var relation = CampaignDiplomacy.Get(campaign, first.Id, second.Id);
            if (off)
            {
                if (relation.TruceUntil <= campaign.ElapsedDays) return L("{0} and {1} have no truce to lift.", first.Tag, second.Tag);
                relation.TruceUntil = 0;
                if (relation.Stance == DiplomaticStance.Truce) relation.Stance = DiplomaticStance.Neutral;
                campaign.MarkStrategicChange();
                return L("The truce between {0} and {1} is lifted.", first.Tag, second.Tag);
            }
            if (CampaignDiplomacy.AtWar(campaign, first.Id, second.Id))
                return L("{0} and {1} are at war: `settle` ends it, and a peace brings its own truce.", first.Tag, second.Tag);
            relation.TruceUntil = campaign.ElapsedDays + days;
            if (relation.Stance is DiplomaticStance.Neutral or DiplomaticStance.Rival or DiplomaticStance.Friendly)
                relation.Stance = DiplomaticStance.Truce;
            relation.LastActionDay = campaign.ElapsedDays;
            campaign.MarkStrategicChange();
            return L("{0} and {1} are in truce for {2} day(s), until day {3}.", first.Tag, second.Tag, days.ToString("N0"),
                relation.TruceUntil.ToString("N0"));
        });
    }

    private static readonly string[] TreatyKinds = { "alliance", "pact", "trade", "guarantee", "embargo" };

    private static string Treaty(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 3) return L("Usage: treaty FRA DEU alliance|pact|trade|guarantee|embargo [off]");
        var kind = TreatyKinds.FirstOrDefault(name => name.StartsWith(words[2].ToLowerInvariant(), StringComparison.Ordinal));
        if (kind is null) return L("No treaty '{0}'. Treaties: {1}.", Escape(words[2]), string.Join(", ", TreatyKinds));
        var on = words.Length < 4 || !words[3].Equals("off", StringComparison.OrdinalIgnoreCase);
        return world.Write(campaign =>
        {
            if (!Pair(campaign, words, out var first, out var second, out var problem)) return problem;
            var relation = CampaignDiplomacy.Get(campaign, first.Id, second.Id);
            if (on && kind is "alliance" or "pact" && CampaignDiplomacy.AtWar(campaign, first.Id, second.Id))
                return L("{0} and {1} are at war with each other: `settle` ends it first.", first.Tag, second.Tag);
            switch (kind)
            {
                case "alliance" when on:
                    if (relation.Stance == DiplomaticStance.Allied) return L("{0} and {1} are allied already.", first.Tag, second.Tag);
                    relation.TruceUntil = Math.Min(relation.TruceUntil, campaign.ElapsedDays);
                    AllianceSystem.Sign(campaign, relation, first, second);
                    break;
                case "alliance":
                    if (!AllianceSystem.Break(campaign, first, second, out var refusal)) return L("Refused: {0}", Escape(refusal));
                    break;
                // Pacts and trade agreements go through AgreementSystem, the one writer of the trade
                // flag and its terms: a trade agreement without terms would be dropped by the daily sweep.
                case "pact" when on: AgreementSystem.Sign(campaign, relation, AgreementKind.NonAggressionPact); break;
                case "pact": relation.NonAggressionPact = false; break;
                case "trade" when on: AgreementSystem.Sign(campaign, relation, AgreementKind.TradeAgreement); break;
                case "trade": AgreementSystem.End(campaign, relation, AgreementSystem.TradeEnd.Cancelled); break;
                case "guarantee":
                    if (relation.A == first.Id) relation.GuaranteeByA = on; else relation.GuaranteeByB = on;
                    break;
                default:
                    if (relation.A == first.Id) relation.EmbargoByA = on; else relation.EmbargoByB = on;
                    break;
            }
            relation.LastActionDay = campaign.ElapsedDays;
            campaign.MarkStrategicChange();
            return on
                ? L("{0} and {1}: {2} signed.", first.Tag, second.Tag, kind)
                : L("{0} and {1}: {2} torn up.", first.Tag, second.Tag, kind);
        });
    }

    private static bool Pair(Campaign campaign, string[] words, out Nation first, out Nation second, out string problem)
    {
        problem = "";
        first = ConsoleWorld.NationNamed(campaign, words[0]);
        second = ConsoleWorld.NationNamed(campaign, words[1]);
        if (first is null) problem = ConsoleInspectCommands.NoCountry(words[0]);
        else if (second is null) problem = ConsoleInspectCommands.NoCountry(words[1]);
        else if (first.Id == second.Id) problem = L("Name two different countries.");
        return problem.Length == 0;
    }

    // ---------------------------------------------------------------- WAR

    private static string ForceWar(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length < 2) return L("Usage: forcewar POL RUS - the attacker first.");
        return world.Write(campaign =>
        {
            if (!Pair(campaign, words, out var attacker, out var defender, out var problem)) return problem;
            var relation = CampaignDiplomacy.Get(campaign, attacker.Id, defender.Id);
            var (truce, stance, pact) = (relation.TruceUntil, relation.Stance, relation.NonAggressionPact);
            if (relation.TruceUntil > campaign.ElapsedDays)
            {
                relation.TruceUntil = 0;
                if (relation.Stance == DiplomaticStance.Truce) relation.Stance = DiplomaticStance.Neutral;
            }
            relation.NonAggressionPact = false;
            if (!CampaignDiplomacy.CanDeclareWar(campaign, attacker.Id, defender.Id, out var reason))
            {
                (relation.TruceUntil, relation.Stance, relation.NonAggressionPact) = (truce, stance, pact);
                return L("Refused: {0}", Escape(reason));
            }
            var war = CampaignDiplomacy.DeclareWar(campaign, attacker.Id, defender.Id);
            if (war is null)
            {
                (relation.TruceUntil, relation.Stance, relation.NonAggressionPact) = (truce, stance, pact);
                return L("The declaration was refused.");
            }
            return Escape(L("War #{0}: {1}. `war #{0}` follows it.", war.Id, war.Name));
        });
    }

    private static readonly (string Word, PeaceTerms Terms)[] SettleTerms =
    {
        ("white", PeaceTerms.WhitePeace), ("statusquo", PeaceTerms.StatusQuo),
        ("ceasefire", PeaceTerms.Ceasefire), ("capitulate", PeaceTerms.Capitulate)
    };

    private static string Settle(ConsoleWorld world, string argument)
    {
        var words = Words(argument).ToList();
        if (words.Count == 0) return L("Usage: settle #3 · settle RUS UKR statusquo · settle #3 capitulate RUS");
        var terms = PeaceTerms.WhitePeace;
        string loserTag = null;
        for (var index = 0; index < words.Count; index++)
        {
            var found = SettleTerms.FirstOrDefault(pair => pair.Word.Equals(words[index], StringComparison.OrdinalIgnoreCase) ||
                                                           words[index].Equals("status_quo", StringComparison.OrdinalIgnoreCase) && pair.Word == "statusquo");
            if (found.Word is null) continue;
            terms = found.Terms;
            if (terms == PeaceTerms.Capitulate && index + 1 < words.Count)
            {
                loserTag = words[index + 1];
                words.RemoveAt(index + 1);
            }
            words.RemoveAt(index);
            break;
        }
        return world.Write(campaign =>
        {
            var war = ConsoleInspectCommands.FindWar(world, campaign, words.ToArray(), runningOnly: true, out var problem);
            if (war is null) return problem;
            if (war.Ended) return L("War #{0} is over already.", war.Id);
            var proposer = war.AttackerId;
            if (terms == PeaceTerms.Capitulate)
            {
                var loser = loserTag is null ? campaign.NationById(war.DefenderId) : ConsoleWorld.NationNamed(campaign, loserTag);
                if (loser is null) return ConsoleInspectCommands.NoCountry(loserTag);
                if (!war.Involves(loser.Id)) return L("{0} is not fighting in war #{1}.", loser.Tag, war.Id);
                proposer = loser.Id;
            }

            // The minimum age a peace term asks for is a rule for players; the console ends a war
            // now. The war is made old enough for the term, and its own start is put back after.
            var started = war.StartedDay;
            var minimum = PeaceTermCatalog.Of(terms).MinimumDays;
            if (minimum > 0 && campaign.ElapsedDays - started < minimum) war.StartedDay = campaign.ElapsedDays - minimum;
            try { PeaceNegotiation.Resolve(campaign, war, proposer, terms, requireAcceptance: false); }
            finally { war.StartedDay = started; }
            if (!war.Ended) return L("Refused: {0}", Escape(war.LastNegotiation));
            campaign.MarkStrategicChange();
            return Escape(L("War #{0} {1} is over: {2}", war.Id, war.Name, Loc.Get(war.PeaceSummary)));
        });
    }

    // ---------------------------------------------------------------- ARMIES

    private static string Raise(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        if (words.Length == 0)
            return L("Usage: raise FRA 3 [Alsace] [TEMPLATE]. Templates: {0}.", string.Join(", ", UnitTypeCatalog.All.Select(unit => unit.Id)));
        var count = 1;
        UnitTypeDefinition template = null;
        var regionWords = new List<string>();
        foreach (var word in words.Skip(1))
        {
            if (int.TryParse(word, out var parsed)) count = parsed;
            else if (UnitTypeCatalog.All.FirstOrDefault(unit => unit.Id.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } unit) template = unit;
            else regionWords.Add(word);
        }
        if (count is < 1 or > 50) return L("Between 1 and 50 divisions at a time.");
        template ??= UnitTypeCatalog.All.FirstOrDefault(unit => unit.Id == "line_infantry") ?? UnitTypeCatalog.All.FirstOrDefault();
        if (template is null) return L("No division templates are loaded.");

        return world.Write(campaign =>
        {
            if (campaign.ProvinceMap is null) return L("This world has no map.");
            var nation = ConsoleWorld.NationNamed(campaign, words[0]);
            if (nation is null) return ConsoleInspectCommands.NoCountry(words[0]);
            var state = regionWords.Count == 0
                ? campaign.StateByMapIndex(nation.CapitalStateMapIndex)
                : ConsoleWorld.RegionNamed(campaign, string.Join(' ', regionWords));
            if (state is null) return L("No region called '{0}'.", Escape(string.Join(' ', regionWords)));
            var province = RecruitmentSystem.DeploymentProvince(campaign, nation.Id, state.MapIndex);
            if (province <= 0) return Escape(L("{0} holds no province in {1} to put them in.", nation.Tag, state.DisplayName));

            var position = campaign.ProvinceMap.CenterOf(province);
            var nextId = campaign.Armies.Count == 0 ? 1 : campaign.Armies.Max(army => army.Id) + 1;
            var serial = campaign.Armies.Count(army => army.NationId == nation.Id) + 1;
            for (var index = 0; index < count; index++)
                campaign.Armies.Add(new Army
                {
                    Id = nextId + index,
                    NationId = nation.Id,
                    StateMapIndex = state.MapIndex,
                    ProvinceId = province,
                    Name = $"{serial + index}. {nation.Tag} Division",
                    TemplateId = template.Id,
                    Divisions = 1,
                    Personnel = template.RecruitmentPersonnel,
                    MaxPersonnel = template.RecruitmentPersonnel,
                    Organisation = 1f,
                    Strength = 1f,
                    Equipment = 1f,
                    Experience = 0.10f,
                    Cohesion = 1f,
                    SupplyLevel = 1f,
                    OrderKind = ArmyOrder.Manual,
                    PlanActive = false,
                    Latitude = position.Latitude,
                    Longitude = position.Longitude
                });
            campaign.MarkStrategicChange();
            return Escape(L("{0} raised {1} {2} division(s) in {3}, province #{4}.", nation.Tag, count, template.Id,
                state.DisplayName, province.ToString("N0")));
        });
    }
}
