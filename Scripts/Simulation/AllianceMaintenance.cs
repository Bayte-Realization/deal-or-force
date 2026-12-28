using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;
using ReviewAction = DealOrForce.Simulation.Kernels.NativeAllianceReview.Action;
using Assessment = DealOrForce.Simulation.Kernels.NativeAllianceReview.Assessment;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool DynamicAlliances { get; set; } = true;
    public int AllianceReviewDays { get; set; } = 7;
    public int AllianceGraceDays { get; set; } = 90;
    public int AllianceRuptureDays { get; set; } = 56;
    public float AllianceCohesionResponse { get; set; } = 0.12f;
    public float AllianceRuptureCohesion { get; set; } = 0.32f;
    public int AllianceReaffirmDays { get; set; } = 90;
    public float AllianceReaffirmBoost { get; set; } = 0.18f;
}

/// <summary>Review existing promises, not willingness to sign a new one. No bloc-size penalty.</summary>
public static class AllianceMaintenance
{
    private static readonly ConditionalWeakTable<Campaign, AllianceReviewGraph> ReviewGraphs = new();

    public static float Target(Campaign c, DiplomaticRelation r, Breakdown why = null) =>
        Target(c, r, why, null);

    // Scratch belongs to one atomic review, not a day-stamped political cache.
    // Public/UI queries still read the full current world.
    internal static float Target(Campaign c, DiplomaticRelation r, Breakdown why, AllianceReviewGraph graph)
    {
        why?.Begin("Alliance cohesion", "share");
        var a = c.NationById(r.A); var b = c.NationById(r.B);
        if (a is null || b is null) return 0f;
        float total = 0f;
        void Term(string label, float value) { total += value; why?.Add(label, value); }
        Term("Existing commitment", 0.55f);
        var declaredPolicy = PoliticalPolicies.ForeignTrust(c, a, b) + PoliticalPolicies.ForeignTrust(c, b, a);
        if (declaredPolicy != 0) Term("Declared foreign policy", declaredPolicy);
        Term("Mutual opinion", M.Clamp(r.Opinion, -100f, 100f) * 0.004f);
        // The nearer of the old and the new course for a year after an election changed one (step 6).
        var ideologicalGap = PoliticsCore.SettledDistance(c, a, b);
        Term("Political differences", -ideologicalGap * 0.26f - (ideologicalGap >= 0.55f ? 0.12f : 0f));
        Term("Reputation risk", -M.Clamp(MathF.Max(a.Notoriety, b.Notoriety) / 100f, 0f, 1f) * 0.25f);
        var overstretch = MathF.Max(a.ImperialOverstretch, b.ImperialOverstretch);
        if (overstretch > 0.15f) Term("Imperial overstretch", -overstretch * 0.18f);
        if (OpinionSystem.Has(r, "refused_a_call")) Term("Refused call to arms", -0.22f);
        if (r.TradeAgreement) Term("Shared trade", 0.08f);
        if (r.NonAggressionPact) Term("Mutual assurances", 0.05f);
        if (r.EmbargoByA || r.EmbargoByB) Term("Sanctions against an ally", -0.35f);
        var fightingTogether = false;
        foreach (var w in graph?.Wars ?? Warfare.OpenWars(c))
            if (!w.Ended && w.Involves(a.Id) && w.Involves(b.Id) && !w.Opposes(a.Id, b.Id))
            {
                fightingTogether = true;
                break;
            }
        if (fightingTogether) Term("Fighting together", 0.2f);
        if (graph is not null && graph.Conflicts(c, a.Id, b.Id)) Term("Conflicting commitments", -0.25f);
        if (graph is null) foreach (var third in c.Nations)
        {
            var thirdId = third.Id;
            if (thirdId == a.Id || thirdId == b.Id) continue;
            var ar = CampaignDiplomacy.Peek(c, a.Id, thirdId);
            var br = CampaignDiplomacy.Peek(c, b.Id, thirdId);
            var aAllied = ar?.Stance == DiplomaticStance.Allied;
            var bAllied = br?.Stance == DiplomaticStance.Allied;
            if (!aAllied && !bAllied) continue;
            if ((aAllied && (br?.Stance == DiplomaticStance.Rival || CampaignDiplomacy.AtWar(c, b.Id, thirdId))) ||
                (bAllied && (ar?.Stance == DiplomaticStance.Rival || CampaignDiplomacy.AtWar(c, a.Id, thirdId))))
            { Term("Conflicting commitments", -0.25f); break; }
        }
        var result = M.Clamp(total, 0f, 0.98f);
        why?.Settle(result, "Bounded trust");
        return result;
    }

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    public static IEnumerable<int> TickStages(Campaign c) => TickStages(c, null);

