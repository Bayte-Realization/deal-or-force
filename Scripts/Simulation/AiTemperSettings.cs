using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How readily the computer's governments go to war: 1 is the game as tuned, 0.25 a world of
    /// cautious cabinets, 4 one of adventurers. It scales what a government expects a war to be
    /// worth (AiStatecraft.WarValue) - the gains up, the reasons for restraint down - so every
    /// rule behind a war still decides it, only the appetite moves. Set per campaign from the
    /// game options (ai_aggression), or by a mod in defines.
    /// </summary>
    public float AiAggression { get; set; } = 1f;

    /// <summary>
    /// How readily the computer's governments say yes: to a deal, a treaty, a peace offer, a plea
    /// to come into a war. 1 is the game as tuned; below it they are stubborn, above it pliable.
    /// Read through <see cref="AiTemper"/>, which every one of those answers asks.
    /// </summary>
    public float AiAgreeableness { get; set; } = 1f;
}

/// <summary>The two game-option dials on the computer's governments, read in one place.</summary>
public static class AiTemper
{
    /// <summary>
    /// The widest either dial goes: a quarter and four times the game as tuned are what the options
    /// offer (owner, 7 December 2026: "four times in both directions"); a mod's defines may go to a
    /// tenth. Below that a war's worth divided by the dial would be a number nobody tuned for.
    /// </summary>
    public const float DialMinimum = 0.1f, DialMaximum = 4f;

    /// <summary>
    /// How far one doubling (or halving) of the agreeableness dial moves an answer towards yes (or no):
    /// 200% goes a third of the way, 400% seven tenths - as 200% and the old 300% cap did before the
    /// range was widened - and 50% and 25% go as far the other way.
    /// </summary>
    private const float PullPerDoubling = 0.35f, PullCap = 0.7f;

    public static float Aggression(Campaign c) => M.Clamp(c?.Defines?.AiAggression ?? 1f, DialMinimum, DialMaximum);
    public static float Agreeableness(Campaign c) => M.Clamp(c?.Defines?.AiAgreeableness ?? 1f, DialMinimum, DialMaximum);

    /// <summary>
    /// A chance a game rule rolls once a week, scaled by the aggression dial and kept a chance: at
    /// 400% a mod's 30% would otherwise be 120%. At 100% it is the chance exactly, bit for bit.
    /// </summary>
    public static float Chance(Campaign c, float chance) => M.Clamp01(chance * Aggression(c));

    /// <summary>
    /// The dial as doublings: 2 is +1, 4 is +2, 0.5 is -1, 0.25 is -2, linear between powers of two
    /// (so between 100% and 200% the answer moves exactly as it did before the range was widened).
    /// Only +, -, * and / on purpose: a logarithm from the runtime may differ in its last bit between
    /// a PC and a phone, and two machines in one multiplayer campaign must reach the same answer.
    /// A dial and its reciprocal are the same distance apart, so 25% is as stubborn as 400% is pliable.
    /// </summary>
    internal static float Doublings(float dial)
    {
        if (!(dial > 0f)) return 0f;
        if (dial < 1f) return -Doublings(1f / dial);
        var whole = 0;
        while (dial >= 2f && whole < 16) { dial *= 0.5f; whole++; }
        return whole + (dial - 1f);
    }

    /// <summary>Share of the way to "yes" (above 1) or to "no" (below 1) the dial moves an answer.</summary>
    private static float Pull(Campaign c, out bool towardsYes)
    {
        var doublings = Doublings(Agreeableness(c));
        towardsYes = doublings > 0f;
        return M.Clamp(MathF.Abs(doublings) * PullPerDoubling, 0f, PullCap);
    }

    /// <summary>
    /// A willingness on the -1..1 scale the treaty and intervention answers use, moved by the
    /// agreeableness dial: pliable governments come part of the way towards yes, stubborn ones
    /// part of the way towards no. At 1 nothing moves. A sum already past yes (or past no) is left
    /// where it is: the old arithmetic pulled a willingness of 2 back to 1.65 for a pliable
    /// government and a -2 up to -1.3 for a stubborn one, the dial's opposite.
    /// </summary>
    public static float Willing(Campaign c, float willingness)
    {
        var pull = Pull(c, out var yes);
        return yes
            ? willingness + M.Max(0f, 1f - willingness) * pull
            : willingness - M.Max(0f, 1f + willingness) * pull;
    }

    /// <summary>The same on a 0-100 acceptance score (peace offers).</summary>
    public static float Accepting(Campaign c, float score)
    {
        var pull = Pull(c, out var yes);
        score = M.Clamp(score, 0f, 100f);
        return M.Clamp(yes ? score + (100f - score) * pull : score - score * pull, 0f, 100f);
    }

    /// <summary>
    /// Generational and era aggression modifier for a specific country (1f at day 0; 0.78..1.25 over
    /// decades and centuries) driven by deterministic FNV-1a historical drift and temperament.
    /// </summary>
    public static float EraAggressionModifier(Campaign c, Nation actor)
    {
        if (c is null || actor is null || c.ElapsedDays <= 0) return 1f;
        var bias = GeopoliticalCycle.GenerationalPivotBias(c, actor, 0xA661);
        var era = GeopoliticalCycle.CurrentEraRegime(c) switch
        {
            GlobalEraRegime.RevisionistTide => 0.10f,
            GlobalEraRegime.PostImperialTurbulence => 0.06f,
            GlobalEraRegime.MultipolarConcert => -0.09f,
            GlobalEraRegime.ArmedDetente => -0.04f,
            _ => 0f
        };
        var oppOffset = (AiTemperament.Of(c, actor).Opportunism - 0.5f) * 0.16f;
        return M.Clamp(1f + bias * 0.14f + era + oppOffset, 0.78f, 1.25f);
    }

    /// <summary>
    /// Pair- and era-modulated agreement willingness (-1..1), bent across seeded decades and
    /// centuries; at day 0 it is the willingness it was given.
    ///
    /// The willingness comes in already through the agreeableness dial (AgreementSystem.Willingness
    /// asks <see cref="Willing"/> for every government the computer plays), so the dial is not
    /// applied again here. It was: the one caller passed a dialled answer in, and at 400% a
    /// neutral government ended at 0.84 instead of 0.7 - the setting counted twice.
    /// </summary>
    public static float EraWilling(Campaign c, Nation actor, Nation other, float willingness)
    {
        if (c is null || actor is null || other is null || c.ElapsedDays <= 0) return willingness;
        var alignment = GeopoliticalCycle.BilateralRealignmentBias(c, actor, other);
        var foresightShift = (AiTemperament.Of(c, actor).Foresight - 0.5f) * 0.08f;
        return M.Clamp(willingness + alignment * 0.14f + foresightShift, -1f, 1f);
    }
}
