using System;

namespace DealOrForce.Simulation.Shell;

/// <summary>Both HUDs use the same amounts as the order and budget screens.</summary>
internal static class HudMoney
{
    // Same smallest amount as Fmt.Money. Never give a rounded zero a direction.
    internal const float Zero = .0000005f;

    // Only the two-font headline separates the suffix. Keep the currency sign,
    // minus and decimal digits together even when the unit has no leading space.
    internal static (string Fig, string Unit) Split(float amount)
    {
        var text = Fmt.Money(amount);
        var end = text.Length;
        while (end > 0 && !char.IsDigit(text[end - 1])) end--;
        return end == 0 || end == text.Length ? (text, "") : (text[..end], text[end..].TrimStart());
    }

    // The usual two decimal places in billions lose a small country's treasury.
    internal static string Detail(float amount) => MathF.Abs(amount) < 1f ? Fmt.Money(amount) : Fmt.MoneyExact(amount);

    internal static string Change(float amount, bool arrows = false)
    {
        if (MathF.Abs(amount) <= Zero) return arrows ? "" : "—";
        var sign = arrows ? (amount > 0f ? "▲" : "▼") : (amount > 0f ? "+" : "−");
        return sign + Fmt.Money(MathF.Abs(amount));
    }
}
