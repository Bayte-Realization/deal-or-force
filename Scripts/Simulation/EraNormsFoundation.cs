using System;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    /// <summary>
    /// Optional historical era-norm state (13 interpolated multipliers across 1619-2024).
    /// Disabled by default so untouched 2024 campaigns retain exact baseline behavior and fingerprints.
    /// </summary>
    public readonly EraNormsState EraNorms = new();
}

/// <summary>
/// Zero-GC snapshot of all 13 historical societal/military era-norm multipliers
/// matching <c>game/scenarios/_eras/modern_history/content/common/eras/95_era_norms.json</c>.
/// </summary>
public readonly struct EraNormsSnapshot
{
    public readonly float RuralSupplyMult;
    public readonly float FrontSpreadWeight;
    public readonly float EntrenchFortMult;
    public readonly float ConscriptPopCap;
    public readonly float BrigadeUpkeepMult;
    public readonly float AnnexInfamyMult;
    public readonly float SponsorshipMult;
    public readonly float CasualtyConsentHit;
    public readonly float TradeDistFriction;
    public readonly float SanctionPainMult;
    public readonly float LiteracyDriftRate;
    public readonly float UrbanMigrationMult;
    public readonly float NukeDeterrenceMult;

    public EraNormsSnapshot(
        float ruralSupplyMult,
        float frontSpreadWeight,
        float entrenchFortMult,
        float conscriptPopCap,
        float brigadeUpkeepMult,
        float annexInfamyMult,
        float sponsorshipMult,
        float casualtyConsentHit,
        float tradeDistFriction,
        float sanctionPainMult,
        float literacyDriftRate,
        float urbanMigrationMult,
        float nukeDeterrenceMult)
    {
        RuralSupplyMult = ruralSupplyMult;
        FrontSpreadWeight = frontSpreadWeight;
        EntrenchFortMult = entrenchFortMult;
        ConscriptPopCap = conscriptPopCap;
        BrigadeUpkeepMult = brigadeUpkeepMult;
        AnnexInfamyMult = annexInfamyMult;
        SponsorshipMult = sponsorshipMult;
        CasualtyConsentHit = casualtyConsentHit;
        TradeDistFriction = tradeDistFriction;
        SanctionPainMult = sanctionPainMult;
        LiteracyDriftRate = literacyDriftRate;
        UrbanMigrationMult = urbanMigrationMult;
        NukeDeterrenceMult = nukeDeterrenceMult;
    }

    public static EraNormsSnapshot Neutral2024 => new(
        ruralSupplyMult: 1.00f,
        frontSpreadWeight: 1.00f,
        entrenchFortMult: 1.00f,
        conscriptPopCap: 0.045f,
        brigadeUpkeepMult: 1.00f,
        annexInfamyMult: 1.60f,
        sponsorshipMult: 1.35f,
        casualtyConsentHit: 1.30f,
        tradeDistFriction: 0.65f,
        sanctionPainMult: 1.25f,
        literacyDriftRate: 1.00f,
        urbanMigrationMult: 1.00f,
        nukeDeterrenceMult: 1.00f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EraNormsSnapshot Lerp(in EraNormsSnapshot a, in EraNormsSnapshot b, float t)
    {
        var u = Math.Clamp(t, 0f, 1f);
        var inv = 1f - u;
        return new EraNormsSnapshot(
            a.RuralSupplyMult * inv + b.RuralSupplyMult * u,
            a.FrontSpreadWeight * inv + b.FrontSpreadWeight * u,
            a.EntrenchFortMult * inv + b.EntrenchFortMult * u,
            a.ConscriptPopCap * inv + b.ConscriptPopCap * u,
            a.BrigadeUpkeepMult * inv + b.BrigadeUpkeepMult * u,
            a.AnnexInfamyMult * inv + b.AnnexInfamyMult * u,
            a.SponsorshipMult * inv + b.SponsorshipMult * u,
            a.CasualtyConsentHit * inv + b.CasualtyConsentHit * u,
            a.TradeDistFriction * inv + b.TradeDistFriction * u,
            a.SanctionPainMult * inv + b.SanctionPainMult * u,
            a.LiteracyDriftRate * inv + b.LiteracyDriftRate * u,
            a.UrbanMigrationMult * inv + b.UrbanMigrationMult * u,
            a.NukeDeterrenceMult * inv + b.NukeDeterrenceMult * u);
    }
}

public sealed class EraNormsSaveData
{
    public bool Active { get; set; }
    public float AnchorYear { get; set; } = 2024f;
    public bool SmoothstepCurve { get; set; }
    public bool FollowCalendar { get; set; } = true;
    public float BlendFromYear { get; set; } = 2024f;
    public float BlendToYear { get; set; } = 2024f;
    public int BlendStartDay { get; set; } = -1;
    public int BlendDurationDays { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[] CustomMultipliers { get; set; }
}

/// <summary>
/// Data-oriented era norm state + interpolator across canonical anchors [1619, 1854, 1914, 1946, 1986, 2024].
/// Neutral/disabled by default so baseline 2024 saves, ticks, and fingerprints remain clean.
/// </summary>
public sealed class EraNormsState
{
    public const int AnchorCount = 6;
    public const int MultiplierCount = 13;

    private static readonly float[] AnchorYears = { 1619f, 1854f, 1914f, 1946f, 1986f, 2024f };
    private static readonly EraNormsSnapshot[] Anchors =
    {
        // era_1619 (confessional)
        new(0.25f, 0.10f, 1.85f, 0.012f, 1.65f, 0.35f, 0.45f, 0.25f, 2.40f, 0.20f, 0.15f, 0.20f, 0.00f),
        // era_1854 (industrial)
        new(0.55f, 0.35f, 1.35f, 0.035f, 1.25f, 0.55f, 0.65f, 0.55f, 1.45f, 0.45f, 0.65f, 0.75f, 0.00f),
        // era_1914 (total_war)
        new(0.85f, 0.90f, 1.95f, 0.120f, 0.95f, 0.80f, 0.85f, 0.80f, 1.05f, 0.80f, 0.95f, 1.05f, 0.00f),
        // era_1946 (cold_war)
        new(0.95f, 0.95f, 1.20f, 0.085f, 1.00f, 1.35f, 1.40f, 0.95f, 0.90f, 0.95f, 1.15f, 1.20f, 0.85f),
        // era_1986 (late_cold_war)
        new(1.00f, 1.00f, 1.05f, 0.060f, 1.00f, 1.50f, 1.55f, 1.15f, 0.75f, 1.10f, 1.10f, 1.10f, 1.15f),
        // era_2024 (multipolar)
        new(1.00f, 1.00f, 1.00f, 0.045f, 1.00f, 1.60f, 1.35f, 1.30f, 0.65f, 1.25f, 1.00f, 1.00f, 1.00f),
    };

    private bool _active;
    private float _anchorYear = 2024f;
    private bool _smoothstepCurve;
    private bool _followCalendar = true;
    private float _blendFromYear = 2024f;
    private float _blendToYear = 2024f;
    private int _blendStartDay = -1;
    private int _blendDurationDays;
    private float[] _customMultipliers;

    public bool Active => _active;
    public float AnchorYear => _anchorYear;

    public static EraNormsSnapshot EvaluateAtYear(float fractionalYear, bool smoothstep = false)
    {
        if (fractionalYear <= AnchorYears[0]) return Anchors[0];
        if (fractionalYear >= AnchorYears[AnchorCount - 1]) return Anchors[AnchorCount - 1];

        for (var i = 0; i < AnchorCount - 1; i++)
        {
            var y0 = AnchorYears[i];
            var y1 = AnchorYears[i + 1];
            if (fractionalYear <= y1)
            {
                var t = (fractionalYear - y0) / (y1 - y0);
                if (smoothstep) t = t * t * (3f - 2f * t);
                return EraNormsSnapshot.Lerp(Anchors[i], Anchors[i + 1], t);
            }
        }
        return Anchors[AnchorCount - 1];
    }

    public EraNormsSnapshot EvaluateCurrent(float calendarYear, int elapsedDays)
    {
        if (!_active) return EraNormsSnapshot.Neutral2024;

        var year = _followCalendar ? calendarYear : _anchorYear;
        if (_blendStartDay >= 0 && _blendDurationDays > 0 && elapsedDays >= _blendStartDay)
        {
            var p = Math.Clamp((elapsedDays - _blendStartDay) / (float)_blendDurationDays, 0f, 1f);
            if (_smoothstepCurve) p = p * p * (3f - 2f * p);
            year = _blendFromYear + (_blendToYear - _blendFromYear) * p;
        }

        var snapshot = EvaluateAtYear(year, _smoothstepCurve);
        var custom = _customMultipliers;
        if (custom is null || custom.Length < MultiplierCount) return snapshot;

        return new EraNormsSnapshot(
            snapshot.RuralSupplyMult * custom[0],
            snapshot.FrontSpreadWeight * custom[1],
            snapshot.EntrenchFortMult * custom[2],
            snapshot.ConscriptPopCap * custom[3],
            snapshot.BrigadeUpkeepMult * custom[4],
            snapshot.AnnexInfamyMult * custom[5],
            snapshot.SponsorshipMult * custom[6],
            snapshot.CasualtyConsentHit * custom[7],
            snapshot.TradeDistFriction * custom[8],
            snapshot.SanctionPainMult * custom[9],
            snapshot.LiteracyDriftRate * custom[10],
            snapshot.UrbanMigrationMult * custom[11],
            snapshot.NukeDeterrenceMult * custom[12]);
    }

    public void Enable(float anchorYear, bool followCalendar = true, bool smoothstepCurve = false)
    {
        _active = true;
        _anchorYear = Math.Clamp(anchorYear, 1619f, 2024f);
        _followCalendar = followCalendar;
        _smoothstepCurve = smoothstepCurve;
        _blendStartDay = -1;
        _blendDurationDays = 0;
    }

    public void ScheduleTransition(float fromYear, float toYear, int startDay, int durationDays)
    {
        _active = true;
        _blendFromYear = Math.Clamp(fromYear, 1619f, 2024f);
        _blendToYear = Math.Clamp(toYear, 1619f, 2024f);
        _blendStartDay = Math.Max(0, startDay);
        _blendDurationDays = Math.Max(1, durationDays);
    }

    public void SetCustomMultiplier(int index, float factor)
    {
        if ((uint)index >= MultiplierCount || !float.IsFinite(factor) || factor < 0f) return;
        _active = true;
        if (_customMultipliers is null)
        {
            _customMultipliers = new float[MultiplierCount];
            Array.Fill(_customMultipliers, 1f);
        }
        _customMultipliers[index] = factor;
    }

    public void Disable()
    {
        _active = false;
        _anchorYear = 2024f;
        _smoothstepCurve = false;
        _followCalendar = true;
        _blendStartDay = -1;
        _blendDurationDays = 0;
        _customMultipliers = null;
    }

    public EraNormsSaveData ExportForSave()
    {
        if (!_active) return null;
        return new EraNormsSaveData
        {
            Active = true,
            AnchorYear = _anchorYear,
            SmoothstepCurve = _smoothstepCurve,
            FollowCalendar = _followCalendar,
            BlendFromYear = _blendFromYear,
            BlendToYear = _blendToYear,
            BlendStartDay = _blendStartDay,
            BlendDurationDays = _blendDurationDays,
            CustomMultipliers = _customMultipliers is not null ? (float[])_customMultipliers.Clone() : null,
        };
    }

    public void RestoreFromSave(EraNormsSaveData data)
    {
        if (data is null || !data.Active)
        {
            Disable();
            return;
        }
        _active = true;
        _anchorYear = Math.Clamp(data.AnchorYear, 1619f, 2024f);
        _smoothstepCurve = data.SmoothstepCurve;
        _followCalendar = data.FollowCalendar;
        _blendFromYear = Math.Clamp(data.BlendFromYear, 1619f, 2024f);
        _blendToYear = Math.Clamp(data.BlendToYear, 1619f, 2024f);
        _blendStartDay = data.BlendStartDay;
        _blendDurationDays = Math.Max(0, data.BlendDurationDays);
        if (data.CustomMultipliers is { Length: >= MultiplierCount } src)
        {
            _customMultipliers = new float[MultiplierCount];
            for (var i = 0; i < MultiplierCount; i++) _customMultipliers[i] = src[i];
        }
        else
        {
            _customMultipliers = null;
        }
    }

    public void WriteFingerprint(ref ulong hash)
    {
        if (!_active) return;
        MixTag(ref hash, "era_norms");
        MixFloat(ref hash, _anchorYear);
        MixInt(ref hash, _smoothstepCurve ? 1 : 0);
        MixInt(ref hash, _followCalendar ? 1 : 0);
        MixFloat(ref hash, _blendFromYear);
        MixFloat(ref hash, _blendToYear);
        MixInt(ref hash, _blendStartDay);
        MixInt(ref hash, _blendDurationDays);
        if (_customMultipliers is not null)
        {
            MixInt(ref hash, _customMultipliers.Length);
            for (var i = 0; i < _customMultipliers.Length; i++) MixFloat(ref hash, _customMultipliers[i]);
        }
        else
        {
            MixInt(ref hash, 0);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MixInt(ref ulong h, int v)
    {
        h ^= unchecked((ulong)(uint)v);
        h *= 1099511628211UL;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MixFloat(ref ulong h, float v) =>
        MixInt(ref h, BitConverter.SingleToInt32Bits(v));

    private static void MixTag(ref ulong h, string s)
    {
        MixInt(ref h, s.Length);
        for (var i = 0; i < s.Length; i++) MixInt(ref h, s[i]);
    }
}
