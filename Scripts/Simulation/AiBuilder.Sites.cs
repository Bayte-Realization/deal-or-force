// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class AiBuilder
{
    // One selector for generic priorities and market bids. The trial is a policy of
    // the delegated peacetime construction desk. No change to a project's rules or yield.
    internal readonly struct Sites
    {
        private readonly Campaign _world;
        private readonly Nation _owner;
        private readonly Pipeline _pipeline;
        private readonly bool _review;

        internal Sites(Campaign world, Nation owner, Pipeline pipeline)
        {
            _world = world;
            _owner = owner;
            _pipeline = pipeline;
            _review = ReviewsProjects(world, owner);
        }

        private static bool ReviewsProjects(Campaign world, Nation owner) =>
            world.HouseholdStaffingEnabled && owner.IsHuman &&
            Delegation.Holds(owner, Delegation.Construction) && !AiFiscalPolicy.AtWar(world, owner);

        internal ScenarioState ForShortage(ScenarioState[] regions, BuildingKind kind, Commodity good, bool consumes)
        {
            var target = kind == BuildingKind.ExtractionIndustry
                ? RichestFor(_world, regions, good, _pipeline)
                : Pick(regions, new Bid(kind, consumes ? good : null, _review), out _);
            if (target is null || Unavailable(target)) return null;
            if (consumes && !(ProductionChains.ShortageRelief(_world, _owner, target, kind, good) > 0d))
                return null;
            return InputsCovered(target, kind) ? target : null;
        }

        private bool Unavailable(ScenarioState state) => _review && HeldRegions.Administered(_world, state);

        private bool InputsCovered(ScenarioState state, BuildingKind kind) =>
            !(_review || BuildingCatalog.Get(kind).AiCheckInputCosts) ||
            CoversScarceInputs(_world, _owner, state, kind);

        internal ScenarioState ForPriority(ScenarioState[] regions, BuildingKind kind, bool contractor)
        {
            bool plant = kind == BuildingKind.CivilianIndustry;
            float jobs = plant ? PoliticalMandates.EmploymentPriority(_world, _owner) : 0f;
            bool speculative = plant && _review && !contractor;
            var target = Pick(regions, new Bid(kind, null, speculative) { Jobs = jobs }, out var hiring);
            if (!speculative || target is null) return target;
            // Do not turn a rejected factory bid into the same default order.
            return WorthExpanding(target, hiring) ? target : null;
        }

        private bool WorthExpanding(ScenarioState target, float hiring) =>
            (hiring > 0f || ConstructionCost.CivilianIndustry(_world, _owner) == 0) &&
            InputsCovered(target, BuildingKind.CivilianIndustry);

        private readonly record struct Bid(BuildingKind Kind, Commodity? Deposit, bool Hiring)
        {
            public float Jobs { get; init; }

            public float Resources(ScenarioState state) =>
                Deposit.HasValue ? state.ResourceDeposits.GetValueOrDefault(Deposit.Value) : 0f;

            public float LocalPriority(ScenarioState state, float saturation)
            {
                float people = state.Population / 1_000_000f;
                float size = people - state.Buildings.GetValueOrDefault(Kind) * saturation;
                if (Jobs > 0f) size += Jobs * (1f - M.Clamp01(state.EmploymentTarget)) * people;
                return size;
            }
        }

        private bool Eligible(ScenarioState state, Bid bid)
        {
            if (bid.Hiring && Unavailable(state)) return false;
            if (_pipeline.Has(state.MapIndex, bid.Kind) || LakeRegions.IsWaterState(state)) return false;
            return Waterfront.Refusal(_world, state.MapIndex, bid.Kind).Length == 0;
        }

        private ScenarioState Pick(ScenarioState[] regions, Bid bid, out float hiring)
        {
            ScenarioState winner = null;
            var best = (Deposit: 0f, Hiring: 0f, Size: float.MinValue);
            foreach (var state in regions)
            {
                if (!Eligible(state, bid)) continue;
                var rank = Rank(state, bid);
                if (rank.CompareTo(best) <= 0) continue;
                best = rank;
                winner = state;
            }
            hiring = best.Hiring;
            return winner;
        }

        private (float Deposit, float Hiring, float Size) Rank(ScenarioState state, Bid bid)
        {
            float room = bid.Hiring ? LocalHiring(state, bid.Kind) * WarDamage.OutputFactor(_world, state) : 0f;
            return (bid.Resources(state), room, bid.LocalPriority(state, _world.Defines.AiBuildSaturation));
        }

        // A region can already have vacancies waiting for its unemployed residents.
        // Count only the part of its workforce not claimed by standing or queued jobs.
        private float LocalHiring(ScenarioState state, BuildingKind kind)
        {
            if (state.NonBuildingJobs < 0 || !MarketSystem.HasHouseholdJobs(_world, state)) return 1f;
            float posts = Vacancies(state, kind);
            if (!(posts > 0)) return 1f;
            float available = HouseholdEconomy.Labour(state) * (1f - M.Clamp01(state.EmploymentTarget));
            if (_pipeline.Count > 0) available -= Committed(state);
            return M.Clamp01(available / posts);
        }

        private float Committed(ScenarioState state)
        {
            int count = _world.Caches.FiscalLedger.SitesOf(_world, _owner.Id, out var rows, out var start);
            float total = 0f;
            foreach (var site in rows.AsSpan(start, count))
                if (site.StateMapIndex == state.MapIndex && BuildingCatalog.Contains(site.Building))
                    total += Vacancies(state, site.Building);
            return total;
        }

        private float Vacancies(ScenarioState state, BuildingKind kind) =>
            MarketSystem.DirectJobs(_world, _owner, state, kind, additional: true) * (1f - M.Clamp01(state.WarDamage) * .5f);
    }
}
