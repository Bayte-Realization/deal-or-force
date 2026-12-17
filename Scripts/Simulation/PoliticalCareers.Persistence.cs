using System.Collections.Generic;
using System.IO;

namespace DealOrForce.Simulation;

public static partial class PoliticalCareers
{
    internal static Dictionary<int, PoliticalRoster> Capture(Campaign c) =>
        (Dictionary<int, PoliticalRoster>)SaveSnapshotCloner.CloneObject(c.PoliticalRosters);

    internal static void Restore(Campaign c, Dictionary<int, PoliticalRoster> saved)
    {
        if (saved is null) return;
        var records = c.Characters.Records;
        var ids = new HashSet<int>();
        foreach (var (nation, roster) in saved)
        {
            if (roster?.People is null) throw new InvalidDataException("Invalid political roster.");
            foreach (var p in roster.People)
            {
                if (p is null || (uint)p.Index >= (uint)records.Length || p.PersonId <= 0 ||
                    records[p.Index].CharacterId != p.PersonId || records[p.Index].NationId != nation ||
                    !ids.Add(p.PersonId) || p.Events is null || p.Events.Count > 8 ||
                    p.PartyId is null || p.Events.Exists(e => e is null))
                    throw new InvalidDataException("Invalid political career in the saved roster.");
            }
            if (roster.Mandate?.Audit is { } audit &&
                (!(audit.OpeningGdp > 0) || !(audit.OpeningPrincipal >= 0) ||
                 !float.IsFinite(audit.OpeningGdp + audit.OpeningPrincipal + audit.Paid + audit.Largest + audit.Limit) ||
                 audit.Paid < audit.Largest || audit.Largest < 0 || audit.Limit is < 0 or > 1 ||
                 audit.Period is < 1 or > 180 || audit.SourceId < -1 ||
                 (audit.SourceId >= 0 && (audit.SourceId == nation || audit.SourceDay < 0 || audit.Limit <= 0))))
                throw new InvalidDataException("Invalid debt repayment audit.");
            if (roster.Mandate?.Example is { } example &&
                (example.PublishedDay < 0 || example.Adopted < 0 || example.Before <= example.After ||
                 example.After < 0 || example.LargestShare is <= 0 or > 1 ||
                 !float.IsFinite(example.Before + example.After + example.LargestShare)))
                throw new InvalidDataException("Invalid public debt example.");
            if (roster.Mandate?.JobsAudit is { } jobs &&
                (roster.Mandate.Goal != "jobs" || jobs.SourceId < -1 || jobs.ImportedKind is null ||
                 jobs.Kind is null || jobs.StateId is null || jobs.FinishedDay < -1 ||
                 jobs.SourceId == -1 && (jobs.SourceDay != -1 || jobs.ImportedDay != -1 ||
                     jobs.ImportedKind.Length != 0 || jobs.Redirected) ||
                 jobs.SourceId >= 0 && (jobs.SourceId == nation || jobs.SourceDay < 0 ||
                     jobs.SourceDay > jobs.ImportedDay || jobs.ImportedDay < roster.Mandate.StartDay ||
                     jobs.ImportedDay >= roster.Mandate.DueDay || jobs.ImportedKind.Length == 0) ||
                 jobs.FinishedDay >= 0 && (jobs.FinishedDay <= roster.Mandate.StartDay ||
                     jobs.FinishedDay >= roster.Mandate.DueDay || jobs.Region <= 0 ||
                     jobs.Level <= 0 || jobs.Kind.Length == 0) ||
                 !float.IsFinite(jobs.Before + jobs.Employed + jobs.OtherJobs) ||
                 jobs.Before is < 0 or >= 1 || jobs.Employed < 0 || jobs.OtherJobs < 0))
                throw new InvalidDataException("Invalid employment project audit.");
            if (roster.Mandate?.JobsExample is { } shared &&
                (shared.PublishedDay < 0 || shared.Adopted < 0 || shared.StateId is null ||
                 shared.Region <= 0 || shared.Level <= 0 || string.IsNullOrEmpty(shared.Kind) ||
                 !float.IsFinite(shared.Before + shared.After + shared.LocalGain) ||
                 shared.Before <= shared.After || shared.Before > 1 || shared.After < 0 ||
                 shared.LocalGain is <= 0 or > 1))
                throw new InvalidDataException("Invalid public employment example.");
            if (roster.Regional is { } desk)
            {
                if (desk.Regions is null || desk.Current is { } a &&
                    (!desk.Regions.ContainsKey(a.Region) || a.Deadline <= a.OpenDay ||
                     a.Ruling is null || a.Partner is null || !float.IsFinite(a.Target)))
                    throw new InvalidDataException("Invalid regional appeal in political roster.");
                foreach (var m in desk.Regions.Values)
                    if (m is null || m.Count is < 1 or > 6 || m.Jobs is not { Length: 6 } ||
                        m.StateId is null || m.LastOutcome is null || m.LastParty is null ||
                        !float.IsFinite(m.Memory) || !float.IsFinite(m.PreviousMemory) ||
                        System.Array.Exists(m.Jobs, x => !float.IsFinite(x)))
                        throw new InvalidDataException("Invalid regional employment history.");
            }
            if (ById(roster, roster.ExecutiveId) is null || ById(roster, roster.StateId) is null)
                throw new InvalidDataException("A political office has no recorded holder.");
        }
        c.PoliticalRosters = saved;
    }
}

