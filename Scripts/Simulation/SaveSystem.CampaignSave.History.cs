// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    internal sealed partial class CampaignSave
    {
        private void RestoreDiplomacyAndHistory(Campaign campaign, bool takeTables)
        {
            RestoreStrategicState(campaign);
            RestoreHomelands(campaign);
            RestoreChronicleAndTrade(campaign, takeTables);
            RestoreScenarioState(campaign);
            RestorePoliticalHistory(campaign);
            RestoreMapAndSeats(campaign);
            RestorePendingAssistance(campaign);
            RestoreMovementHistory(campaign);
        }

        private void RestoreStrategicState(Campaign campaign)
        {
            campaign.WorldLeverage = WorldLeverage;
            campaign.LastFinancialCrisisDay = LastFinancialCrisisDay;
            campaign.LastTacticalDoctrineDay = LastTacticalDoctrineDay;
            campaign.LastTacticalCourseDay = LastTacticalCourseDay;
            campaign.LastStrategicDoctrineDay = LastStrategicDoctrineDay;
            campaign.DefconLevel = DefconLevel > 0 ? DefconLevel : DefconFallback;
            campaign.DefconDaysInStage = DefconDaysInStage;
            campaign.DefconPeakLevel = DefconPeakLevel > 0 ? DefconPeakLevel : DefconFallback;
        }

        private void RestoreHomelands(Campaign campaign)
        {
            campaign.Homelands.Clear();
            campaign.HomelandChanges = HomelandChanges;
            if (Homelands is not null)
                foreach (var (id, regions) in Homelands) campaign.Homelands[id] = new List<int>(regions ?? new());
            campaign.Fallen.Clear();
            if (Fallen is not null) campaign.Fallen.UnionWith(Fallen);
        }

        private void RestoreChronicleAndTrade(Campaign campaign, bool takeTables)
        {
            campaign.Chronicle.Restore(Chronicle, ChronicleHandovers);
            campaign.Chronicle.RestoreChapters(Chapters);
            campaign.MapTimeline.Restore(MapTimeline);
            // Keep each table's saved iteration slots and invalidate both sets of readers.
            campaign.ActiveOrder.Restore(campaign.Relations, Relations, false, ActiveVacancies);
            campaign.RelationTableRevision++;
            campaign.RelationMoveRevision++;
            campaign.DormantOrder.Restore(campaign.DormantRelations, Relations, true, DormantVacancies);
            campaign.RelationTableRevision++;
            campaign.RelationMoveRevision++;
            TradeTermsLifecycle.Normalize(campaign);
            campaign.TradeRoutesDay = TradeRoutesDay;
            Replace(campaign.TradeRoutes, TradeRoutes);
            campaign.History.Restore(History, campaign.Defines, takeOwnership: takeTables);
            if (takeTables) History = null;
        }

        private void RestoreScenarioState(Campaign campaign)
        {
            campaign.ObserverMode = ObserverMode;
            campaign.Curse = Curse ?? "";
            campaign.CurseDay = CurseDay;
            campaign.CurseDrowned = CurseDrowned;
            campaign.ModState.Import(ModState);
            campaign.ScheduledEvents.Clear();
            if (ScheduledEvents is not null)
                foreach (var item in ScheduledEvents)
                    if (item is not null && !string.IsNullOrWhiteSpace(item.EventId)) campaign.ScheduledEvents.Add(item);
            campaign.EraNorms.RestoreFromSave(EraNorms);
            if (ScenarioRules is null)
            {
                RestoreSubjectReview(campaign.Defines);
                campaign.Defines.AiBuildExportMines = ExportMinesActive == true;
                campaign.Defines.SecondaryIndustryEnabled = SecondaryIndustryActive == true;
                campaign.Defines.RuralHouseholdPurchaseShare = 0f;
                campaign.Defines.ServicePoolEnabled = ServicePoolActive == true;
                // The legacy path also uses the growth and mobilisation coefficients.
                ServicePoolRules?.Restore(campaign.Defines);
                campaign.Defines.AcceptanceMemoryHalfLifeYears = AcceptanceMemoryYears ??
                    campaign.Defines.AcceptanceMemoryHalfLifeYears;
            }
        }

        private void RestorePoliticalHistory(Campaign campaign)
        {
            campaign.Characters.RestoreFromSave(CharacterPool);
            PoliticalCareers.Restore(campaign, PoliticalRosters);
            if (PoliticalRosters is not null)
            {
                campaign.Defines.JobsExamplesEnabled = JobsExampleLifetimeDays.HasValue;
                if (JobsExampleLifetimeDays is int lifetime)
                    campaign.Defines.JobsExampleLifetimeDays = lifetime;
            }
            campaign.EditorSchema.RestoreFromSave(SchemaOverrides);
            foreach (var (id, value) in Settings) campaign.Settings[id] = value;
        }

        private void RestoreMapAndSeats(Campaign campaign)
        {
            if (DestroyedProvinces is not null) campaign.DestroyedProvinces.UnionWith(DestroyedProvinces);
            if (CrossoverScars is not null) campaign.CrossoverScars.UnionWith(CrossoverScars);
            if (CrossoverWorks is not null)
                foreach (var work in CrossoverWorks) campaign.CrossoverWorks.Add(work.Copy());
            if (CrossoverImpacts is not null) campaign.CrossoverImpacts.AddRange(CrossoverImpacts);
            campaign.RestoreRuntimeState(Date, ElapsedDays, IsPaused, RandomState, PlayerId,
                HumanSeats, ActiveSeat, NextBattleId, MapRevision, InitialDeploymentCompleted,
                ProvinceController, ProvinceOccupation, ProvinceOwner, ProvinceState, NoHumanAuthority);
        }

        private void RestorePendingAssistance(Campaign campaign)
        {
            ForeignAssistance.Restore(campaign, AssistanceRequests, AssistanceCooldowns,
                NextAssistanceRequestId, AssistanceLastTickDay);
            global::DealOrForce.Simulation.ArmsShipmentRequests.Restore(campaign, ArmsShipmentRequests, ArmsShipmentCooldowns, NextArmsShipmentRequestId);
            WarInterventions.Restore(campaign, InterventionRequests, InterventionCooldowns, NextInterventionRequestId);
        }

        private void RestoreMovementHistory(Campaign campaign)
        {
            campaign.HistoricalEra = LateModernEra.Restore(campaign, HistoricalEra, FreeEraProgression);
            campaign.HistoricalEra?.RestoreJournal(EraJournal, campaign);
            campaign.DeferredDecisions.Restore(campaign, DeferredDecisions);
            if (EstateCouncil.BeforeMassPolitics(campaign)) ClearEarlyDesignations(campaign);
            campaign.CivilWarBudget = CivilWarBudget?.Copy(campaign.ElapsedDays) ??
                CivilWarBudgetState.FromLegacy(campaign);
            if (CivilWarBudget is null) CivilWarOutbreak.RestoreMilitaryCoupMemory(campaign);
            MovementMethods.RestoreCrackdowns(campaign);
        }

        // Old early saves could inherit modern sanctions on exiled courts.
        private static void ClearEarlyDesignations(Campaign campaign)
        {
            foreach (var country in campaign.Nations)
            {
                if (country.Movement is not { DesignatedBy.Count: > 0 } movement) continue;
                movement.DesignatedBy.Clear();
                movement.LastReport = "";
            }
        }
    }
}
