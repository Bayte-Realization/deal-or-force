using System;
using System.Collections.Generic;
using Native = DealOrForce.Simulation.Kernels.NativeDiplomacyKernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    internal readonly record struct WeeklyPolicy(bool IdentityOn, bool IntelligenceOn, int StandingMultiMask);

    /// <summary>
    /// Workers share this table until the parallel pass joins. Offers changed
    /// during the serial commit take the live, single-pair path instead.
    /// </summary>
    internal sealed class AiDiplomacyScanTable
    {
        private const int MaxSlots = 1_048_576;
        private readonly record struct Revisions
        {
            private readonly int _day, _owners, _wars, _count, _strategy, _alliances, _protectors;

            internal Revisions(Campaign campaign)
            {
                _day = campaign.ElapsedDays;
                _owners = campaign.OwnershipRevision;
                _wars = campaign.WarRevision;
                _count = campaign.Nations.Count;
                _strategy = campaign.StrategicRevision;
                _alliances = DiplomaticRelation.AllianceStanceVersion;
                _protectors = DiplomaticRelation.ProtectorMutationVersion;
            }
        }

        private Revisions _built;
        private WeeklyPolicy _rules;
        private HashSet<int> _greatPowers;
        private readonly Dictionary<string, int> FaithCodes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> CultureCodes = new(StringComparer.OrdinalIgnoreCase);
        private bool[] _populated = Array.Empty<bool>();
        internal Native.AiDipPolicy Policy;
        internal Native.AiDipCountry[] Countries = Array.Empty<Native.AiDipCountry>();
        internal int Slots { get; private set; }
        internal bool ImagesOn { get; private set; }

        internal bool CanScore(int id) => (uint)id < (uint)Slots && _populated[id] &&
            (Policy.Today <= 365 || Countries[id].Tag != 0u);

        internal bool IsFresh(Campaign campaign, WeeklyPolicy rules) =>
            Slots > 0 && _rules == rules && _built == new Revisions(campaign);

        internal bool Prepare(Campaign campaign, WeeklyPolicy rules)
        {
            Slots = RequiredSlots(campaign);
            if (Slots == 0) return false;
            ResetTables();
            _rules = rules.StandingMultiMask >= 0 ? rules : rules with { StandingMultiMask = ComputeStandingMultiMask() };
            ImagesOn = SocialMemory.ImagesEnabled(campaign);
            _greatPowers = AllianceSystem.GreatPowers(campaign);
            Policy = CreatePolicy(campaign);
            var active = campaign.ActiveNations;
            for (int i = 0; i < active.Count; i++) PopulateCountry(campaign, active[i]);
            _built = new Revisions(campaign);
            return true;
        }

        private static int RequiredSlots(Campaign campaign)
        {
            int length = campaign.Nations.Count;
            var active = campaign.ActiveNations;
            for (int i = 0; i < active.Count; i++)
            {
                int id = active[i].Id;
                if (id >= MaxSlots) return 0;
                if (id >= length) length = id + 1;
            }
            return length <= MaxSlots ? length : 0;
        }

        private void ResetTables()
        {
            if (Countries.Length < Slots)
            {
                int capacity = Math.Max(Slots, 256);
                Countries = new Native.AiDipCountry[capacity];
                _populated = new bool[capacity];
            }
            else Array.Clear(_populated, 0, Slots);
            FaithCodes.Clear();
            CultureCodes.Clear();
        }

        private Native.AiDipPolicy CreatePolicy(Campaign campaign)
        {
            var defines = campaign.Defines;
            var today = campaign.ElapsedDays;
            var regime = GeopoliticalCycle.CurrentEraRegime(campaign);
            uint polFlags = 0u;
            if (_rules.IdentityOn) polFlags |= Native.AiDipPolIdentityOn;
            if (ImagesOn) polFlags |= Native.AiDipPolImagesOn;
            if (defines.DiplomaticMissionsEnabled) polFlags |= Native.AiDipPolMissionsEnabled;
            return new Native.AiDipPolicy
            {
                Seed = unchecked((uint)campaign.Seed),
                Today = today,
                Year = today / 365,
                EraMode = GeopoliticalCycle.IsDetenteEra(campaign) ? 1 : (GeopoliticalCycle.IsFrictionEra(campaign) ? 2 : 0),
                StandingMultiMask = _rules.StandingMultiMask,
                Flags = polFlags,
                EraShift = GeopoliticalCycle.RealignmentShift(regime),
                IdeologyWeight = defines.IdeologyOpinionWeight,
                IdentityWeight = defines.IdentityOpinionWeight,
                SocialWeight = defines.SocialOpinionWeight,
                IntelError = defines.IntelEstimateError,
                IntelInspect = defines.IntelInspectStrength,
                IntelAssessDays = Math.Max(1, defines.IntelAssessmentDays),
                WitnessNearKm = defines.WitnessNearKm,
                WitnessRegionKm = defines.WitnessRegionKm,
                FearFarShare = M.Clamp01(defines.FearOfStrengthFarShare),
                TradeThreshold = defines.AiTradeThreshold,
                PactThreshold = defines.AiPactThreshold,
                AllianceThreshold = defines.AiAllianceThreshold,
                FriendshipThreshold = defines.AiFriendshipThreshold,
                EmbargoReconcileOp = defines.AiEmbargoReconcileOpinion,
                AidFriendshipThreshold = defines.AiAidFriendshipThreshold,
            };
        }

        private void PopulateCountry(Campaign campaign, Nation n)
        {
            if (n is null) return;
            var id = n.Id;
            if ((uint)id >= (uint)Slots) return;
            const float DegToRad = MathF.PI / 180f;
            var ideol = PoliticsCore.IdeologyOf(n);
            var latRad = n.CapitalLatitude * DegToRad;
            var lonRad = n.CapitalLongitude * DegToRad;
            Countries[id] = new Native.AiDipCountry
            {
                Tag = Native.PackAsciiTag(n.Tag),
                FaithCode = EncodeFaith(n.DeclaredReligion),
                CultureCode = EncodeCulture(n.DeclaredCulture),
                Flags = _greatPowers?.Contains(id) == true
                    ? Native.AiDipCountryGreatPower : 0u,
                Econ = ideol.Economic,
                Auth = ideol.Authority,
                LatRad = latRad,
                LonRad = lonRad,
                CosLat = MathF.Cos(latRad),
                CachedStrength = CachedStrength(campaign, n),
            };
            _populated[id] = true;
        }

        private int EncodeFaith(string religion)
        {
            if (string.IsNullOrEmpty(religion)) return 0;
            var canon = StateIdentity.CanonicalFaith(religion);
            var key = string.IsNullOrEmpty(canon) ? religion : canon;
            ref var code = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(FaithCodes, key, out var found);
            if (!found) code = FaithCodes.Count;
            return (string.IsNullOrWhiteSpace(religion) || StateIdentity.IsSecular(religion)) ? -code : code;
        }

        private int EncodeCulture(string culture)
        {
            if (string.IsNullOrEmpty(culture)) return 0;
            ref var code = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(CultureCodes, culture, out var found);
            if (!found) code = CultureCodes.Count;
            return code;
        }
    }

    internal static AiDiplomacyScanTable EnsureDipScanTable(Campaign campaign, WeeklyPolicy rules, bool forceRebuild = false)
    {
        if (!Kernels.NativeKernelsLoader.EnableAiPrecheck ||
            !Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapAiDiplomacyPrecheck))
            return null;
        var scan = TablesOf(campaign).DipScanTable ??= new AiDiplomacyScanTable();
        if (!forceRebuild && scan.IsFresh(campaign, rules)) return scan;
        return scan.Prepare(campaign, rules) ? scan : null;
    }
}
