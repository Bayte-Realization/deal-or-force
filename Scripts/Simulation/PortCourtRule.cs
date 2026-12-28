// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>A contract story has two desks. Neither chapter belongs to the random draw.</summary>
internal sealed record PortCourtRule(bool Hearing, int PaidOption, float Weeks)
{
    internal static bool Read(CampaignEventDefinition card, JsonElement source, List<string> errors)
    {
        if (!source.TryGetProperty("port_court", out var body)) return true;

        bool Reject(string why)
        {
            errors?.Add($"Event '{card.Id}' port_court {why}.");
            return false;
        }

        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("party", out var party) ||
            party.ValueKind != JsonValueKind.String || party.GetString() is not ("owner" or "holder"))
            return Reject("requires party 'owner' or 'holder'");
        bool hearing = party.GetString() == "holder";
        if (card.Era.Length == 0 || !card.Record || card.ChronicleKind != "era_choice" ||
            card.Weight != 0 || card.Options.Length < 2)
            return Reject("requires a recorded zero-weight era_choice and at least two options");
        if (card.Options.Any(o => hearing ? o.Next.Length != 0 : o.Next.Length == 0 || o.NextDays < 1))
            return Reject("requires delayed chapters for the owner and final answers for the holder");
        int paid = -1;
        float weeks = 0;
        if (body.TryGetProperty("paid_option", out var index) || body.TryGetProperty("weeks", out _))
        {
            if (index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out paid) ||
                (uint)paid >= (uint)card.Options.Length || !body.TryGetProperty("weeks", out var amount) ||
                amount.ValueKind != JsonValueKind.Number || !amount.TryGetSingle(out weeks) ||
                !float.IsFinite(weeks) || weeks <= 0f)
                return Reject("requires a valid paid_option and a positive finite number of weeks");
        }
        card.PortCourt = new PortCourtRule(hearing, paid, weeks);
        return true;
    }
}

/// <summary>One immutable authority travels with one event. The lease remains the only source
/// of rights. A new term or another arrangement on the same land cannot inherit consent.</summary>
public sealed record PortCourtCase(int LeaseId, int Region, int OwnerId, int HolderId, int StartDay, int EndDay,
    string Era, bool Arrears, bool Hearing, int PaidOption, float Fee, float Weeks)
{
    // Do not address an unrelated event on the same day or a second port on the same desk.
    internal int OrderId(int dailyId) =>
        unchecked(int.MinValue | ((dailyId * 397 + LeaseId * 2 + (Hearing ? 1 : 0)) & int.MaxValue));

    internal PortCourtCase Refer(CampaignEventDefinition next) =>
        !Hearing && next.PortCourt is { Hearing: true } rule
            ? this with { Hearing = true, PaidOption = rule.PaidOption, Weeks = rule.Weeks, Fee = rule.Weeks > 0 ? Fee : 0 }
            : null;

    internal string Price() => Loc.Format("port_court.price", Fee);
}
