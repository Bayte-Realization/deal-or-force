// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DealOrForce.Simulation;

internal readonly record struct EventChoiceCaption(string Title, string Consequence)
{
    internal EventChoiceCaption(CampaignEventOption option) : this(option.Title, option.Consequence) { }
}

/// <summary>Presentation of one generated reconquest question. The original options run unchanged.</summary>
internal sealed partial class LostLandText
{
    internal readonly string Title, Description, War, Release;
    internal const string Take = "Take it back";
    internal const string Later = "Not yet";
    internal const string Keep = "The claim stands. The question will come back.";
    internal const string Drop = "Let it go";
    private const string Heading = "{0} is still ours";
    private static readonly Wording Story = new("event.lost_land.story",
        "{0} was ours, and {1} holds it - {2} people, on ground every map of ours still draws inside the border. " +
        "We are stronger than they are now. The cabinet wants to know what this country means to do about it.");
    private static readonly Wording Declare = new("event.lost_land.reconquest",
        "War with {0}, declared over {1} as a reconquest.");
    private static readonly Wording Renounce = new("event.lost_land.renounce",
        "{0} stops being ours to claim - for good. The country is calmer for it.");

    // The existing save fields remain ordinary, readable sentences. Do not copy
    // the local UI's language, touch adaptation or live population into a save.
    internal static LostLandText Issue(ScenarioState region, Nation holder)
    {
        using var stored = new Loc.StoredNameScope();
        return new(Source.Issue(region, holder));
    }

    private LostLandText(Source words)
    {
        Title = Loc.Format(Heading, words.Place);
        Description = Loc.Format(Story.Key, words.Place, words.Actor, words.Count);
        War = Loc.Format(Declare.Key, words.Actor, words.Place);
        Release = Loc.Format(Renounce.Key, words.Place);
    }

    // Keep the 109 templates readable across releases. A language pack with
    // no newer wording continues to own all of its existing translations.
    private readonly record struct Wording(string Current, string Original)
    {
        internal string Key => !Loc.StoringName && Loc.IsTranslated(Current) && Loc.Has(Current) ? Current : Original;
        internal string Saved(IReadOnlyDictionary<string, string> rows) => rows.GetValueOrDefault(Original, Original);
    }

    internal static string TitleFor(Campaign world, PendingCampaignEvent item) =>
        Read(world, item)?.Title ?? Loc.Get(item.Title);

    internal static string StoryFor(Campaign world, PendingCampaignEvent item) =>
        Read(world, item)?.Description ?? Loc.Get(item.Description);

    internal EventChoiceCaption Choice(int index) => _original != null
        ? new(_original[index].Title, index == 0 ? War : _original[index].Consequence)
        : index switch
    {
        0 => new(Take, War),
        1 => new(Later, Keep),
        _ => new(Drop, Release)
    };

    internal static LostLandText Read(Campaign world, PendingCampaignEvent item)
    {
        if (world is null || !FromLostLands(item)) return null;
        if (Authored(item)) return null;
        var available = Loc.LoadedNameTables();
        foreach (var rows in available)
        {
            if (!Source.TryRead(item, rows, out var saved)) continue;
            return saved.Present(world, item.Options[0], rows);
        }
        return RepairActor(world, item, available);
    }

    private static Nation OriginalTarget(Campaign world, CampaignEventOption attack)
    {
        var target = world.NationById(attack.DeclareWarOn);
        return target?.Id == attack.DeclareWarOn ? target : null;
    }

    private static bool FromLostLands(PendingCampaignEvent item)
    {
        if (item is not { Court: null, Muster: null, Bureau: null, EraEventId: null or "",
            Options: [{ WarGoalStateMapIndex: > 0 } attack, { WarGoalStateMapIndex: -1 }, { RenouncesClaimOn: > 0 } drop] })
            return false;
        return item.Id == LostLands.QuestionId(item.CreatedDay, item.NationId) &&
            item.ExpiresDay == item.CreatedDay + LostLands.ReplyDays &&
            attack.WarGoalStateMapIndex == drop.RenouncesClaimOn;
    }

    private static bool Authored(PendingCampaignEvent item) =>
        Loc.Has(item.Title ?? "") || Loc.Has(item.Description ?? "") || Loc.Has(item.Options[0].Consequence ?? "");

    private static string Label(Nation holder)
    {
        if (!string.IsNullOrWhiteSpace(holder.CustomName)) return holder.CustomName;
        if (!string.IsNullOrEmpty(holder.FoundNameKind) || !string.IsNullOrEmpty(holder.FormedNationId))
            return holder.DisplayName;
        return Front(holder.Name) ?? holder.Name;
    }

