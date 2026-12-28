namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // Keep the opinion from the start of the visit, as the weekly review did.
    // A refused action can still affect the next one's live cost or cooldown.
    private readonly struct FriendlyMove
    {
        private readonly Campaign _world;
        private readonly Nation _actor, _partner;
        private readonly DiplomaticRelation _relation;
        private readonly float _opinion;
        private readonly Defines _rules;

        internal FriendlyMove(Campaign campaign, Nation country, Nation friend, DiplomaticRelation bond)
        {
            _world = campaign;
            _actor = country;
            _partner = friend;
            _relation = bond;
            _opinion = bond.Opinion;
            _rules = campaign.Defines;
        }

        internal bool Decide(DiplomaticOutreach.OfferScan missions, AllianceSystem.OfferScan alliances, bool atWar)
        {
            // Transit matters only as a route to a live opponent.
            using (SimProfiler.Measure("      dip:transit"))
                if (atWar && _opinion >= 0f && MilitaryAccess.TryWarTransit(_world, _actor, _partner)) return true;

            var limits = Thresholds();
            if (LiftEmbargo() || Reconcile()) return true;
            if (StartMission(limits.Alliance, missions) || SeekAgreement(limits.Trade, limits.Pact)) return true;
            return OfferAlliance(limits.Alliance, alliances) || Assist();
        }

        private (float Trade, float Pact, float Alliance) Thresholds()
        {
            float reach = M.Clamp(AiStrategyCatalog.Of(_world, _actor).Sociability, 0.25f, 2.5f);
            float scale = M.Clamp(1f - GeopoliticalCycle.BilateralRealignmentBias(_world, _actor, _partner) * 0.22f, 0.72f, 1.32f);
            float trade = _rules.AiTradeThreshold / reach * scale;
            float pact = _rules.AiPactThreshold / reach * scale;
            float alliance = _rules.AiAllianceThreshold / reach * scale;
            if (GeopoliticalCycle.IsDetenteEra(_world)) return (trade * 0.88f, pact * 0.90f, alliance * 0.94f);
            if (GeopoliticalCycle.IsFrictionEra(_world)) return (trade * 1.10f, pact * 1.10f, alliance * 1.08f);
            return (trade, pact, alliance);
        }

        private bool LiftEmbargo()
        {
            if (!_relation.EmbargoBy(_actor.Id) || !(_opinion >= _rules.AiEmbargoReconcileOpinion)) return false;
            new SetEmbargoCommand { IssuerId = _actor.Id, TargetId = _partner.Id, Embargo = false }.Apply(_world);
            Count("embargo_lifted");
            return true;
        }

        private bool CanImprove => _opinion >= 35f && _world.ElapsedDays - _relation.LastActionDay >= 14 &&
            _actor.Treasury >= 0.1f;

        private bool Reconcile()
        {
            if (_relation.Stance != DiplomaticStance.Rival || !CanImprove) return false;
            var command = new ImproveRelationsCommand { IssuerId = _actor.Id, TargetId = _partner.Id };
            command.Apply(_world);
            if (_relation.Stance == DiplomaticStance.Friendly)
            {
                Count("rivalry_reconciled");
                return true;
            }
            // A paid mission spends the move even if its first payment is
            // still a week away and the rivalry has yet to end.
            if (!command.Changed) return false;
            Count("rivalry_mission_dispatched");
            return true;
        }

        private bool CanDispatch(float alliance) =>
            _world.Defines.DiplomaticMissionsEnabled && _actor.PoliticalPoints >= 18f && _actor.Treasury >= 0.2f &&
            _opinion < alliance && DiplomaticOutreach.Of(_relation, _actor.Id) is null;

        private bool HasInterest() =>
            _actor.TradeDependenceOn(_partner.Id) > 0.02f ||
            CampaignDiplomacy.SharesLandBorder(_world, _actor.MapIndex, _partner.MapIndex) || _opinion >= 10f;

        private bool StartMission(float alliance, DiplomaticOutreach.OfferScan missions)
        {
            using var sample = SimProfiler.Measure("      dip:missions");
            if (!CanDispatch(alliance) || !DiplomaticOutreach.CanStartQuiet(_world, _actor.Id, _partner.Id, missions)) return false;
            if (!HasInterest()) return false;
            var command = new ImproveRelationsCommand { IssuerId = _actor.Id, TargetId = _partner.Id, Active = true };
            command.Apply(_world);
            if (!command.Changed) return false;
            Count("diplomatic_mission_dispatched");
            return true;
        }

        private bool SeekAgreement(float trade, float pact)
        {
            using var sample = SimProfiler.Measure("      dip:agreements");
            if (_opinion >= trade && TryAgreement(_world, _actor, _partner, AgreementKind.TradeAgreement, _relation)) return true;
            return _opinion >= pact && TryAgreement(_world, _actor, _partner, AgreementKind.NonAggressionPact, _relation);
        }

        private bool OfferAlliance(float threshold, AllianceSystem.OfferScan alliances)
        {
            using var sample = SimProfiler.Measure("      dip:alliances");
            if (_relation.Stance == DiplomaticStance.Allied || !(_opinion >= threshold)) return false;
            if (!AllianceSystem.CanProposeQuiet(_world, _actor, _partner, preview: true)) return false;
            if (InternationalOrganizations.HasDefencePartner(_world, _actor.Id, _partner.Id)) return false;
            if (!AllianceSystem.WorthOffering(_world, _actor, _partner, alliances)) return false;
            if (AllyRivalShift.WouldRepudiate(_world, _relation, _actor, _partner)) return false;

            // Both a signed treaty and an offer awaiting the player spend the move.
            if (AllianceSystem.Propose(_world, _actor, _partner, out _)) alliances?.RecordSigned(_world, _relation);
            Count("alliance_offered");
            return true;
        }

        private bool Assist()
        {
            // Protect the cash reserve for aid before paying for optional visits.
            using (SimProfiler.Measure("      dip:aid"))
                if (TryAid(_world, _actor, _partner, _relation)) return true;
            using (SimProfiler.Measure("      dip:acts"))
                if (_opinion >= 15f && _relation.Stance != DiplomaticStance.Allied &&
                    DiplomaticActs.TryAi(_world, _actor, _partner)) return true;
            return Warm();
        }

        private bool Warm()
        {
            // With missions enabled, only their scheduled payments can do this.
            if (_rules.DiplomaticMissionsEnabled || _relation.Stance != DiplomaticStance.Neutral || !CanImprove)
                return false;
            var active = CampaignDiplomacy.Get(_world, _actor.Id, _partner.Id);
            _actor.Treasury -= 0.1f;
            active.LastActionDay = _world.ElapsedDays;
            active.Stance = DiplomaticStance.Friendly;
            _world.MarkStrategicChange();
            Count("stance_warmed");
            return true;
        }
    }
}
