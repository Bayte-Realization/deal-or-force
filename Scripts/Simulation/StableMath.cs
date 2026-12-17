using System;

namespace DealOrForce.Simulation;

/// <summary>
/// Arithmetic whose result must not depend on the .NET version the game runs on.
///
/// <c>MathF.Round(x, digits)</c> is not such a thing: .NET 11 rounds a float to decimal places
/// differently from .NET 10 (305.1735f to three places is 305.174 on 10 and 305.173 on 11), and
/// the stockpiles that are rounded this way made the world differ from its first day. This is
/// .NET 10's method written out: scale by a power of ten in single precision, round half to
/// even, scale back. Checked equal to .NET 10's built-in on three million values, and equal to
/// itself on .NET 11.
/// </summary>
public static class StableMath
{
    // MathF may use a different single-precision libm on each platform.
    // Keep the existing float operands, use double for the transcendental
    // operation alone and narrow once before any subsequent arithmetic.
    internal static float Log10(float value) => (float)Math.Log10(value);
    internal static float Pow(float value, float exponent) => (float)Math.Pow(value, exponent);
    internal static float Exp(float value) => (float)Math.Exp(value);

    private static readonly float[] PowersOfTen = { 1e0f, 1e1f, 1e2f, 1e3f, 1e4f, 1e5f, 1e6f };

    /// <summary>Round to <paramref name="digits"/> decimal places (0 to 6), halves to even.</summary>
    public static float Round(float value, int digits)
    {
        if ((uint)digits >= (uint)PowersOfTen.Length) throw new ArgumentOutOfRangeException(nameof(digits));
        if (MathF.Abs(value) < 1e8f)
        {
            var power = PowersOfTen[digits];
            value = MathF.Round(value * power) / power;
        }
        return value;
    }
}
