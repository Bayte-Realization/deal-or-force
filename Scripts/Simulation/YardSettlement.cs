// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // Change from actual treasury withdrawals. Follows the payer, even after an order
    // is cancelled or its fleet is lost. No balance is inferred for an older save.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double YardPrepaid;
}

/// <summary>Pay for work out of previous change, then withdraw the smallest sufficient cash amount.</summary>
internal readonly record struct YardSettlement(float Cash, float Balance, double Change)
{
    internal static float Funds(double amount)
    {
        if (amount <= 0) return 0f;
        float cash = (float)amount;
        return cash < amount ? MathF.BitIncrement(cash) : cash;
    }

    internal static YardSettlement For(Nation n, double price)
    {
        double due = price - n.YardPrepaid;
        float before = n.Treasury;
        if (due <= 0) return new(0, before, -due);
        if (due > before) return new(Funds(due), before, n.YardPrepaid);

        // A single day may cost less than the distance between two treasury values.
        // Compare the actual withdrawal to the invoice, including at a power of two.
        float after = (float)(before - due);
        if ((double)before - after < due) after = MathF.BitDecrement(after);
        double paid = (double)before - after;
        return new((float)paid, after, paid - due);
    }

    internal static bool Pay(Nation n, double price)
    {
        var payment = For(n, price);
        if (!(payment.Cash <= n.Treasury)) return false;
        n.Treasury = payment.Balance;
        n.YardPrepaid = payment.Change;
        MoneyLedger.Book(n, MoneyFlow.Military, -payment.Cash);
        return true;
    }
}

public static partial class CampaignFingerprint
{
    private static void MixYardPrepayment(Nation n, ref ulong hash)
    {
        if (n.YardPrepaid == 0) return;
        MixText(ref hash, "yard_prepaid");
        Mix(ref hash, BitConverter.DoubleToInt64Bits(n.YardPrepaid));
    }
}
