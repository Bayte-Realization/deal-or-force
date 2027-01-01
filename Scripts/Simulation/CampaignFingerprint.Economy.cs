using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class CampaignFingerprint
{
    private static void MixTradeTerms(ref ulong hash, TradeTerms t)
    {
        Mix(ref hash, t.SignedDay); Mix(ref hash, t.EndsDay); Mix(ref hash, t.Years);
        MixFloat(ref hash, t.CutA); MixFloat(ref hash, t.CutB);
        foreach (var g in t.GoodsA ?? Array.Empty<string>()) MixText(ref hash, g);
        Mix(ref hash, -121);
        foreach (var g in t.GoodsB ?? Array.Empty<string>()) MixText(ref hash, g);
        Mix(ref hash, -122);
        Mix(ref hash, t.GuarantorId); MixText(ref hash, t.GuaranteeGood); MixFloat(ref hash, t.GuaranteeShare);
        MixFloat(ref hash, t.Delivered); Mix(ref hash, t.ShortWeeks); Mix(ref hash, t.GuarantorShortWeeks);
        MixText(ref hash, t.Preset); Mix(ref hash, t.RenewalOfferedDay); Mix(ref hash, t.Renewal ? 1 : 0);
    }

    private static void MixEconomyAiRules(Campaign campaign, ref ulong hash)
    {
        var d = campaign.Defines;
        if (HistoricalMarkets.UsesHistoricalUnits(campaign)) MixHistoricalSiteScale(d, ref hash);
        if (HouseholdEconomy.FamilyWorkActive(campaign)) MixFamilyWork(d, ref hash);
        if (ProductionChains.RuralPurchasesEnabled(campaign))
        {
            MixText(ref hash, "rural_purchases");
            MixFloat(ref hash, d.RuralHouseholdPurchaseShare);
            MixFloat(ref hash, d.RuralHouseholdTextileShare);
        }
        MixFiscalRules(d, ref hash);
        MixSupplyHedges(d, ref hash);
    }

    // Default rules emit no bytes, preserving fingerprints from earlier saves.
    private static void MixHistoricalSiteScale(Defines d, ref ulong hash)
    {
        if (d is
        {
            HistoricalSiteMaterialsEnabled: true,
            AdaptiveBuildingScaleEnabled: true,
            EraBaselineProductivity1619: Defines.DefaultEraProductivity1619,
            EraBaselineProductivity1854: Defines.DefaultEraProductivity1854,
            EraBaselineProductivity1986: Defines.DefaultEraProductivity1986,
            EraBaselineProductivity2024: Defines.DefaultEraProductivity2024
        }) return;
        MixText(ref hash, "historical_site_scale");
        Mix(ref hash, d.AdaptiveBuildingScaleEnabled ? 1 : 0);
        Mix(ref hash, d.HistoricalSiteMaterialsEnabled ? 1 : 0);
        MixFloat(ref hash, d.EraBaselineProductivity1619);
        MixFloat(ref hash, d.EraBaselineProductivity1854);
        MixFloat(ref hash, d.EraBaselineProductivity1986);
        MixFloat(ref hash, d.EraBaselineProductivity2024);
    }

    private static void MixFamilyWork(Defines d, ref ulong hash)
    {
        MixText(ref hash, "family_work");
        MixFloat(ref hash, d.FamilyWorkRecoveryAnnual);
        MixFloat(ref hash, d.FamilyWorkRecessionShare);
        foreach (var id in d.FamilyWorkFarmers ?? Array.Empty<string>()) MixText(ref hash, id ?? "");
        MixText(ref hash, "family_stalls");
        foreach (var id in d.FamilyWorkShopkeepers ?? Array.Empty<string>()) MixText(ref hash, id ?? "");
    }

    private static void MixFiscalRules(Defines d, ref ulong hash)
    {
        if (d.AiFiscalReserveWeeks != 8)
        {
            MixText(ref hash, "ai_fiscal_runway");
            Mix(ref hash, d.AiFiscalReserveWeeks);
        }
        if (!d.AiCrisisGrants || d.AiCrisisGrantRetryDays != 360)
        {
            MixText(ref hash, "crisis_grant_rule");
            Mix(ref hash, d.AiCrisisGrants ? 1 : 0);
            Mix(ref hash, d.AiCrisisGrantRetryDays);
        }
    }

    private static void MixSupplyHedges(Defines d, ref ulong hash)
    {
        if (d is
        {
            AiSupplyHedges: true,
            AiSupplyHedgeShare: 0.75f,
            AiSupplyHedgeSatisfaction: 0.875f,
            AiSupplyHedgeRetryDays: 180
        }) return;
        MixText(ref hash, "supply_hedge_rule");
        Mix(ref hash, d.AiSupplyHedges ? 1 : 0);
        MixFloat(ref hash, d.AiSupplyHedgeShare);
        MixFloat(ref hash, d.AiSupplyHedgeSatisfaction);
        Mix(ref hash, d.AiSupplyHedgeRetryDays);
    }

    private static void MixWorldCreditCycle(Campaign campaign, ref ulong hash)
    {
        // The world credit cycle (TreasuryDynamics); a campaign that has not started it carries no bytes.
        if (campaign.WorldLeverage >= 0f || campaign.LastFinancialCrisisDay != -100000)
        { MixText(ref hash, "credit_cycle"); MixFloat(ref hash, campaign.WorldLeverage); Mix(ref hash, campaign.LastFinancialCrisisDay); }
    }

    private static void MixMuster(ref ulong hash, MusterCase m)
    {
        MixText(ref hash, "muster"); MixText(ref hash, m.Root); Mix(ref hash, m.ArmyId); MixText(ref hash, m.Unit);
        Mix(ref hash, m.Region); Mix(ref hash, m.Province); Mix(ref hash, m.War); Mix(ref hash, m.Men);
        Mix(ref hash, m.Hands); Mix(ref hash, m.Choice); Mix(ref hash, m.Days); MixFloat(ref hash, m.Paid);
        Mix(ref hash, m.Returned);
    }

    private static void MixLandArrangementsAndLeases(Campaign campaign, ref ulong hash)
    {
        foreach (var item in campaign.PendingEvents) MixPendingLandEvent(item, ref hash);
        foreach (var appointment in campaign.ScheduledEvents)
        {
            if (appointment.Court is { } hearing) MixCourt(ref hash, hearing);
            if (appointment.Muster is { } muster) MixMuster(ref hash, muster);
        }
        MixLandArrangements(campaign, ref hash);
        MixLeaseOffers(campaign, ref hash);
    }

    private static void MixPendingLandEvent(PendingCampaignEvent item, ref ulong hash)
    {
        if (item.Court is null && item.Muster is null) return;
        if (item.Court is { } court) MixCourt(ref hash, court);
        if (item.Muster is { } muster)
        {
            MixMuster(ref hash, muster);
            if (muster.Choice < 0) MixMusterOptions(item, ref hash);
        }
        Mix(ref hash, item.Id); Mix(ref hash, item.NationId); MixText(ref hash, item.EraEventId);
        Mix(ref hash, item.CreatedDay); Mix(ref hash, item.ExpiresDay);
    }

    private static void MixMusterOptions(PendingCampaignEvent item, ref ulong hash)
    {
        foreach (var answer in item.Options)
        {
            MixText(ref hash, answer.Next); Mix(ref hash, answer.NextDays);
            foreach (var e in answer.Effect.Entries)
                if (ScriptedEffects.IsIncomeShareKey(e.Key)) MixFloat(ref hash, e.Value);
        }
    }

    private static void MixLandArrangements(Campaign campaign, ref ulong hash)
    {
        // Leases and troops in without a war, and the offers of leases on a player's desk.
        if (campaign.LandArrangements.Count > 0 || campaign.NextLandArrangementId != 1)
        {
            MixText(ref hash, "land_arrangements"); Mix(ref hash, campaign.NextLandArrangementId); Mix(ref hash, campaign.LandArrangements.Count);
            foreach (var arrangement in campaign.LandArrangements.OrderBy(a => a.Id))
            {
                Mix(ref hash, arrangement.Id); MixText(ref hash, arrangement.Kind); Mix(ref hash, arrangement.OwnerId);
                Mix(ref hash, arrangement.HolderId); Mix(ref hash, arrangement.StartDay); Mix(ref hash, arrangement.EndDay);
                MixFloat(ref hash, arrangement.RentPerYear); Mix(ref hash, arrangement.UnpaidWeeks);
                MixText(ref hash, arrangement.Purpose); MixText(ref hash, arrangement.Origin); Mix(ref hash, arrangement.LeavingOnDay);
                foreach (var region in arrangement.Regions) Mix(ref hash, region);
                Mix(ref hash, -105);
            }
        }
    }

    private static void MixLeaseOffers(Campaign campaign, ref ulong hash)
    {
        if (campaign.LeaseOffers.Count > 0 || campaign.NextLeaseOfferId != 1)
        {
            MixText(ref hash, "lease_offers"); Mix(ref hash, campaign.NextLeaseOfferId); Mix(ref hash, campaign.LeaseOffers.Count);
            foreach (var offer in campaign.LeaseOffers.OrderBy(o => o.Id))
            {
                Mix(ref hash, offer.Id); Mix(ref hash, offer.FromId); Mix(ref hash, offer.ToId); Mix(ref hash, offer.Region);
                Mix(ref hash, offer.Years); Mix(ref hash, offer.CreatedDay); Mix(ref hash, offer.ExpiresDay);
                MixFloat(ref hash, offer.RentPerYear); Mix(ref hash, offer.Renewal ? 1 : 0);
                Mix(ref hash, offer.ArrangementId); MixText(ref hash, offer.Purpose); MixText(ref hash, offer.State);
                if (offer.EntryClaim is not null)
                {
                    MixText(ref hash, "troop_entry");
                    MixText(ref hash, offer.EntryClaim);
                    MixText(ref hash, offer.EntryRegionId ?? "");
                }
                Mix(ref hash, -106);
            }
        }
    }

    private static void MixCourt(ref ulong hash, PortCourtCase court)
    {
        MixText(ref hash, "port_court");
        Mix(ref hash, court.LeaseId); Mix(ref hash, court.Region); Mix(ref hash, court.OwnerId); Mix(ref hash, court.HolderId);
        Mix(ref hash, court.StartDay); Mix(ref hash, court.EndDay); MixText(ref hash, court.Era);
        Mix(ref hash, court.Hearing ? 1 : 0); Mix(ref hash, court.Arrears ? 1 : 0);
        Mix(ref hash, court.PaidOption); MixFloat(ref hash, court.Fee); MixFloat(ref hash, court.Weeks);
    }

    private static void MixDealOffersAndAssistance(Campaign campaign, ref ulong hash)
    {
        if (campaign.DealOffers.Count > 0 || campaign.NextDealOfferId != 1)
        {
            MixText(ref hash, "deal_negotiations"); Mix(ref hash, campaign.NextDealOfferId); Mix(ref hash, campaign.DealOffers.Count);
            foreach (var paper in campaign.DealOffers.OrderBy(o => o.Id))
            {
                Mix(ref hash, paper.Id); Mix(ref hash, paper.FromId); Mix(ref hash, paper.ToId);
                Mix(ref hash, paper.CreatedDay); Mix(ref hash, paper.ExpiresDay);
                // Reason is presentation text; locale must not diverge authoritative state.
                Mix(ref hash, paper.ClosedDay); Mix(ref hash, paper.ParentOfferId); Mix(ref hash, paper.CounterDepth); Mix(ref hash, (int)paper.State);
                if (paper.ByRule) Mix(ref hash, -104);
                // An influence ask (II.12), only on its own papers: a world without them keeps its baselines.
                if (paper.SwayAsk is { Length: > 0 }) { MixText(ref hash, "sway_ask"); MixText(ref hash, paper.SwayAsk); Mix(ref hash, paper.SwayRegion); }
                foreach (var province in paper.FromProvinces ?? Array.Empty<int>()) Mix(ref hash, province);
                Mix(ref hash, -102);
                foreach (var province in paper.ToProvinces ?? Array.Empty<int>()) Mix(ref hash, province);
                Mix(ref hash, -103);
                if (paper.Trade is not null) { MixText(ref hash, "deal_trade_terms_v1"); MixTradeTerms(ref hash, paper.Trade); }
                foreach (var side in new[] { paper.From, paper.To })
                {
                    MixFloat(ref hash, side.Cash); Mix(ref hash, side.ReleaseRegions ? 1 : 0); Mix(ref hash, side.LiftEmbargo ? 1 : 0);
                    Mix(ref hash, side.NonAggression ? 1 : 0); Mix(ref hash, side.TradeAgreement ? 1 : 0);
                    foreach (var region in side.Regions ?? Array.Empty<int>()) Mix(ref hash, region);
                    // Mixed only when on the paper, so a world that never writes them keeps its baselines.
                    if (Ultimatum.HasPactTerms(side))
                    {
                        MixText(ref hash, "deal_pact_terms_v1");
                        if (side.SubjectTransfer) { MixText(ref hash, "transfer"); Mix(ref hash, side.SubjectTransferId); }
                        if (side.SubjectRelease) { MixText(ref hash, "release"); Mix(ref hash, side.SubjectReleaseId); }
                        if (side.BecomeSubject) { MixText(ref hash, "become"); MixText(ref hash, side.SubjectKind ?? ""); }
                        if (side.GuaranteeIndependence) MixText(ref hash, "guarantee");
                        if (side.RenounceClaims) MixText(ref hash, "renounce");
                    }
                    Mix(ref hash, -101);
                }
            }
        }
        MixForeignAssistance(campaign, ref hash);
    }

    private static void MixForeignAssistance(Campaign campaign, ref ulong hash)
    {
        MixText(ref hash, "foreign_assistance"); Mix(ref hash, campaign.NextAssistanceRequestId); Mix(ref hash, campaign.AssistanceLastTickDay);
        Mix(ref hash, campaign.AssistanceRequests.Count);
        foreach (var request in campaign.AssistanceRequests.OrderBy(r => r.Id))
        {
            Mix(ref hash, request.Id); Mix(ref hash, request.RequesterId); Mix(ref hash, request.DonorId); Mix(ref hash, request.WarId);
            Mix(ref hash, request.CreatedDay); Mix(ref hash, request.ExpiresDay); Mix(ref hash, request.ClosedDay); Mix(ref hash, (int)request.State);
            MixFloat(ref hash, request.Amount); MixFloat(ref hash, request.GrantedAmount); Mix(ref hash, request.HumanConsent ? 1 : 0);
        }
        Mix(ref hash, campaign.AssistanceCooldowns.Count);
        foreach (var clock in campaign.AssistanceCooldowns.OrderBy(x => x.RequesterId).ThenBy(x => x.DonorId))
        { Mix(ref hash, clock.RequesterId); Mix(ref hash, clock.DonorId); Mix(ref hash, clock.ReadyOnDay); }
        Mix(ref hash, campaign.Defines.AidRequestCooldownDays); Mix(ref hash, campaign.Defines.AidRequestOfferDays);
        Mix(ref hash, campaign.Defines.AiAidRequestReviewDays); MixFloat(ref hash, campaign.Defines.AiAidRequestWillingness);
        Mix(ref hash, campaign.Defines.AidIntervalDays); MixFloat(ref hash, campaign.Defines.AidShareOfRecipientGdp);
        MixFloat(ref hash, campaign.Defines.AidMaxShareOfTreasury); MixFloat(ref hash, campaign.Defines.AiAidReserveOfGdp);
        MixFloat(ref hash, campaign.Defines.AiAidCrisisTreasuryOfGdp);
    }

    private static void MixNationFinances(Nation nation, ref ulong hash)
    {
        Mix(ref hash, nation.Population);
        MixFloat(ref hash, nation.Treasury);
        if (nation.FirstWorkshopCompleted) MixText(ref hash, "first_workshop");
        if (nation.PolicyRates is { Count: > 0 } policyRates)
        {
            MixText(ref hash, "policy_rates_v1");
            Mix(ref hash, policyRates.Count);
            foreach (var entry in policyRates.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                MixText(ref hash, entry.Key.ToLowerInvariant());
                MixFloat(ref hash, entry.Value);
            }
        }
        Mix(ref hash, nation.DebtInitialized ? 1 : 0); Mix(ref hash, nation.DebtMechanicActive ? 1 : 0);
        MixFloat(ref hash, nation.PublicDebt); MixFloat(ref hash, nation.DebtArrears); MixFloat(ref hash, nation.PaymentArrears);
        MixFloat(ref hash, nation.CreditConfidence); MixFloat(ref hash, nation.DebtSpreadAnnual);
        MixFloat(ref hash, nation.DebtIssuedWeekly); MixFloat(ref hash, nation.DebtInterestWeekly);
        Mix(ref hash, nation.DebtMissedWeeks); Mix(ref hash, nation.DebtCrisisWeeks); Mix(ref hash, (int)nation.DebtCondition);
        Mix(ref hash, nation.DebtRestructuringProgress); Mix(ref hash, nation.DebtRestructuringLastDay);
        // Timed income penalties (IncomePenalties). A country carrying none adds no bytes, so
        // every campaign without one keeps the fingerprint it had before they existed.
        if (nation.IncomePenalties is { Count: > 0 } incomePenalties)
        {
            Mix(ref hash, -0x1C0);
            foreach (var penalty in incomePenalties)
            { MixFloat(ref hash, penalty.Share); Mix(ref hash, penalty.StartDay); Mix(ref hash, penalty.UntilDay); MixText(ref hash, penalty.Source); }
        }
    }

    private static void MixNationOutputSummary(Nation nation, ref ulong hash)
    {
        MixFloat(ref hash, nation.Gdp);
        MixFloat(ref hash, nation.WeeklyBalance);
        MixFloat(ref hash, nation.LivingOffset);
        if (nation.WeeklyCommodityValueAdded != 0f || nation.WeeklyServicesValueAdded != 0f || nation.WeeklyIntermediateBurn != 0f)
        {
            MixFloat(ref hash, nation.WeeklyCommodityValueAdded);
            MixFloat(ref hash, nation.WeeklyServicesValueAdded);
            MixFloat(ref hash, nation.WeeklyIntermediateBurn);
        }
        MixText(ref hash, nation.StartGovernment); MixText(ref hash, nation.StartIdeology);
        if (nation.Evolution is { } e)
        {
            MixText(ref hash, "state_evolution_v1");
            Mix(ref hash, e.HomeStates); Mix(ref hash, e.HomeSubjects); Mix(ref hash, e.HomeTechs);
            Mix(ref hash, e.WasSubject ? 1 : 0); MixText(ref hash, e.OpeningEra); MixText(ref hash, e.Founding);
            MixText(ref hash, e.Rule); MixText(ref hash, e.Pending); Mix(ref hash, e.Since); Mix(ref hash, e.BelowSince);
            MixText(ref hash, e.Government); MixText(ref hash, e.Ideology); MixText(ref hash, e.Era);
            Mix(ref hash, e.Subject ? 1 : 0); Mix(ref hash, e.Great ? 1 : 0);
            Mix(ref hash, e.States); Mix(ref hash, e.Subjects);
        }
        if (nation.Banner is { } banner)
        {
            MixText(ref hash, "flag_history_v1");
            MixText(ref hash, banner.Founding); MixText(ref hash, banner.OriginEra);
            MixText(ref hash, banner.OriginalGovernment); MixText(ref hash, banner.Government);
            MixText(ref hash, banner.AdoptionEra);
        }
        if (nation.ActiveProductionMethods is { Count: > 0 } methods)
        {
            MixText(ref hash, "production_methods_v1");
            Mix(ref hash, methods.Count);
            foreach (var entry in methods.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                MixText(ref hash, entry.Key.ToLowerInvariant());
                MixText(ref hash, entry.Value ?? "");
            }
        }
        if (nation.LastProductionMethodAiDay >= 0)
        {
            MixText(ref hash, "production_methods_ai_day");
            Mix(ref hash, nation.LastProductionMethodAiDay);
        }
        MixNationAmbitionsAndDirectives(nation, ref hash);
    }

    private static void MixNationAmbitionsAndDirectives(Nation nation, ref ulong hash)
    {
        if (nation.ActiveAmbitions is { Count: > 0 } active)
        {
            MixText(ref hash, "national_ambitions_active_v1");
            Mix(ref hash, active.Count);
            foreach (var slot in active.OrderBy(a => a.Id, StringComparer.OrdinalIgnoreCase))
            {
                MixText(ref hash, slot.Id ?? "");
                Mix(ref hash, slot.SelectedDay);
                MixFloat(ref hash, slot.BaselineValue);
                MixFloat(ref hash, slot.TargetValue);
                MixFloat(ref hash, slot.Progress);
            }
        }
        if (nation.CompletedAmbitions is { Count: > 0 } done)
        {
            MixText(ref hash, "national_ambitions_completed_v1");
            Mix(ref hash, done.Count);
            foreach (var id in done.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                MixText(ref hash, id ?? "");
        }
        if (nation.GoldenEraUntilDay >= 0 || nation.GoldenEraCount > 0)
        {
            MixText(ref hash, "golden_era_v1");
            Mix(ref hash, nation.GoldenEraUntilDay);
            Mix(ref hash, nation.GoldenEraCount);
        }
        if (nation.ActiveDirectives is { Count: > 0 } directives)
        {
            MixText(ref hash, "cabinet_directives_active_v1");
            Mix(ref hash, directives.Count);
            foreach (var dir in directives.OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase))
            {
                MixText(ref hash, dir.Id ?? "");
                Mix(ref hash, dir.StartedDay);
                Mix(ref hash, dir.UntilDay);
            }
        }
        if (nation.DirectiveCooldownUntilDay is { Count: > 0 } cooldowns)
        {
            MixText(ref hash, "cabinet_directives_cd_v1");
            Mix(ref hash, cooldowns.Count);
            foreach (var entry in cooldowns.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                MixText(ref hash, entry.Key.ToLowerInvariant());
                Mix(ref hash, entry.Value);
            }
        }
        if (nation.LastAmbitionAiDay >= 0)
        {
            MixText(ref hash, "national_ambitions_ai_day");
            Mix(ref hash, nation.LastAmbitionAiDay);
        }
    }

    private static void MixNationStockpiles(Nation nation, ref ulong hash)
    {
        if (nation.HasCustomStockpiles)
        {
            MixText(ref hash, "strategic_stockpiles");
            Mix(ref hash, nation.StockpilesSeeded ? 1 : 0);
            Mix(ref hash, nation.Stockpiles.Count);
            foreach (var entry in nation.Stockpiles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            { MixText(ref hash, entry.Key.ToLowerInvariant()); MixFloat(ref hash, entry.Value); }
        }
        if (nation.StockpileCoverage.Count > 0)
        {
            MixText(ref hash, "stockpile_coverage");
            foreach (var entry in nation.StockpileCoverage.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            { MixText(ref hash, entry.Key.ToLowerInvariant()); MixFloat(ref hash, entry.Value); }
        }
    }

    private static void MixStateEconomyAndLivelihood(ScenarioState state, ref ulong hash)
    {
        Mix(ref hash, state.Population); MixFloat(ref hash, state.StandardOfLiving); MixFloat(ref hash, state.Radicalism); MixFloat(ref hash, state.WarDamage);
        if (state.SowingAbsences != 0)
        { MixText(ref hash, "sowing_absences"); Mix(ref hash, state.SowingAbsences); }
        if (state is not { CivilianLevelSize: 0f, CivilianWorkshopUnits: 0f, CivilianWorkshopPaid: 0f })
        {
            MixText(ref hash, "civilian_level_size");
            MixFloat(ref hash, state.CivilianLevelSize);
            MixFloat(ref hash, state.CivilianWorkshopUnits);
            MixFloat(ref hash, state.CivilianWorkshopPaid);
        }
        MixFloat(ref hash, state.NonBuildingJobs); Mix(ref hash, state.LastHouseholdReviewDay); Mix(ref hash, state.ReviewBirths); Mix(ref hash, state.ReviewDeaths);
        MixFloat(ref hash, state.BasicNeedsCoverage); MixFloat(ref hash, state.EmploymentTarget); MixFloat(ref hash, state.LivelihoodStress);
        if (state.RegionalIntermediateBurn != 0f || state.RegionalValueAdded != 0f)
        {
            MixFloat(ref hash, state.RegionalIntermediateBurn); MixFloat(ref hash, state.RegionalValueAdded);
        }
        if (state.ReviewNetMigration != 0 || state.BrainDrainPressure != 0f)
        {
            MixText(ref hash, "state_migration"); Mix(ref hash, state.ReviewNetMigration); MixFloat(ref hash, state.BrainDrainPressure);
        }
    }

    /// <summary>
    /// The national stocks and the week's output factors (ProductionOutlet): next week's supply and
    /// next week's plants. Mixed only where there are any, so a world without them hashes as before.
    /// </summary>
    private static void MixOutletStocks(Campaign campaign, ref ulong hash)
    {
        var mixed = false;
        foreach (var nation in campaign.Nations.OrderBy(n => n.Id))
            foreach (var quote in nation.Market.Values.OrderBy(q => (int)q.Commodity))
            {
                if (quote.Stock == 0f && quote.Outlet == 0f && quote.Drawn == 0f) continue;
                if (!mixed) { MixText(ref hash, "outlet_stocks_v1"); mixed = true; }
                Mix(ref hash, nation.Id); Mix(ref hash, (int)quote.Commodity);
                MixFloat(ref hash, quote.Stock); MixFloat(ref hash, quote.Outlet); MixFloat(ref hash, quote.Drawn);
            }
    }

    private static void MixTradeAttribution(Campaign campaign, ref ulong hash)
    {
        // Previous-market attribution is input to supply diplomacy between weekly
        // settlements. An unknown legacy week adds no bytes; a known (even empty)
        // week and its original summation order are authoritative campaign state.
        if (campaign.TradeRoutesDay >= 0 || campaign.TradeRoutes.Count > 0)
        {
            MixText(ref hash, "trade_attribution_v1"); Mix(ref hash, campaign.TradeRoutesDay);
            Mix(ref hash, campaign.TradeRoutes.Count);
            foreach (var route in campaign.TradeRoutes)
            {
                Mix(ref hash, route.SellerId); Mix(ref hash, route.BuyerId); Mix(ref hash, (int)route.Commodity);
                MixFloat(ref hash, route.Volume); MixFloat(ref hash, route.Value);
            }
            // The week's imports that came in under a tariff cut: they set next week's markup and
            // this week's duty. Mixed only where there were any.
            foreach (var nation in campaign.Nations.OrderBy(n => n.Id))
                foreach (var quote in nation.Market.Values.OrderBy(q => (int)q.Commodity))
                    if (quote.Relieved != 0f) { Mix(ref hash, nation.Id); Mix(ref hash, (int)quote.Commodity); MixFloat(ref hash, quote.Relieved); }
        }
    }
}
