// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// No pack loading on a render thread. A cold legacy language may leave us
// only two copies of the actor's exact recipe. Keep the author's entire text.
internal sealed partial class LostLandText
{
    private readonly CampaignEventOption[] _original;

    private LostLandText(PendingCampaignEvent saved, string description, string war)
    {
        Title = saved.Title;
        Description = description;
        War = war;
        Release = saved.Options[2].Consequence;
        _original = saved.Options;
    }

    private static LostLandText RepairActor(Campaign world, PendingCampaignEvent item,
        IReadOnlyDictionary<string, string>[] available)
    {
        var attack = item.Options[0];
        if (available.Any(rows => attack.Title == rows.GetValueOrDefault(Take, Take))) return null;
        var target = OriginalTarget(world, attack);
        if (target is null || !string.IsNullOrEmpty(target.CustomName)) return null;
        var raw = target.Name;
        if (Front(raw) is not { } label) return null;
        var place = world.StateByMapIndex(attack.WarGoalStateMapIndex)?.Name;
        if (!SamePlace(item, place)) return null;
        return RepairText(item, raw, label);
    }

    private static LostLandText RepairText(PendingCampaignEvent item, string raw, string label)
    {
        var story = item.Description;
        var war = item.Options[0].Consequence;
        var a = Position(story, raw);
        var b = Position(war, raw);
        if (a < 0 || b < 0) return null;
        // A shared continuation can be a longer original name or a reused id.
        var after = story.AsSpan(a + raw.Length).TrimStart();
        var other = war.AsSpan(b + raw.Length).TrimStart();
        if (after.Length > 0 && other.StartsWith(after[..1], StringComparison.Ordinal)) return null;
        return new(item, story[..a] + label + story[(a + raw.Length)..],
            war[..b] + label + war[(b + raw.Length)..]);
    }

    private static bool SamePlace(PendingCampaignEvent item, string place)
    {
        if (string.IsNullOrWhiteSpace(place)) return false;
        if (Position(item.Title, place) < 0 || Position(item.Description, place) < 0) return false;
        return Position(item.Options[0].Consequence, place) >= 0 &&
            Position(item.Options[2].Consequence, place) >= 0;
    }

    private static int Position(string line, string value)
    {
        if (string.IsNullOrEmpty(line)) return -1;
        var pos = line.IndexOf(value, StringComparison.Ordinal);
        return pos == line.LastIndexOf(value, StringComparison.Ordinal) ? pos : -1;
    }
}