    // Only the entire actor field can be an internal recipe. Colons in ordinary
    // place names, prose and player-written names are never separators here.
    private static string Front(string name)
    {
        if (name?.StartsWith("rising:", StringComparison.Ordinal) != true) return null;
        var fields = name.Split(':', 4);
        if (fields.Length != 4 || !Loc.Has("rising." + fields[1].Split('@', 2)[0])) return null;
        return CountryNames.TryResolveRising(name, out var label) ? label : null;
    }

    private readonly record struct Source
    {
        internal required string Place { get; init; }
        internal required string Actor { get; init; }
        internal required string Count { get; init; }

        internal static Source Issue(ScenarioState region, Nation holder) => new()
        {
            Place = region.DisplayName,
            Actor = Label(holder),
            Count = region.Population.ToString("N0", CultureInfo.InvariantCulture)
        };

        internal LostLandText Present(Campaign world, CampaignEventOption attack, IReadOnlyDictionary<string, string> rows)
        {
            var state = world.StateByMapIndex(attack.WarGoalStateMapIndex);
            var holder = OriginalTarget(world, attack);
            return new(this with { Place = Region(world, state, rows), Actor = Holder(holder), Count = DisplayCount() });
        }

        // Only regroup an exact round trip. Keep other historical separators
        // verbatim rather than interpreting a decimal mark as thousands.
        private string DisplayCount() =>
            long.TryParse(Count, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var residents) &&
            Count == residents.ToString("N0", CultureInfo.InvariantCulture)
                ? residents.ToString("N0", Loc.Culture) : Count;

        // Old saves may hold a recipe even after its front has vanished.
        // A re-used integer on its own never proves who the speaker meant.
        private string Holder(Nation target)
        {
            if (Front(Actor) is { } recorded) return recorded;
            if (target is null) return Actor;
            using (new Loc.StoredNameScope())
                if (Label(target) != Actor) return Actor;
            return Label(target);
        }

        private string Region(Campaign world, ScenarioState state, IReadOnlyDictionary<string, string> rows)
        {
            if (state is null) return Place;
            if (Place != state.Name && !WasTranslated(state, rows)) return Place;
            return RegionNames.DisplayName(world, state);
        }

        private bool WasTranslated(ScenarioState state, IReadOnlyDictionary<string, string> rows) =>
            Place == rows.GetValueOrDefault(state.NameLookupKey) || Place == rows.GetValueOrDefault(state.Name ?? "");

        private const string Hole = "\u001f";

        // Recover one argument at a time from the actual language templates.
        // Hindi and Turkish put the region before the actor in the war option.
        internal static bool TryRead(PendingCampaignEvent item, IReadOnlyDictionary<string, string> rows, out Source source)
        {
            source = default;
            string Pattern(string key) => rows.GetValueOrDefault(key, key);
            var answers = item.Options;
            if (!ChoicesMatch(answers, Pattern)) return false;
            var place = Slot(item.Title, Pattern(Heading), Hole);
            if (place is null || Slot(answers[2].Consequence, Renounce.Saved(rows), Hole) != place) return false;
            var actor = Slot(answers[0].Consequence, Declare.Saved(rows), Hole, place);
            if (actor is null) return false;
            var count = Slot(item.Description, Story.Saved(rows), place, actor, Hole);
            if (!Population(count)) return false;
            source = new Source { Place = place, Actor = actor, Count = count };
            return true;
        }

        private static bool ChoicesMatch(CampaignEventOption[] choices, Func<string, string> text)
        {
            bool Is(string recorded, string key) => recorded == key || recorded == text(key);
            return Is(choices[0].Title, Take) && Is(choices[1].Title, Later) &&
                Is(choices[1].Consequence, Keep) && Is(choices[2].Title, Drop);
        }

        private static string Slot(ReadOnlySpan<char> line, string template, params object[] fields)
        {
            if (line.IsEmpty) return null;
            string[] ends;
            try { ends = string.Format(CultureInfo.InvariantCulture, template, fields).Split(Hole); }
            catch (FormatException) { return null; }
            if (ends.Length != 2 || line.Length <= ends[0].Length + ends[1].Length) return null;
            if (!line.StartsWith(ends[0], StringComparison.Ordinal) || !line.EndsWith(ends[1], StringComparison.Ordinal))
                return null;
            return line[ends[0].Length..^ends[1].Length].ToString();
        }

        private static bool Population(ReadOnlySpan<char> text)
        {
            if (text.IsEmpty || !char.IsDigit(text[0])) return false;
            foreach (var ch in text)
                if (!char.IsDigit(ch) && ch is not (',' or '.' or '\'' or '’' or ' ' or '\u00a0' or '\u202f' or '\u066c')) return false;
            return char.IsDigit(text[^1]);
        }
    }
}
