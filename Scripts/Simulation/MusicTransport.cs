using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Presentation-only transport. Never serialize it into a campaign or draw its RNG.
/// Selection is pending until a free audio deck exists; repeated requests keep only the latest.</summary>
public sealed class MusicTransport
{
    public bool Manual { get; private set; }
    public bool Paused { get; private set; }
    public string Selection { get; private set; } = "";
    private bool _pending;

    public bool Select(string id, IReadOnlyList<string> playlist)
    {
        var index = IndexOf(playlist, id);
        if (index < 0) return false;
        Manual = true; Paused = false; Selection = playlist[index]; _pending = true;
        return true;
    }

    /// <summary>Ordered browsing, independent of adaptive weights. Empty lists do nothing.</summary>
    public static string Neighbour(IReadOnlyList<string> playlist, string current, int direction) =>
        StepOrder(playlist, current, direction).FirstOrDefault() ?? "";

    // Keep the cursor in the original list even when an intervening file fails to load.
    internal static IEnumerable<string> StepOrder(IReadOnlyList<string> playlist, string current, int direction)
    {
        if (playlist is null || playlist.Count == 0 || direction == 0) yield break;
        var index = IndexOf(playlist, current);
        if (index < 0 && direction < 0) index = 0;
        var step = direction < 0 ? playlist.Count - 1 : 1;
        for (var left = playlist.Count; left > 0; left--)
        {
            index = (index + step) % playlist.Count;
            yield return playlist[index];
        }
    }

    internal static IReadOnlyList<MusicCatalog.Track> AutomaticPool(MusicCatalog.Moment moment, bool adaptive,
        MusicMood mood, string region = "", string subRegion = "", string country = "")
    {
        if (adaptive) return MusicCatalog.For(moment, mood, region, subRegion, country);
        var tracks = MusicCatalog.For(moment);
        // Without mood changes a conditional loop could take over the entire campaign.
        // Keep ordinary recordings, unrestricted loops and the menu's own choices.
        if (moment != MusicCatalog.Moment.Campaign) return tracks;
        return tracks.Where(t => !t.Loop || t.Moods.Length == 0 || t.Moods.Contains(MusicMood.Any)).ToArray();
    }

    // Draw only as far as the first playable recording. A compatible repeat beats silence
    // when every alternative fails, but never copy a track in from a previous context.
    internal static IEnumerable<MusicCatalog.Track> Rotation(IReadOnlyList<MusicCatalog.Track> pool,
        ISet<string> unavailable, string current, Random order, string preferred = null)
    {
        var available = new List<MusicCatalog.Track>(pool.Count);
        MusicCatalog.Track? repeat = null;
        foreach (var track in pool)
        {
            if (unavailable.Contains(track.Name)) continue;
            if (string.Equals(track.Name, preferred, StringComparison.OrdinalIgnoreCase))
                yield return track;
            else if (string.Equals(track.Name, current, StringComparison.OrdinalIgnoreCase)) repeat = track;
            else available.Add(track);
        }
        while (available.Count > 0)
        {
            var roll = order.NextDouble() * available.Sum(t => (double)t.Weight);
            var index = 0;
            while (index < available.Count - 1 && (roll -= available[index].Weight) > 0) index++;
            yield return available[index];
            available.RemoveAt(index);
        }
        if (repeat is { } fallback) yield return fallback;
    }

    public void SetPaused(bool paused) => Paused = paused;
    public void Automatic()
    { Manual = false; Paused = false; Selection = ""; _pending = false; }

    /// <summary>
    /// The sentence on the campaign rail. Closing the gallery is not a transport change:
    /// the window's own preview stops, and this line keeps describing the decks that stay.
    /// </summary>
    public static string Presence(bool manual, bool paused) => paused
        ? "Soundtrack paused. The campaign clock is unchanged."
        : manual
            ? "Manual playlist. Keeps playing when this window closes."
            : "Automatic soundtrack follows the campaign.";

    public bool TakeSelection(out string id)
    {
        id = "";
        if (!Manual || Paused || !_pending) return false;
        id = Selection; _pending = false; return true;
    }

    private static int IndexOf(IReadOnlyList<string> playlist, string id)
    {
        if (playlist is null || string.IsNullOrWhiteSpace(id)) return -1;
        for (var i = 0; i < playlist.Count; i++)
            if (string.Equals(playlist[i], id, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