    internal static IEnumerable<int> TickStages(Campaign c, AllianceReviewBatch batch)
    {
        if (!c.Defines.DynamicAlliances || !MechanicFeatures.SystemEnabled(c, nameof(AllianceMaintenance)))
        { AlliancePrograms.Pause(c); yield break; }
        if (batch is not null)
            foreach (var step in batch.Gather()) yield return step;

        // A payment may change both cohesion and the reasons for the
        // relationship's opinion. Take the decision inputs after it settles.
        if (batch?.Current == true) AlliancePrograms.Tick(c, batch.Programs);
        else AlliancePrograms.Tick(c);
        var security = batch?.Current == true ? batch.Security : null;
        int count = security is not null && batch.UseKernel ? batch.Kernel.Assess(c, security) : -1;
        if (count < 0)
        {
            foreach (var step in ReviewManaged(c, security)) yield return step;
            yield break;
        }
        for (int i = 0; i < count; i++)
        {
            yield return 0;
            var decision = batch.Kernel.AssessmentAt(i);
            long start = KernelTelemetry.Begin();
            Apply(c, batch.Security[decision.Row], decision, null);
            KernelTelemetry.EndApply(KernelId.AllianceReview, start);
        }
        if (count != 0) yield return 0;
    }

    private static IEnumerable<int> ReviewManaged(Campaign c, List<DiplomaticRelation> security)
    {
        int interval = Math.Max(1, c.Defines.AllianceReviewDays);
        var graph = ReviewGraphs.GetOrCreateValue(c);
        graph.Rebuild(c, interval, security);
        var due = graph.Due;
        if (due.Count == 0) yield break;
        if (due.Count > 1) due.Sort(static (x, y) => x.Key.CompareTo(y.Key));
        for (int i = 0; i < due.Count; i++)
        {
            yield return 0;
            var r = due[i].Relation;
            if (r.Stance != DiplomaticStance.Allied) continue;
            if (r.AllianceAssessmentDay < 0) { r.AllianceAssessmentDay = c.ElapsedDays; continue; }
            var decision = Assess(c, r, interval, Target(c, r, null, graph));
            Apply(c, r, decision, graph);
        }
        yield return 0;
    }

    internal static float ReviewedCohesion(Campaign c, DiplomaticRelation r, float target) =>
        r.AllianceAssessmentDay < 0 ? r.AllianceCohesion :
            Assess(c, r, Math.Max(1, c.Defines.AllianceReviewDays), target).Cohesion;

    private static Assessment Assess(Campaign c, DiplomaticRelation r, int interval, float target)
    {
        var d = c.Defines;
        float score = M.Clamp(r.AllianceCohesion + (target - r.AllianceCohesion) *
            M.Clamp(d.AllianceCohesionResponse, 0f, 1f), 0f, 1f);
        bool strained = score < d.AllianceRuptureCohesion;
        int days = strained ? r.AllianceStrainedDays + interval : 0;
        bool leave = strained && days >= Math.Max(interval, d.AllianceRuptureDays) &&
            c.ElapsedDays - r.AllianceSinceDay >= d.AllianceGraceDays;
        return new Assessment
        {
            Cohesion = score, StrainedDays = days,
            Action = leave ? ReviewAction.Rupture : strained ? ReviewAction.Strained : ReviewAction.Steady
        };
    }

    private static void Apply(Campaign c, DiplomaticRelation r, in Assessment result, AllianceReviewGraph graph)
    {
        r.AllianceAssessmentDay = c.ElapsedDays;
        if (result.Action == ReviewAction.First) return;
        bool wasStrained = r.AllianceStrainedDays > 0;
        bool strained = result.Action is ReviewAction.Strained or ReviewAction.Rupture;
        r.AllianceCohesion = result.Cohesion;
        r.AllianceStrainedDays = result.StrainedDays;
        if (strained && !wasStrained) c.Chronicle.Record(c, "alliance_strained", r.A, r.B);
        if (strained != wasStrained) c.MarkStrategicChange();
        if (result.Action != ReviewAction.Rupture) return;
        var a = c.NationById(r.A);
        var b = c.NationById(r.B);
        if (a is null || b is null || (a.IsHuman && b.IsHuman)) return;
        // A human never withdraws automatically. Their AI ally still can.
        var leaving = a.IsHuman ? b : a;
        var other = leaving.Id == a.Id ? b : a;
        if (AllianceSystem.Break(c, leaving, other, out _))
            graph?.Remove(leaving.Id, other.Id);
    }

    public static bool Reaffirm(Campaign c, Nation a, Nation b)
    {
        return AlliancePrograms.Start(c, a, b, "coordination");
    }
}

public sealed class ReaffirmAllianceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public string ProgramId { get; init; } = "coordination";
    public bool Cancel { get; init; }
    public void Apply(Campaign c)
    {
        if (!MechanicFeatures.Allows(c, this)) return;
        var a = c.NationById(IssuerId); var b = c.NationById(TargetId);
        if (Cancel) AlliancePrograms.Cancel(c, a, b);
        else AlliancePrograms.Start(c, a, b, ProgramId);
    }
}
