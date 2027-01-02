// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class DiplomaticRelation
{
    // Long campaigns keep past contacts, most without a loan, proposal or crisis.
    // These are the defaults both for reads and for a newly materialised record.
    // Only the public properties are part of JSON. Snapshot cloning must copy
    // this object and any contract or trade schedules reachable through it.
    internal sealed class Details
    {
        public int GuaranteeBrokenBy = -1;
        public int RivalShiftDay = -9999;
        public int RivalShiftPaperBy = -1;
        public int RivalShiftPaperDay = -9999;
        public string RivalShiftReason = "";

        public int CrisisOpenedDay = -1;

        public int AllianceOfferedBy;
        public int AllianceOfferedDay = -9999;
        public int AllianceRefusedDay = -9999;
        public int AllianceSinceDay = -9999;
        public float AllianceCohesion = 0.75f;
        public int AllianceAssessmentDay = -9999;
        public int AllianceStrainedDays;
        public int AllianceReaffirmedDay = -9999;
        public string AllianceProgram = "";
        public int AllianceProgramSponsor = -1;
        public int AllianceProgramStarted = -1;
        public int AllianceProgramLastPaid = -1;
        public int AllianceProgramDuration;
        public int AllianceProgramPaidWeeks;
        public float AllianceProgramWeeklyCost;
        public float AllianceProgramTrustBudget;
        public bool AllianceProgramRelief;
        public int AllianceProgramPausedDay = -1;
        public int SubmissionAskedDay = -9999;
        public int AgreementRefusedDay = -9999;
        public int AgreementOfferedBy = -1;
        public AgreementKind AgreementOfferedKind = AgreementKind.TradeAgreement;
        public int AgreementOfferedDay = -9999;
        public int AgreementLapsedBy = -1;
        public int AgreementLapsedDay = -9999;
        public int AidSentDay = -9999;

        public int DiplomaticActBy = -1;
        public int DiplomaticActDay = -9999;
        public int DiplomaticActKind = -1;

        public int LoanLender = -1;
        public float LoanOutstanding;
        public float LoanWeekly;
        public int LoanMissedWeeks;
        public ContractSchedule Schedule;

        public float GrievanceA;
        public float GrievanceB;
        public int TensionStage;
        public int TensionStageDay = -9999;
        public int QuarrelRefusalDay;
        public int QuarrelClaimDay;
        public int QuarrelRivalDay;
        public int QuarrelBorderDay;
        public int LastIncidentDay = -9999;
        public string LastIncident = "";
        public int LastIncidentBy = -1;
        public float ClashLosses;
        public float TensionBaseline;
        public float TensionAnchor = -1f;
        public int TalksBy = -1;
        public int TalksUntilDay = -1;
        public int LastTalksDay = -9999;
        public int MediatorId = -1;
        public int LastMediationDay = -9999;
        public int InterveningPowerId = -1;
        public int InterventionTargetId = -1;
        public int InterventionUntilDay = -1;

        public int GuaranteeRequestedBy = -1;
        public int GuaranteeRequestedDay = -9999;

        public int MilitaryAccessRequestedBy = -1;
        public int MilitaryAccessRequestedDay = -9999;

        public TradeTerms Trade;
        public TradeTerms AgreementOfferedTrade;
    }

    private static readonly Details Defaults = new();
    internal Details _details;
    private Details CurrentDetails => _details ?? Defaults;
    private Details WritableDetails => _details ??= new Details();

    // Loading an explicit default or resetting an untouched pair must stay allocation-free.
    private bool NeedsDetails<T>(T value, T initial) =>
        _details is not null || !EqualityComparer<T>.Default.Equals(value, initial);

    private bool NeedsDetails(float value, float initial) =>
        _details is not null || BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(initial);
}
