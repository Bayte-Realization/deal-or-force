using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool ParliamentEnabled { get; set; } = true;
    public int ParliamentReviewDays { get; set; } = 30;
    public float ParliamentAntiWarThreshold { get; set; } = 0.40f;
    public float ParliamentPeaceMandateFatigue { get; set; } = 0.45f;
    public float ParliamentBudgetCutShare { get; set; } = 0.15f;
    public float ParliamentDiscontentStabilityPenalty { get; set; } = 0.015f;
}

public sealed class ParliamentState
{
    public float RulingBlocShare { get; set; } = 0.55f;
    public float OppositionShare { get; set; } = 0.35f;
    public float DovishShare { get; set; } = 0.10f;
    public bool PeaceMandateActive { get; set; }
    public int PeaceMandateDay { get; set; } = -1;
    public bool MilitaryBudgetCutActive { get; set; }
    public int LastReviewDay { get; set; } = -1;
    public float FactionDiscontent { get; set; }
    public string FavoredPortfolio { get; set; } = "";
    public string FavoredLawCategory { get; set; } = "";
}

public sealed partial class Nation
{
    public ParliamentState Parliament;
}

/// <summary>
/// Legislative balance of power, anti-war parliamentary coalitions, and factional lobbying.
/// In constitutional and representative governments, foreign and military decisions must
/// navigate legislative caucuses. When war exhaustion, debt, or casualty burdens mount,
/// the dovish anti-war caucus expands, enacting military spending restraints and forcing
/// peace mandates upon the executive.
/// </summary>
public static class ParliamentaryPolitics
{
    public static bool Enabled(Campaign campaign) => campaign?.Defines?.ParliamentEnabled == true &&
        campaign.FeatureEraOpen("parliament");

    /// <summary>
    /// Whether the country has a chamber: its form of government says <c>"parliament": true</c>
    /// (common/governments). Until step 3 of the parties design this was a list of five forms in
    /// the code; the data now holds the same five.
    /// </summary>
    public static bool Eligible(Nation nation)
    {
        if (nation is null || nation.Movement is not null || nation.Population <= 0) return false;
        return PoliticsCore.GovernmentOf(nation).Parliament;
    }

    public static void Review(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || !campaign.FeatureEraOpen("parliament")) return;
        if (!Eligible(nation))
        {
            if (nation.Parliament is not null)
            {
                nation.Parliament.PeaceMandateActive = false;
                nation.Parliament.MilitaryBudgetCutActive = false;
                nation.Parliament.LastReviewDay = -1;
            }
            return;
        }

        var p = nation.Parliament ??= new ParliamentState();
        var approval = ElectoralPolitics.Approval(campaign, nation);
        var atWar = InLiveWar(campaign, nation.Id);
        // With elections from parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4; step 6) the
        // chamber is the seats: the government's bloc is the ruling party's and its partners' share,
        // the rest is the opposition, and the peace caucus never falls below the seats' own doves,
        // Σ seats · dovish of their ideologies, each sitting in the caucus from its own bloc. Fatigue,
        // debt and shortages still move it every review between elections, so the mandate of peace
        // works as it did: the members a war adds beyond the seats' doves leave the government's
        // benches (the opposition is against the government already), and at peace the caucus beyond
        // them is a share of the opposition, as before the seats.
        var seated = PartyPolitics.Seated(campaign, nation, out var government, out var governmentDoves, out var oppositionDoves);

        if (!atWar)
        {
            PeaceChamber(approval, seated, government, governmentDoves, oppositionDoves, out var dovish, out var ruling);
            p.DovishShare = dovish;
            p.RulingBlocShare = ruling;
            p.OppositionShare = Math.Max(0.05f, 1.0f - p.RulingBlocShare - p.DovishShare);
            p.PeaceMandateActive = false;
            p.PeaceMandateDay = -1;
            p.MilitaryBudgetCutActive = false;
        }
        else
        {
            var fatigue = WarWeariness.NationalFatigue(campaign, nation);
            var debtStress = nation.DebtCondition >= DebtCondition.Stressed ? 0.15f : 0f;
            var shortageStress = nation.ShortageIndex > 0.20f ? 0.15f : 0f;

            WarChamber(p.DovishShare, fatigue, debtStress, shortageStress, approval, seated, government, governmentDoves, oppositionDoves,
                out var dovish, out var ruling, out var opposition);
            p.DovishShare = dovish;
            p.RulingBlocShare = ruling;
            p.OppositionShare = opposition;

            p.MilitaryBudgetCutActive = p.DovishShare >= campaign.Defines.ParliamentAntiWarThreshold;

            if (MandateCalled(campaign.Defines, p.DovishShare, p.OppositionShare, fatigue))
            {
                if (!p.PeaceMandateActive)
                {
                    p.PeaceMandateActive = true;
                    p.PeaceMandateDay = campaign.ElapsedDays;
                    campaign.Chronicle.Record(campaign, "parliament_peace_mandate", nation.Id);
                }
            }
            else if (fatigue < 0.20f)
            {
                p.PeaceMandateActive = false;
                p.PeaceMandateDay = -1;
            }
        }

