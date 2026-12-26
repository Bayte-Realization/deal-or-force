// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Choices = DealOrForce.Simulation.Kernels.NativeMovementDealings.Actions;
using Policy = DealOrForce.Simulation.Kernels.NativeMovementDealings.Policy;
using Proposal = DealOrForce.Simulation.Kernels.NativeMovementDealings.Proposal;
using Status = DealOrForce.Simulation.Kernels.NativeMovementDealings.Status;
using Target = DealOrForce.Simulation.Kernels.NativeMovementDealings.Target;

internal static class NativeMovementDealingsTests
{
    [TestSuite("--native-movement-dealings-only", Order = 3349, IncludeInDefaultRun = false,
        Description = "Cabinet action candidates, deterministic draws and first accepted movement order.")]
    public static void Run()
    {
        bool old = NativeKernelsLoader.EnableMovementPeople;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.EnableMovementPeople = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeMovementDealings.Available;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, "expected the cabinet planner");
            if (available) Masks();
            foreach (bool disabled in new[] { false, true })
            {
                NativeKernelsLoader.SimulateUnavailableForTests = disabled;
                if (disabled) Check(!NativeMovementDealings.Available, "stale export on disable");
                FirstAction(false);
                FirstAction(true);
                RecognitionGate(false);
                RecognitionGate(true);
                Rival(false, false, false);
                Rival(true, false, false);
                Rival(false, true, false);
                Rival(false, false, true);
            }
            Console.WriteLine($"PASS movement cabinets native={available}, ordered refusals and mod thresholds");
        }
        finally
        {
            NativeKernelsLoader.EnableMovementPeople = old;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception("Movement cabinet " + reason);
    }

    private static void Masks()
    {
        float[] opinions = { -100f, -40f, MathF.BitIncrement(-40f), -30f, -20f, MathF.BitIncrement(-20f),
            0f, MathF.BitDecrement(20f), 20f, 35f, 60f, 100f };
        var rows = new Target[4096];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = new Target
            {
                Id = unchecked(i * 1234567), Flags = i % 17 == 0 ? Status.Inactive : (Status)((i / 7 % 4) * 2),
                Opinion = opinions[i % opinions.Length], Legitimacy = i % 5 * .25f
            };
        var output = new Proposal[rows.Length];
        foreach (int seed in new[] { 0, 4, 7, int.MinValue, int.MaxValue })
        {
            var p = new Policy
            {
                Seed = seed, Country = 28, Day = 73049, Intelligence = seed == 7 ? 0 : 1,
                Treasury = seed == 0 ? 5f : 6f, AnnualSubsidy = 1.5f, TreasuryYears = 4f,
                Funded = seed == 4 ? 2 : 1, MaxFunded = 2,
                FundingChance = seed < 0 ? 1f : .06f, RecognitionChance = seed < 0 ? 1f : .02f,
                RecognitionOpinion = seed == 4 ? -40f : 30f
            };
            Compare(p, rows, output);
        }
        Check(NativeMovementDealings.Select(default, rows, output.AsSpan(1), 0) < 0, "short output");
        rows[^1].Opinion = float.NaN;
        rows[^1].Flags = Status.None;
        Check(NativeMovementDealings.Select(default, rows, output, 0) < 0, "malformed final row");
    }

    private static void Compare(Policy policy, Target[] rows, Proposal[] output)
    {
        int count = NativeMovementDealings.Select(policy, rows, output, 0);
        int next = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var wanted = MovementDealings.ManagedChoices(policy, rows[i]);
            if (wanted == Choices.None) continue;
            if (next >= count || output[next].Index != i || output[next].Choices != wanted)
                throw new Exception($"Cabinet mismatch seed={policy.Seed}, row={i}, expected {wanted}");
            next++;
        }
        Check(next == count, "extraneous proposals");
    }

    private static Campaign World()
    {
        var world = new Campaign(4, new Defines { EconomyTickDays = 7 });
        var country = world.AddNation(new Nation
        {
            Tag = "A01", Name = "Cabinet", MapIndex = 501, Population = 500_000,
            Gdp = 10f, Treasury = 10f, Government = "parliamentary_republic"
        });
        world.States.Add(new ScenarioState
        {
            Id = "seat", Name = "Seat", MapIndex = 3001, NationId = country.Tag,
            NationMapIndex = country.MapIndex, Population = country.Population
        });
        world.InvalidateStateIndex();
        for (int id = 1; id <= 64; id++)
        {
            var m = world.AddNation(new Nation
            {
                Tag = $"M{id}", Name = $"Movement {id}", MapIndex = 2000 + id,
                Movement = new MovementState { Id = $"test_{id}", Landless = true, Legitimacy = .5f }
            });
            m.Movement.DesignatedBy.Add(country.Id);
        }
        DomesticCrisesTests.Day(world, 28);
        return world;
    }

    private static void FirstAction(bool alreadyRecognised)
    {
        var c = World();
        foreach (int id in new[] { 31, 38, 42 })
        {
            Check(MovementRules.Roll(c.Seed, 0, c.ElapsedDays, id) < .02f, "fixture roll");
            c.Nations[id].Movement.DesignatedBy.Clear();
            CampaignDiplomacy.Get(c, 0, id).Opinion = 90f;
        }
        var first = c.Nations[31].Movement;
        first.RecognisedBy.Add(0);
        first.SponsoredBy[0] = .05f;
        var second = c.Nations[38].Movement;
        if (alreadyRecognised) second.RecognisedBy.Add(0);
        int revision = c.MovementRevision;
        uint rng = c.Random.State;
        using var pass = MovementDealings.AiStages(c).GetEnumerator();
        Check(pass.MoveNext() && !pass.MoveNext(), "one stage per cabinet");
        Check(c.MovementRevision == revision + 1 && c.Random.State == rng, "exactly one command and no RNG draws");
        Check(second.RecognisedBy.Contains(0) && second.SponsoredBy.ContainsKey(0) == alreadyRecognised,
            "earlier refusals preserve the next action");
        Check(!c.Nations[42].Movement.RecognisedBy.Contains(0), "later movement was acted on");
    }

    private static void RecognitionGate(bool hosted)
    {
        var c = World();
        c.Defines.MovementRecognitionOpinion = -40f;
        var state = c.Nations[31].Movement;
        state.DesignatedBy.Clear();
        state.HeadquartersStateMapIndex = hosted ? 3001 : 3002;
        CampaignDiplomacy.Get(c, 0, 31).Opinion = -25f;
        MovementDealings.Ai(c);
        Check(state.RecognisedBy.Contains(0) == hosted, "low mod threshold must still respect the host gate");
    }

    private static void Rival(bool laterAlly, bool atCap, bool intelligenceByHand)
    {
        var c = World();
        c.Defines.AiIncitementFundChance = 1f;
        c.Defines.AiIncitementRecogniseChance = 1f;
        c.Defines.AiIncitementMaxFunded = atCap ? 0 : 1;
        var cabinet = c.Nations[0];
        cabinet.IsHuman = true;
        Delegation.Set(cabinet, Delegation.Cabinet, true);
        Delegation.Set(cabinet, Delegation.Intelligence, !intelligenceByHand);
        var movement = c.Nations[31];
        var state = movement.Movement;
        state.DesignatedBy.Clear();
        state.Exile = true;
        foreach (int id in new[] { 5, 7 })
        {
            var holder = c.Nations[id];
            holder.Movement = null;
            holder.Population = 250000;
            var region = new ScenarioState
            {
                Id = "claim_" + id, MapIndex = 3000 + id, NationMapIndex = holder.MapIndex,
                NationId = holder.Tag, Population = holder.Population
            };
            c.States.Add(region);
            state.Homeland.Add(region.Id);
        }
        c.InvalidateStateIndex();
        CampaignDiplomacy.Get(c, 0, 5).Opinion = -50f;
        if (laterAlly) CampaignDiplomacy.Get(c, 0, 7).Stance = DiplomaticStance.Allied;
        MovementDealings.Ai(c);
        bool eligible = !laterAlly && !intelligenceByHand;
        Check(state.SponsoredBy.ContainsKey(0) == (eligible && !atCap), "rival funding, alliance and delegation");
        Check(state.RecognisedBy.Contains(0) == (eligible && atCap), "recognition at the funding cap");
    }
}
