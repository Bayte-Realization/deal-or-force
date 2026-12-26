using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class MovementRules
{
    // One movement's inputs, held across the same people-index and census
    // yields as the main weekly pass. No delegates or per-region objects.
    private readonly struct MovementWeek
    {
        private readonly Campaign _world;
        private readonly Nation _nation;
        private readonly MovementState _state;
        private readonly MovementDefinition _definition;
        private readonly Defines _rules;

        internal MovementWeek(Campaign world, Nation nation, MovementDefinition definition, Defines rules)
        {
            _world = world;
            _nation = nation;
            _state = nation.Movement;
            _definition = definition;
            _rules = rules;
        }

        internal void Arrive()
        {
            if (_state.MovingToStateMapIndex < 0 || _world.ElapsedDays < _state.ArrivesOnDay) return;
            _state.HeadquartersStateMapIndex = _state.MovingToStateMapIndex;
            _state.MovingToStateMapIndex = -1;
            _state.ArrivesOnDay = -1;
            _state.Heat *= 0.3f;
            Movements.Place(_world);
            _state.LastReport = Loc.Format("The headquarters has moved to {0}.",
                RegionName(_world, _state.HeadquartersStateMapIndex));
        }

        internal Dictionary<ScenarioState, (long Own, long Faithful)> ReadAudience()
        {
            using var sample = SimProfiler.Measure("      mov:people");
            return PeopleIn(_world, _definition);
        }

        internal (long Supporters, long Believers) UpdateSupport(
            Dictionary<ScenarioState, (long Own, long Faithful)> people)
        {
            var live = _liveRegions ??= new HashSet<int>();
            live.Clear();
            var homelands = _weeklyHomelands ??= new MovementReach.HomelandScan();
            homelands.Reset();
            bool local = LimitToHomeland(ref people);
            bool civic = _definition.Has("civic_independence");
            var restriction = local ? homelands : null;
            var scan = new MovementReach.SupportScan(_world, _nation, _definition, homelands);
            var owners = new OwnerLookup();
            long supporters = 0, believers = 0;
            foreach (var (region, audience) in people)
            {
                if (!HasAudience(region, audience, restriction)) continue;
                var owner = owners.Of(_world, region);
                float ceiling = scan.Review(region, audience.Own, owner, out bool foreign, out float esteem);
                if (ceiling <= 0f) continue;
                live.Add(region.MapIndex);
                believers += audience.Faithful;
                float awareness = civic ? CivilIndependence.AwarenessTarget(_world, _definition, _state, region, owner) : 0f;
                float grievance = Grievance(region, foreign);
                float support = Drift(region.MapIndex, ceiling, MathF.Max(awareness,
                    0.05f + _state.Legitimacy * 0.2f + grievance * 0.5f), esteem);
                supporters += (long)(audience.Own * support);
            }
            RemoveStale(live);
            return (supporters, believers);
        }

        private bool HasAudience(ScenarioState region, (long Own, long Faithful) audience,
            MovementReach.HomelandScan restriction) =>
            (audience.Own > 0 || audience.Faithful > 0) &&
            (restriction is null || MovementReach.IsHomeland(_world, _definition, region, restriction));

        private static float Grievance(ScenarioState region, bool foreign) =>
            M.Clamp01(region.Radicalism * 0.6f + (1f - region.Stability) * 0.25f +
                region.WarDamage * 0.4f + (foreign ? 0.12f : 0f));

        // Most diaspora audiences are abroad. For large ones the index can
        // supply an already filtered view before any ownership lookups.
        private bool LimitToHomeland(ref Dictionary<ScenarioState, (long Own, long Faithful)> people)
        {
            if (!MovementReach.HomelandOnly(_state, _definition)) return false;
            if (people.Count < 64) return true;
            return !(_world.MovementPeople.Local ??= new()).TrySelect(_world, _definition, people, out people);
        }

        private float Drift(int region, float ceiling, float baseline, float esteem)
        {
            ref float held = ref CollectionsMarshal.GetValueRefOrAddDefault(_state.Support, region, out _);
            float support = held;
            float target = M.Clamp(baseline + esteem * _rules.SocialMovementWeight, 0f, MathF.Min(.75f, ceiling));
            support += (target - support) * _rules.MovementSupportDrift;
            // Keep the historical distinction. The count uses the drifted value
            // before the cap, while the next week reads the capped value.
            held = M.Clamp(support, 0f, ceiling);
            return support;
        }

        private void RemoveStale(HashSet<int> live)
        {
            if (_state.Support.Count <= live.Count) return;
            var stale = _staleSupport ??= new List<int>();
            stale.Clear();
            foreach (int key in _state.Support.Keys)
                if (!live.Contains(key)) stale.Add(key);
            foreach (int key in stale) _state.Support.Remove(key);
        }

        internal void Settle(long supporters, long believers)
        {
            long fromFaith = (long)(believers * _rules.MovementFaithShare * 0.1f);
            DeliverFighters();
            Attrition();
            Fund(supporters + fromFaith);
            Recruit(supporters, fromFaith);
            UpdateStanding();
            _state.Heat = M.Clamp01(_state.Heat * (1f - _rules.MovementHeatDecay));
            if (_state is { Landless: true, MovingToStateMapIndex: < 0 } && _state.Heat >= _rules.MovementExpelHeat)
                Expel(_world, _nation);
            // An exiled economy settles towards its new income over several weeks.
            if (_state.Landless)
                _nation.Gdp = MathF.Max(0.01f, M.Lerp(_nation.Gdp, _state.IncomeWeekly * 52f, 0.3f));
        }

        private void DeliverFighters()
        {
            for (int i = _state.OnTheWay.Count - 1; i >= 0; i--)
            {
                var journey = _state.OnTheWay[i];
                if (journey.ArrivesOnDay > _world.ElapsedDays) continue;
                _state.OnTheWay.RemoveAt(i);
                var region = _world.StateByMapIndex(journey.Region);
                if (region is null || region.NationMapIndex == _nation.MapIndex)
                {
                    _state.Cadres += journey.Fighters;
                    continue;
                }
                _state.Infiltrated[journey.Region] = _state.Infiltrated.GetValueOrDefault(journey.Region) + journey.Fighters;
                _state.LastReport = Loc.Format("{0} fighters are in place in {1}.", Fmt.People(journey.Fighters), region.DisplayName);
            }
        }

        private void Attrition()
        {
            if (_state.Infiltrated.Count == 0) return;
            var keys = InfiltratedScratchKeys();
            keys.Clear();
            foreach (int region in _state.Infiltrated.Keys) keys.Add(region);
            foreach (int region in keys)
            {
                float remaining = _state.Infiltrated[region] * (1f - _rules.MovementInfiltrateDecay);
                if (remaining < 50f) _state.Infiltrated.Remove(region);
                else _state.Infiltrated[region] = remaining;
            }
        }

        private int Existing(HashSet<int> countries)
        {
            int count = 0;
            foreach (int id in countries)
                if (_world.NationById(id) is not null) count++;
            return count;
        }

        private void Fund(long following)
        {
            float donations = following * _rules.MovementDonationPerSupporter * (0.5f + _state.Legitimacy);
            if (_definition.Has("diaspora_lobby")) donations *= 1.6f;
            int listed = Existing(_state.DesignatedBy);
            donations *= MathF.Max(0.3f, 1f - listed * _rules.MovementDesignationDonations);
            if (listed > 0) _state.Legitimacy = M.Clamp01(_state.Legitimacy - 0.0004f * listed);

            // Add each source in its original order, with the contract last.
            float sponsored = AddDeclaredSponsors(CollectPledges());
            if (TryCollectFee(out float fee)) sponsored += fee;
            _state.DonationsWeekly = donations;
            _state.SponsorsWeekly = sponsored;
            _state.IncomeWeekly = donations + sponsored;
            float before = _nation.Treasury;
            _nation.Treasury += _state.IncomeWeekly;
            MoneyLedger.Book(_nation, MoneyFlow.Movements, _nation.Treasury - before);
        }

        private float AddDeclaredSponsors(float total)
        {
            foreach (var (tag, perYear) in _definition.Sponsors)
            {
                var sponsor = _world.NationByTag(tag);
                if (sponsor is not { Movement: null } || sponsor.Id == _nation.Id) continue;
                float opinion = CampaignDiplomacy.Peek(_world, sponsor.Id, _nation.Id)?.Opinion ?? 0f;
                total += perYear / 52f * M.Clamp01(0.5f + opinion / 100f);
            }
            return total;
        }

        private float CollectPledges()
        {
            if (_state.SponsoredBy.Count == 0) return 0f;
            var keys = _sponsorKeysScratch ??= new List<int>();
            keys.Clear();
            foreach (int key in _state.SponsoredBy.Keys) keys.Add(key);
            keys.Sort();
            float total = 0f;
            foreach (int id in keys)
                if (Collect(id, out float paid)) total += paid;
            return total;
        }

        private bool Collect(int id, out float paid)
        {
            paid = 0f;
            if (!_state.SponsoredBy.TryGetValue(id, out float perYear)) return false;
            var sponsor = _world.NationById(id);
            if (!StillPaying(sponsor, id))
            {
                _state.SponsoredBy.Remove(id);
                return false;
            }
            paid = MathF.Min(perYear / 52f, MathF.Max(0f, sponsor.Treasury) * 0.01f);
            Debit(sponsor, paid);
            return true;
        }

        private bool StillPaying(Nation sponsor, int id) =>
            sponsor is { Movement: null } && !CampaignDiplomacy.AtWar(_world, id, _nation.Id) &&
            _world.StatesOf(sponsor).Length > 0;

        private bool TryCollectFee(out float fee)
        {
            fee = 0f;
            if (_state.ContractNationId < 0) return false;
            var client = _world.NationById(_state.ContractNationId);
            if (client is null || _world.ElapsedDays > _state.ContractUntilDay || !InLiveWar(_world, client.Id))
            {
                _state.ContractNationId = -1;
                _state.ContractUntilDay = -1;
                return false;
            }
            fee = MathF.Min(client.Treasury * 0.002f, 0.01f);
            Debit(client, fee);
            return true;
        }

        private static void Debit(Nation payer, float amount)
        {
            float before = payer.Treasury;
            payer.Treasury -= amount;
            MoneyLedger.Book(payer, MoneyFlow.Movements, payer.Treasury - before);
        }

        private void Recruit(long supporters, long fromFaith)
        {
            float recruiting = supporters * _rules.MovementRecruitPerSupporter * (_definition.Has("refugee_camps") ? 2f : 1f);
            float ceiling = MathF.Max(_state.Cadres, (supporters + fromFaith) * _rules.MovementCadresPerSupporter);
            _state.Cadres = MathF.Min(ceiling, _state.Cadres + recruiting);
            if (_state.Landless) _nation.ManpowerReserve = _state.Cadres;
        }

        private void UpdateStanding()
        {
            int recognised = Existing(_state.RecognisedBy);
            float standing = 0.1f + recognised * (_definition.Has("government_in_exile") ? 0.008f : 0.004f);
            if (_definition.Has("civic_independence"))
                standing = MathF.Max(standing, CivilIndependence.StandingTarget(_world, _nation));
            if (_definition.Has("recognised_sovereign")) standing = MathF.Max(standing, 0.6f);
            _state.Legitimacy = M.Clamp01(_state.Legitimacy + (M.Clamp01(standing) - _state.Legitimacy) * 0.01f);
        }
    }
}