        // Factional lobbying priorities
        if (nation.PublicDebt / MathF.Max(0.01f, nation.Gdp) > 0.60f || nation.DebtCondition >= DebtCondition.Stressed)
        {
            p.FavoredPortfolio = "finance";
            p.FavoredLawCategory = "fiscal";
        }
        else if (atWar && p.DovishShare >= 0.35f)
        {
            p.FavoredPortfolio = "defense";
            p.FavoredLawCategory = "peace";
        }
        else if (nation.Stability < 0.45f || (nation.DomesticCrisis is not null && nation.DomesticCrisis.CoupPressure > 0.35f))
        {
            p.FavoredPortfolio = "interior";
            p.FavoredLawCategory = "rights";
        }
        else
        {
            p.FavoredPortfolio = "foreign";
            p.FavoredLawCategory = "trade";
        }

        p.FactionDiscontent = Math.Max(0f, p.FactionDiscontent - 0.02f);
        if (p.FactionDiscontent > 0.60f)
        {
            nation.Stability = Math.Clamp(nation.Stability - campaign.Defines.ParliamentDiscontentStabilityPenalty / 12f, EstateCouncil.Floor(campaign), 0.98f);
        }

        p.LastReviewDay = campaign.ElapsedDays;
        campaign.MarkStrategicChange();
        NationalModifiers.Invalidate(nation);
    }

    /// <summary>
    /// The chamber at peace: from the seats (step 6), the caucus a fifth of the opposition but never
    /// below the seats' doves; otherwise the government's bloc from approval and a fifth of the rest.
    /// </summary>
    internal static void PeaceChamber(float approval, bool seated, float government, float governmentDoves, float oppositionDoves,
        out float dovish, out float ruling)
    {
        if (seated)
        {
            dovish = Math.Clamp(Math.Max(Math.Clamp((1f - government) * 0.20f, 0.05f, 0.30f), governmentDoves + oppositionDoves), 0.05f, 0.88f);
            ruling = Math.Max(0f, SeatedRulingBloc(dovish, government, governmentDoves, oppositionDoves, war: false));
            return;
        }
        ruling = Math.Clamp(0.25f + approval * 0.55f, 0.20f, 0.85f);
        var remaining = 1.0f - ruling;
        dovish = Math.Clamp(remaining * 0.20f, 0.05f, 0.30f);
    }

    /// <summary>
    /// One review of the chamber at war: the caucus moves 65% of the way to its target (fatigue, debt
    /// and shortages; with seats, never below the seats' doves), the government's bloc is its seats'
    /// share (SeatedRulingBloc) or approval's of the rest, the opposition what is left.
    /// </summary>
    internal static void WarChamber(float dovish, float fatigue, float debtStress, float shortageStress, float approval,
        bool seated, float government, float governmentDoves, float oppositionDoves, out float nextDovish, out float ruling, out float opposition)
    {
        var targetDovish = Math.Clamp(0.12f + fatigue * 0.75f + debtStress + shortageStress, 0.05f, 0.88f);
        if (seated) targetDovish = Math.Clamp(Math.Max(targetDovish, governmentDoves + oppositionDoves), 0.05f, 0.88f);
        nextDovish = Math.Clamp(dovish + (targetDovish - dovish) * 0.65f, 0.05f, 0.88f);
        var rem = 1.0f - nextDovish;
        // A caucus above 85% leaves less than the usual 10% ruling floor plus
        // 5% opposition. Keep the anti-war vote and opposition reserve; the
        // ruling floor must fit the actual seats, not reverse Clamp's bounds.
        var rulingCeiling = rem - 0.05f;
        var rulingFloor = Math.Min(0.10f, rulingCeiling);
        var safeCeiling = Math.Max(rulingFloor, rulingCeiling);
        ruling = Math.Clamp(seated ? SeatedRulingBloc(nextDovish, government, governmentDoves, oppositionDoves, war: true) : rem * approval,
            rulingFloor, safeCeiling);
        opposition = Math.Max(0.05f, 1.0f - ruling - nextDovish);
    }

    /// <summary>Whether the chamber forces a peace mandate: a dovish majority, or the caucus and the opposition together at 65% once fatigue reaches ParliamentPeaceMandateFatigue.</summary>
    internal static bool MandateCalled(Defines d, float dovish, float opposition, float fatigue) =>
        dovish >= 0.50f || (dovish + opposition >= 0.65f && fatigue >= d.ParliamentPeaceMandateFatigue);

    /// <summary>
    /// The government's bloc of a chamber of seats with a peace caucus of <paramref name="caucus"/>:
    /// the government's seats less its own doves; a caucus smaller than the seats' doves (on its way
    /// to them) takes from each bloc by its doves, a larger one takes the rest from the government's
    /// benches at war and from the opposition's at peace. The opposition is what is left.
    /// </summary>
    internal static float SeatedRulingBloc(float caucus, float government, float governmentDoves, float oppositionDoves, bool war)
    {
        var doves = governmentDoves + oppositionDoves;
        if (caucus <= doves) return government - (doves > 0f ? caucus / doves : 0f) * governmentDoves;
        return government - governmentDoves - (war ? caucus - doves : 0f);
    }

    public static void Tick(Campaign campaign)
    {
        if (!Enabled(campaign)) return;
        var interval = Math.Max(1, campaign.Defines.ParliamentReviewDays);
        var reviewDay = campaign.ElapsedDays > 0 && campaign.ElapsedDays % interval == 19;

        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not null || nation.Population <= 0 || campaign.Fallen.Contains(nation.Id)) continue;
            if (reviewDay || nation.Parliament is null || nation.Parliament.LastReviewDay < 0)
            {
                Review(campaign, nation);
            }
        }
    }

    public static void AddTo(Dictionary<string, float> totals, Nation nation)
    {
        if (nation?.Parliament is null) return;
        if (nation.Parliament.MilitaryBudgetCutActive)
        {
            totals["reinforcement_rate"] = totals.GetValueOrDefault("reinforcement_rate") - 0.15f;
            totals["recruitment_speed"] = totals.GetValueOrDefault("recruitment_speed") - 0.10f;
        }
        if (nation.Parliament.PeaceMandateActive)
        {
            totals["war_support_weekly"] = totals.GetValueOrDefault("war_support_weekly") - 0.0005f;
        }
    }

    private static bool InLiveWar(Campaign campaign, int nationId)
    {
        var wars = Warfare.LiveWars(campaign);
        for (var i = 0; i < wars.Count; i++)
            if (!wars[i].Ended && wars[i].Involves(nationId)) return true;
        return false;
    }

    private static readonly Dictionary<string, float> AntiWarBudgetModifiers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["reinforcement_rate"] = -0.15f,
            ["recruitment_speed"] = -0.10f
        };

    private static readonly Dictionary<string, float> PeaceMandateModifiers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["war_support_weekly"] = -0.0005f
        };

    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation nation)
    {
        if (nation?.Parliament is null) yield break;

        if (nation.Parliament.MilitaryBudgetCutActive)
            yield return ("modifier.parliament_anti_war_budget", AntiWarBudgetModifiers);

        if (nation.Parliament.PeaceMandateActive)
            yield return ("modifier.parliament_peace_mandate", PeaceMandateModifiers);
    }

    public static void OnMinisterAppointed(Campaign campaign, Nation nation, string portfolio)
    {
        if (campaign is null || nation?.Parliament is null || string.IsNullOrEmpty(portfolio) ||
            !campaign.FeatureEraOpen("parliament")) return;
        if (string.Equals(portfolio, nation.Parliament.FavoredPortfolio, StringComparison.OrdinalIgnoreCase))
        {
            nation.Parliament.FactionDiscontent = Math.Max(0f, nation.Parliament.FactionDiscontent - 0.20f);
            nation.Stability = Math.Clamp(nation.Stability + 0.005f, 0f, 1f);
            campaign.Chronicle.Record(campaign, "parliament_minister_supported", nation.Id, place: portfolio);
        }
        else if (nation.Parliament.DovishShare > 0.40f && string.Equals(portfolio, "defense", StringComparison.OrdinalIgnoreCase))
        {
            // Hawkish defense appointment against dovish legislature increases parliamentary friction
            nation.Parliament.FactionDiscontent = Math.Min(1f, nation.Parliament.FactionDiscontent + 0.15f);
        }
    }

    public static void OnLawAdopted(Campaign campaign, Nation nation, PoliticalPolicy policy)
    {
        if (campaign is null || nation?.Parliament is null || policy is null || !campaign.FeatureEraOpen("parliament")) return;
        if (MatchesFavoredLawCategory(policy.Category, nation.Parliament.FavoredLawCategory))
        {
            nation.Parliament.FactionDiscontent = Math.Max(0f, nation.Parliament.FactionDiscontent - 0.20f);
            nation.Stability = Math.Clamp(nation.Stability + 0.01f, 0f, 1f);
            campaign.Chronicle.Record(campaign, "parliament_law_supported", nation.Id, place: policy.Name);
        }
    }

    public static bool MatchesFavoredLawCategory(string policyCategory, string favored)
    {
        if (string.IsNullOrWhiteSpace(policyCategory) || string.IsNullOrWhiteSpace(favored)) return false;
        if (string.Equals(policyCategory, favored, StringComparison.OrdinalIgnoreCase)) return true;

        return favored.ToLowerInvariant() switch
        {
            "fiscal" => policyCategory.Equals("Fiscal mandate", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Currency regime", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Ownership regime", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Energy and climate", StringComparison.OrdinalIgnoreCase),
            "peace" => policyCategory.Equals("Military service", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Security mandate", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Post-conflict recovery", StringComparison.OrdinalIgnoreCase),
            "rights" => policyCategory.Equals("Civil rights", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Social guarantees", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Judiciary", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Media and press", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Labour relations", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Nationalities", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Local autonomy", StringComparison.OrdinalIgnoreCase),
            "trade" => policyCategory.Equals("Trade policy", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Industrial policy", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Migration", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Foreign stance", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Bilateral stance", StringComparison.OrdinalIgnoreCase)
                || policyCategory.Equals("Regional development", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}
