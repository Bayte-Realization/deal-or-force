namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public int UnionAiReviewDays { get; set; } = 75;
    public int UnionAiEarliestDay { get; set; } = 180;
    public float UnionAiMinimumOwnedShare { get; set; } = .30f;
    public float UnionAiTreasuryReserveShare { get; set; } = .12f;
    public int UnionConsentDays { get; set; } = 730;
    public int UnionInvitationCooldownDays { get; set; } = 365;
    public int UnionInvitationExpiryDays { get; set; } = 60;
    public float UnionMinimumOpinion { get; set; } = 50f;
    public float UnionAiAcceptance { get; set; } = 62f;
    public float UnionMinimumPartnerStability { get; set; } = .55f;
    /// <summary>
    /// A subject of the founder, or of a partner in the union, goes in with its overlord unless its
    /// liberty desire has reached this - by default the point at which it rises for its independence.
    /// </summary>
    public float UnionMaximumSubjectLiberty { get; set; } = .60f;
    public float UnionCultureWeight { get; set; } = 30f;
    public float UnionOpinionWeight { get; set; } = .45f;
    public float UnionAllianceWeight { get; set; } = 20f;
    public float UnionTradeAgreementWeight { get; set; } = 10f;
    public float UnionGovernmentWeight { get; set; } = 8f;
    public float UnionIdeologyWeight { get; set; } = 7f;
    public float UnionSubjectLoyaltyWeight { get; set; } = 20f;
    public float UnionStabilityWeight { get; set; } = 30f;
    public float UnionStabilityBaseline { get; set; } = .65f;
}