public static partial class CampaignFingerprint
{
    private static void MixPoliticalCareers(Campaign c, ref ulong hash)
    {
        if (c.PoliticalRosters is not { } rosters) return;
        MixText(ref hash, "political_careers");
        var d = c.Defines;
        Mix(ref hash, d.RegionalPoliticsEnabled ? 1 : 0);
        Mix(ref hash, d.RegionalReviewDays);
        MixFloat(ref hash, d.RegionalJobShock);
        MixFloat(ref hash, d.RegionalJobsGap);
        Mix(ref hash, d.RegionalAnswerDays);
        Mix(ref hash, d.RegionalAgreementDays);
        Mix(ref hash, d.RegionalAppealPause);
        MixFloat(ref hash, d.RegionalReliefShare);
        MixFloat(ref hash, d.RegionalPactPoints);
        MixFloat(ref hash, d.RegionalElectoralWeight);
        MixFloat(ref hash, d.RegionalMonthlyRetention);
        MixFloat(ref hash, d.MandateSurplusShare);
        MixFloat(ref hash, d.MandateDebtCushion);
        MixFloat(ref hash, d.CareerKeptTrust);
        MixFloat(ref hash, d.CareerBrokenTrust);
        MixFloat(ref hash, d.CareerElectionSwing);
        Mix(ref hash, d.CareerRetirementAge);
        Mix(ref hash, d.CareerDefeatLimit);
        Mix(ref hash, d.PoliticalMandatesEnabled ? 1 : 0);
        Mix(ref hash, d.MandateDurationDays);
        Mix(ref hash, d.MandatePauseDays);
        MixFloat(ref hash, d.MandateOrganisationCost);
        MixFloat(ref hash, d.MandateKeptCohesion);
        MixFloat(ref hash, d.MandateBrokenCohesion);
        MixFloat(ref hash, d.MandateInflationStep);
        MixFloat(ref hash, d.MandateInflationFloor);
        MixFloat(ref hash, d.MandateDebtStep);
        MixFloat(ref hash, d.MandateJobsStep);
        MixFloat(ref hash, d.MandateAiInflation);
        MixFloat(ref hash, d.MandateAiDebt);
        MixFloat(ref hash, d.MandateAiJobs);
        MixFloat(ref hash, d.MandateRepaymentShare);
        MixFloat(ref hash, d.MandateJobsWeight);
        Mix(ref hash, d.DebtExamplesEnabled ? 1 : 0);
        Mix(ref hash, d.DebtExampleLifetimeDays);
        Mix(ref hash, d.DebtExamplePeriodDays);
        MixFloat(ref hash, d.DebtExampleMinPaidShare);
        MixFloat(ref hash, d.DebtExampleMaxPayment);
        if (d.JobsExamplesEnabled)
        {
            MixText(ref hash, "jobs_examples");
            Mix(ref hash, d.JobsExampleLifetimeDays);
        }
        Mix(ref hash, rosters.Count);
        foreach (var nation in c.Nations)
        {
            if (!rosters.TryGetValue(nation.Id, out var r)) continue;
            Mix(ref hash, nation.Id);
            Mix(ref hash, r.ExecutiveId);
            Mix(ref hash, r.StateId);
            Mix(ref hash, r.Serial);
            Mix(ref hash, r.People.Count);
            foreach (var p in r.People)
            {
                Mix(ref hash, p.PersonId);
                Mix(ref hash, p.Index);
                MixText(ref hash, p.Trait);
                MixText(ref hash, p.PartyId);
                Mix(ref hash, p.Terms);
                Mix(ref hash, p.Victories);
                Mix(ref hash, p.Defeats);
                Mix(ref hash, p.ConsecutiveLosses);
                Mix(ref hash, p.DaysServed);
                Mix(ref hash, p.TookOffice);
                Mix(ref hash, p.LeftOn);
                Mix(ref hash, p.Events.Count);
                foreach (var e in p.Events)
                {
                    Mix(ref hash, e.Day);
                    Mix(ref hash, e.Year);
                    MixText(ref hash, e.Kind);
                    MixText(ref hash, e.Goal);
                }
            }
            PoliticalMandates.WriteFingerprint(ref hash, r.Mandate);
            MixRegionalDesk(ref hash, r.Regional);
        }
    }
}
