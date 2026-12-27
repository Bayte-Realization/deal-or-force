// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Only the main thread touches these entries. An alias, a counter and a
    // freshly bound campaign can all need the same engine resource. Keep the
    // request alive even if every consumer goes away before the read finishes.
    private sealed class FlagTextureRead(string path)
    {
        private static readonly Dictionary<string, FlagTextureRead> Active = new(StringComparer.Ordinal);
        internal static int Count => Active.Count;
        internal bool Complete { get; private set; }
        internal Texture2D Texture { get; private set; }

        internal static FlagTextureRead Begin(string source)
        {
            if (Active.TryGetValue(source, out var current)) return current;
            if (ApplicationExit.Requested || ResourceLoader.LoadThreadedRequest(source) != Error.Ok) return null;
            return Active[source] = new FlagTextureRead(source);
        }

        // A foreground request may finish a read originally queued by another
        // sprite. The aliases retain the same texture until the next poll.
        internal Texture2D Take()
        {
            if (!Complete) Collect(wait: true);
            return Texture;
        }

        private bool Collect(bool wait)
        {
            if (Complete) return true;
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (!wait && status == ResourceLoader.ThreadLoadStatus.InProgress) return false;
            if (status != ResourceLoader.ThreadLoadStatus.InvalidResource)
                Texture = ResourceLoader.LoadThreadedGet(path) as Texture2D;
            Complete = true;
            return true;
        }

        internal static void Poll(int budget)
        {
            foreach (var (source, read) in Active)
            {
                if (!read.Collect(wait: false)) continue;
                Active.Remove(source);
                if (--budget == 0) break;
            }
        }
    }

    internal static void StopFlagWarmups()
    {
        WaitingFlags.Clear();
        while (CounterArtWaiting.TryDequeue(out var pending)) CounterArtRequested.Remove(pending);
        // Keep outstanding engine loads and CPU jobs until their ordinary poll.
        if (_counterFile is null) return;
        CounterArtRequested.Remove(_readingCounterArt);
        _counterFile = null;
    }
}
