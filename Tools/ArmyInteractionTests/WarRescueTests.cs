using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

static class WarRescueTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL war rescue: " + label);
        Console.WriteLine("PASS war rescue: " + label);
    }

    // The full historical donor walk, using exactly the same intervention
    // assessment as the diplomatic screen. The first equal offer wins.
    static Nation Reference(Campaign c, Nation requester, StrategicWar war, bool nuclear, int[] charter)
    {
        Nation best = null;
        float score = float.NegativeInfinity;
        foreach (var donor in c.Nations)
        {
            if (donor.IsHuman || donor.Id == requester.Id || donor.Population <= 0 ||
                donor.Movement is not null || war.Involves(donor.Id)) continue;
            if (nuclear && !requester.AnswersTo(donor.Id) && !charter.Contains(donor.Id) &&
                CampaignDiplomacy.Peek(c, requester.Id, donor.Id)?.Stance != DiplomaticStance.Allied) continue;
            var assessment = WarInterventions.CanSubmit(c, requester.Id, donor.Id, war.Id);
            if (!assessment.Allowed || assessment.Willingness <= score) continue;
            score = assessment.Willingness;
            best = donor;
        }
        return best;
    }

    [TestSuite("--war-rescue-only", IncludeInDefaultRun = false)]
    public static void Run(ProvinceTopology map)
    {
        var old = (NativeWarRescue.Enabled, NativeKernelsLoader.SimulateUnavailableForTests);
        try
        {
            bool native = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAiDiplomacyPrecheck,
                "dof_war_rescue_candidates_v1", out _);
            Console.WriteLine($"WAR_RESCUE native={native}");
            NativeWarRescue.Enabled = true;
            if (native) OrderedRows();
            Mutations(map);
        }
        finally { (NativeWarRescue.Enabled, NativeKernelsLoader.SimulateUnavailableForTests) = old; }
    }

    static void Mutations(ProvinceTopology map)
    {
        var c = Campaign.CreateBootstrap(20260927);
        c.AttachProvinceTopology(map);
        c.Wars.Clear();
        c.InterventionCooldowns.Clear();
        c.InterventionRequests.Clear();
        c.Organizations.Clear();
        InternationalOrganizations.InvalidateDefencePartners();
        var a = c.NationByTag("POL");
        var enemy = c.NationByTag("FRA");
        var sponsor = c.NationByTag("DEU");
        var ally = c.NationByTag("BEL");
        foreach (var n in c.Nations) n.IsHuman = true;
        a.IsHuman = sponsor.IsHuman = ally.IsHuman = false;
        foreach (var donor in new[] { sponsor, ally })
        {
            donor.SubjectType = "";
            var toEnemy = CampaignDiplomacy.Get(c, donor.Id, enemy.Id);
            toEnemy.Stance = DiplomaticStance.Neutral;
            toEnemy.NonAggressionPact = false;
            toEnemy.TruceUntil = 0;
            var bond = CampaignDiplomacy.Get(c, donor.Id, a.Id);
            bond.Stance = DiplomaticStance.Allied;
        }
        var war = new StrategicWar { Id = 551, AttackerId = enemy.Id, DefenderId = a.Id, CivilConflict = true };
        c.Wars.Add(war);
        c.MarkWarsChanged();

        void Expect(string label, Nation winner, bool nuclear = false, int[] charter = null, StrategicWar proposed = null)
        {
            var tested = proposed ?? war;
            charter ??= Array.Empty<int>();
            var count = c.Relations.Count;
            var state = c.Random.State;
            var expected = Reference(c, a, tested, nuclear, charter);
            NativeWarRescue.Enabled = false;
            var managed = AiStatecraft.RescueDonor(c, a, tested, nuclear, charter);
            NativeWarRescue.Enabled = true;
            var batched = AiStatecraft.RescueDonor(c, a, tested, nuclear, charter);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            var absent = AiStatecraft.RescueDonor(c, a, tested, nuclear, charter);
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Check(expected == winner && expected == managed && expected == batched && expected == absent &&
                c.Relations.Count == count && c.Random.State == state && c.InterventionRequests.Count == 0,
                $"{label} (reference {expected?.Tag ?? "none"}, selected {batched?.Tag ?? "none"})");
        }

        a.SubjectType = "";
        Expect("a treaty alone cannot open a civil conflict", null);
        a.SubjectType = "puppet";
        a.OverlordId = sponsor.Id;
        Expect("the actual sovereign may be asked", sponsor);
        war.CivilConflict = false;
        war.Limited = true;
        Expect("a limited war obeys the same restriction", sponsor);
        a.OverlordId = ally.Id;
        Expect("a change of sovereign in the same hour is live", ally);
        war.DefenderAllies.Add(ally.Id);
        Expect("a charter partner already fighting is excluded", null, true, [ally.Id]);
        war.DefenderAllies.Remove(ally.Id);
        ally.IsHuman = true;
        Expect("a human donor is left to the inbox", null);
        ally.IsHuman = false;
        var population = ally.Population;
        ally.Population = 0;
        Expect("a country with no people sends no army", null);
        ally.Population = population;
        c.InterventionCooldowns.Add(new WarInterventionCooldown { RequesterId = a.Id, DonorId = ally.Id, ReadyOnDay = c.ElapsedDays + 1 });
        Expect("the final command still enforces the cooldown", null);
        c.InterventionCooldowns.Clear();
        var truce = CampaignDiplomacy.Get(c, ally.Id, enemy.Id);
        truce.TruceUntil = c.ElapsedDays + 30;
        Expect("a protector cannot break an active truce", null);
        truce.TruceUntil = 0;

        a.SubjectType = "";
        sponsor.IsHuman = true;
        ally.SubjectType = "puppet";
        ally.OverlordId = a.Id;
        var relation = CampaignDiplomacy.Get(c, ally.Id, a.Id);
        relation.Stance = DiplomaticStance.Neutral;
        relation.GuaranteeByA = relation.GuaranteeByB = true;
        Expect("a subject can be asked in a limited war", ally);
        Expect("a guarantee alone does not oblige a subject against a deterrent holder", null, true);
        Expect("a defence charter can oblige the same subject", ally, true, [ally.Id]);
        relation.Stance = DiplomaticStance.Allied;
        Expect("a live alliance can replace the charter", ally, true);
        ally.SubjectType = "";
        war.Limited = false;
        Expect("an unrestricted request uses the normal assessment", ally);
        Expect("an aliased id cannot impose another war's restriction", ally,
            proposed: new StrategicWar { Id = war.Id, AttackerId = enemy.Id, DefenderId = a.Id, CivilConflict = true });
    }

    static void OrderedRows()
    {
        var c = new Campaign(2054);
        for (int i = 0; i < 257; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = i + 1, Tag = $"R{i}", Population = 100_000 });
        var a = c.Nations[0];
        var war = new StrategicWar { Id = 72, DefenderId = 0, AttackerId = 1 };
        c.Wars.Add(war);
        var charter = new List<int>();
        var random = new Random(2054);
        for (var pass = 0; pass < 128; pass++)
        {
            var nuclear = pass % 3 != 0;
            var domestic = pass % 3 != 1;
            war.CivilConflict = domestic;
            war.AttackerAllies.Clear();
            war.DefenderAllies.Clear();
            charter.Clear();
            a.SubjectType = pass % 2 == 0 ? "puppet" : "";
            a.OverlordId = random.Next(2, c.Nations.Count);
            foreach (var donor in c.Nations.Skip(2))
            {
                donor.IsHuman = random.Next(7) == 0;
                donor.Population = random.Next(9) == 0 ? 0 : 1000;
                donor.Movement = random.Next(11) == 0 ? new MovementState() : null;
                donor.SubjectType = random.Next(4) == 0 ? "custom" : "";
                donor.OverlordId = a.Id;
                if (random.Next(9) == 0) war.AttackerAllies.Add(donor.Id);
                if (random.Next(9) == 0) war.DefenderAllies.Add(donor.Id);
                if (random.Next(6) == 0) charter.Add(donor.Id);
                CampaignDiplomacy.Get(c, a.Id, donor.Id).Stance =
                    random.Next(5) == 0 ? DiplomaticStance.Allied : DiplomaticStance.Neutral;
            }
            var expected = c.Nations.Where(d => d.Id != a.Id && !d.IsHuman && d.Population > 0 &&
                d.Movement is null && !war.Involves(d.Id) &&
                (!domestic || CampaignDiplomacy.MayJoinCivilWar(c, war, d, true)) &&
                (!nuclear || a.AnswersTo(d.Id) || charter.Contains(d.Id) ||
                    CampaignDiplomacy.Peek(c, a.Id, d.Id)?.Stance == DiplomaticStance.Allied))
                .Select(d => d.Id).ToArray();
            if (!NativeWarRescue.TryCandidates(c, a, war, domestic, nuclear, charter, out var rows) ||
                !rows.SequenceEqual(expected))
                throw new Exception($"FAIL war rescue ordered roster pass {pass}");
        }
        Check(true, "128 live roster changes preserve managed order including movement and coalition exclusions");
        c.Nations[40].Id = 5000;
        Check(!NativeWarRescue.TryCandidates(c, a, war, true, true, charter, out _),
            "a modded non-positional roster takes the reference path");
    }
}
