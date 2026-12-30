// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using ZLinq;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    internal sealed partial class CampaignSave
    {
        public static CampaignSave Capture(Campaign campaign, string modFingerprint) =>
            Capture(campaign, modFingerprint, includeRelations: true);

        // These phases only populate a fresh payload. Declaration order stays in
        // SaveSystem.cs so the disk, scenario and network serializers agree.
        internal static CampaignSave Capture(Campaign campaign, string modFingerprint, bool includeRelations)
        {
            campaign.Population.EnsureBound(campaign.States);
            campaign.Population.FlushExposedStates(campaign.States);
            var save = new CampaignSave
            {
                ModFingerprint = modFingerprint ?? "",
                ProvinceCount = campaign.ProvinceMap?.ProvinceCount ?? Math.Max(0, (campaign.ProvinceController?.Length ?? 1) - 1),
                Seed = campaign.Seed,
                ProductionUnitsSaved = true,
                HouseholdStaffingEnabled = campaign.HouseholdStaffingEnabled,
                RegionalJobsSaved = true,
                PrestigeSaved = true,
                ReintegrationRecoverySaved = true
            };
            save.CaptureScenario(campaign);
            save.CaptureWorldRules(campaign);
            save.CaptureEra(campaign);
            save.CaptureFeatures(campaign);
            save.CaptureSeats(campaign);
            save.CaptureForces(campaign);
            save.CaptureAgreements(campaign);
            save.CaptureAssistance(campaign);
            save.CaptureHistory(campaign, includeRelations);
            save.CaptureMap(campaign);
            return save;
        }

        private void CaptureScenario(Campaign campaign)
        {
            ScenarioId = campaign.ScenarioId;
            HistoryFolder = string.IsNullOrEmpty(campaign.HistoryFolder) || campaign.HistoryFolder == ScenarioHistory.BaseFolder
                ? null : campaign.HistoryFolder;
            InheritedIdentity = campaign.InheritedIdentity;
            OwnWorld = campaign.OwnWorld;
            ScenarioFlags = campaign.ScenarioFlags?.OrderBy(static flag => flag, StringComparer.Ordinal).ToList();
            MapId = MapCatalog.MapIdForProvinceCount(
                string.IsNullOrWhiteSpace(campaign.MapId) ? MapCatalog.StandardId : campaign.MapId, campaign.ProvinceMap?.ProvinceCount ?? 0);
            SkinOverlay = campaign.SkinOverlay ?? "";
            Calendar = campaign.Calendar is { IsDefault: false } calendar ? calendar.Clone() : null;
            ScenarioMeta = campaign.ScenarioMeta is { IsEmpty: false } meta ? meta.Clone() : null;
            RestrictedFeatures = campaign.RestrictedFeatures is { Count: > 0 }
                ? campaign.RestrictedFeatures.AsValueEnumerable().OrderBy(static id => id, StringComparer.OrdinalIgnoreCase).ToList()
                : null;
        }

        private void CaptureWorldRules(Campaign campaign)
        {
            GrandProjects = campaign.GrandProjects.Count > 0 ? global::DealOrForce.Simulation.GrandProjects.CaptureSave(campaign) : null;
            NextGrandProjectId = campaign.GrandProjects.Count > 0 || campaign.NextGrandProjectId > 1 ? campaign.NextGrandProjectId : 0;
            WorldSituations = campaign.WorldSituations.Count > 0 ? global::DealOrForce.Simulation.WorldSituations.CaptureSave(campaign) : null;
            NextSituationId = campaign.WorldSituations.Count > 0 || campaign.NextSituationId > 1 ? campaign.NextSituationId : 0;
            StringTable = campaign.Population.IsBound
                ? campaign.Population.BuildSaveStringTable(campaign.Nations)
                : SaveStringTable.BuildForStates(campaign.States, campaign.Nations);
            if (campaign.ScenarioId != "2024")
            {
                ScenarioRules = DefinesLayers.ForSave(campaign);
                return;
            }

            // Old 2024 saves inherit the scenario defaults, with sparse switches.
            CaptureSubjectReview(campaign);
            if (campaign.Defines.SecondaryIndustryEnabled) SecondaryIndustryActive = true;
            if (campaign.Defines.AiBuildExportMines) ExportMinesActive = true;
            if (ServicePool.Enabled(campaign)) ServicePoolActive = true;
            ServicePoolRules = ServiceRules.Overrides(campaign);
            AcceptanceMemoryYears = AcceptanceMemory.SaveOverride(campaign);
        }

        private void CaptureEra(Campaign campaign)
        {
            ScenarioTerritories = new Dictionary<string, int[]>(campaign.ScenarioTerritories);
            Date = campaign.Date;
            ElapsedDays = campaign.ElapsedDays;
            ObserverMode = campaign.ObserverMode;
            Curse = campaign.Curse.Length > 0 ? campaign.Curse : null;
            CurseDay = campaign.CurseDay;
            CurseDrowned = campaign.CurseDrowned;
            ModState = campaign.ModState.Export();
            ScheduledEvents = campaign.ScheduledEvents.Count > 0 ? campaign.ScheduledEvents.ToList() : null;
            EraNorms = campaign.EraNorms.ExportForSave();
            HistoricalEra = campaign.HistoricalEra?.Clock;
            EraJournal = campaign.HistoricalEra?.CaptureJournal();
            FreeEraProgression = campaign.HistoricalEra?.FreeProgression == true;
            CharacterPool = campaign.Characters.ExportForSave();
            PoliticalRosters = PoliticalCareers.Capture(campaign);
            JobsExampleLifetimeDays = campaign.PoliticalRosters is not null && campaign.Defines.JobsExamplesEnabled
                ? campaign.Defines.JobsExampleLifetimeDays : null;
            SchemaOverrides = campaign.EditorSchema.ExportForSave();
        }

        private void CaptureFeatures(Campaign campaign)
        {
            Settings = new(campaign.Settings);
            FeatureDefaults = new(campaign.Defines.Features);
            FeatureUnlocks = new(campaign.Defines.FeatureUnlocks);
            FeatureCommands = new(campaign.Defines.FeatureCommands);
            FeatureScreens = new(campaign.Defines.FeatureScreens);
            FeatureSystems = new(campaign.Defines.FeatureSystems);
            FeatureDefines = new(campaign.Defines.FeatureDefines);
            FeatureOverrides = new(campaign.FeatureOverrides);
        }

        private void CaptureSeats(Campaign campaign)
        {
            NoHumanAuthority = campaign.HumanSeats.Count == 0 && HasNoHumanNation(campaign.Nations);
            IsPaused = campaign.IsPaused;
            RandomState = campaign.Random.State;
            // -1: nobody is being looked at. 0 is a country, and the load would seat it.
            PlayerId = campaign.Player?.Id ?? -1;
            ActiveSeat = campaign.ActiveSeat;
            NextBattleId = campaign.NextBattleId;
            MapRevision = campaign.MapRevision;
            InitialDeploymentCompleted = campaign.InitialDeploymentCompleted;
            HumanSeats.AddRange(campaign.HumanSeats);
            PartyIdeologyOrder = campaign.PartyIdeologyOrder is { } partyOrder ? (string[])partyOrder.Clone() : null;
            SwayVersion = campaign.SwayVersion;
            SwayProgrammeOrder = ForeignSway.ProgrammeOrder();
        }

        private void CaptureForces(Campaign campaign)
        {
            Nations.AddRange(campaign.Nations);
            States.AddRange(campaign.States);
            PopulationSoaSnapshot = campaign.Population.CloneCompactDataOnly();
            Armies.AddRange(campaign.Armies);
            Recruitment.AddRange(campaign.Recruitment);
            NextRecruitmentId = campaign.NextRecruitmentId;
            SupportFormations.AddRange(campaign.SupportFormations);
            SupportOrders.AddRange(campaign.SupportOrders);
            NextSupportId = campaign.NextSupportId;
            ArmyGroups.AddRange(campaign.ArmyGroups);
            NextArmyGroupId = campaign.NextArmyGroupId;
            Fleets.AddRange(campaign.Fleets);
            Wars.AddRange(campaign.Wars);
            CivilWarBudget = CivilWarOutbreak.Budget(campaign).Copy(campaign.ElapsedDays);
        }

        private void CaptureAgreements(Campaign campaign)
        {
            Sponsorships.AddRange(campaign.Sponsorships);
            Organizations.AddRange(campaign.Organizations);
            DealOffers = CopyList(campaign.DealOffers, DealNegotiations.Copy);
            NextDealOfferId = campaign.NextDealOfferId;
            UltimatumPapers = CopyList(campaign.UltimatumPapers, Ultimatum.Copy);
            NextUltimatumId = campaign.NextUltimatumId;
            LandArrangements.AddRange(campaign.LandArrangements);
            SeaLifts.AddRange(campaign.SeaLifts);
            NextLandArrangementId = campaign.NextLandArrangementId;
            LeaseOffers.AddRange(campaign.LeaseOffers);
            NextLeaseOfferId = campaign.NextLeaseOfferId;
        }

        private void CaptureAssistance(Campaign campaign)
        {
            WorldLeverage = campaign.WorldLeverage;
            LastFinancialCrisisDay = campaign.LastFinancialCrisisDay;
            LastTacticalDoctrineDay = campaign.LastTacticalDoctrineDay;
            LastTacticalCourseDay = campaign.LastTacticalCourseDay;
            LastStrategicDoctrineDay = campaign.LastStrategicDoctrineDay;
            DefconLevel = campaign.DefconLevel;
            DefconDaysInStage = campaign.DefconDaysInStage;
            DefconPeakLevel = campaign.DefconPeakLevel;
            AssistanceRequests = CopyList(campaign.AssistanceRequests, ForeignAssistance.Copy);
            AssistanceCooldowns = CopyList(campaign.AssistanceCooldowns, ForeignAssistance.Copy);
            NextAssistanceRequestId = campaign.NextAssistanceRequestId;
            AssistanceLastTickDay = campaign.AssistanceLastTickDay;
            ArmsShipmentRequests = CopyList(campaign.ArmsShipmentRequests, global::DealOrForce.Simulation.ArmsShipmentRequests.Copy);
            ArmsShipmentCooldowns = CopyList(campaign.ArmsShipmentCooldowns, global::DealOrForce.Simulation.ArmsShipmentRequests.Copy);
            NextArmsShipmentRequestId = campaign.NextArmsShipmentRequestId;
            InterventionRequests = CopyList(campaign.InterventionRequests, WarInterventions.Copy);
            InterventionCooldowns = CopyList(campaign.InterventionCooldowns, WarInterventions.Copy);
            NextInterventionRequestId = campaign.NextInterventionRequestId;
        }

        private void CaptureHistory(Campaign campaign, bool includeRelations)
        {
            Homelands = CopyHomelands(campaign.Homelands);
            HomelandChanges = campaign.HomelandChanges;
            Fallen = SortedFallen(campaign.Fallen);
            NextOrganizationId = campaign.NextOrganizationId;
            NextSponsorshipId = campaign.NextSponsorshipId;
            Coalitions.AddRange(campaign.Coalitions);
            FrontLines.AddRange(campaign.FrontLines);
            NextFrontLineId = campaign.NextFrontLineId;
            Battles.AddRange(campaign.Battles);
            Construction.AddRange(campaign.Construction);
            PendingEvents.AddRange(campaign.PendingEvents);
            Chronicle.AddRange(campaign.Chronicle.Entries);
            ChronicleHandovers = WorldChronicle.CaptureHandovers(Chronicle);
            DeferredDecisions = campaign.DeferredDecisions.Capture();
            Chapters = campaign.Chronicle.ExportChapters();
            MapTimeline = campaign.MapTimeline.Export();
            ActiveVacancies = campaign.ActiveOrder.Snapshot();
            DormantVacancies = campaign.DormantOrder.Snapshot();
            if (includeRelations) Relations = AllRelations(campaign);
            TradeRoutesDay = campaign.TradeRoutesDay;
            TradeRoutes = CopyTradeRoutes(campaign.TradeRoutes);
            History = campaign.History.Export();
            GoodIds = CommodityIdTable();
            BuildingIds = BuildingIdTable();
        }

        private void CaptureMap(Campaign campaign)
        {
            ProvinceController = CopyArray(campaign.ProvinceController);
            ProvinceOccupation = CopyArray(campaign.ProvinceOccupation);
            DestroyedProvinces.UnionWith(campaign.DestroyedProvinces);
            CrossoverScars.UnionWith(campaign.CrossoverScars);
            CrossoverWorks = CopyCrossoverWorks(campaign.CrossoverWorks);
            CrossoverImpacts.AddRange(campaign.CrossoverImpacts);
            ProvinceOwner = CopyArray(campaign.ProvinceMap?.ProvinceToNation);
            ProvinceState = CopyArray(campaign.ProvinceMap?.ProvinceToState);
        }

        private static T[] CopyArray<T>(T[] data) => data is null ? Array.Empty<T>() : (T[])data.Clone();
    }
}
