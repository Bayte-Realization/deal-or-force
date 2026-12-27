// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Local presentation state. Reading mail never modifies a campaign or its clock.</summary>
internal sealed class PlayerMailbox
{
    private readonly WeakReference<Campaign> _world = new(null);
    private int _seat = -1;
    private List<PlayerLetter> _letters = new(), _scratch = new();
    private readonly HashSet<PlayerLetter> _heard = new();
    private int _notified = -1;
    internal int Revision { get; private set; }
    internal InboxNotice Notice { get; private set; }
    internal IReadOnlyList<PlayerLetter> Letters => _letters;

    internal int Refresh(Campaign c, int seat)
    {
        if (!_world.TryGetTarget(out var prior) || !ReferenceEquals(prior, c) || _seat != seat)
        {
            Reset();
            _world.SetTarget(c);
            _seat = seat;
        }
        Notice = PlayerCorrespondence.Inspect(c, seat, _scratch);
        if (_scratch.Count > 1)
        {
            _sort.Day = c.ElapsedDays;
            _scratch.Sort(_sort);
        }
        if (!_letters.SequenceEqual(_scratch))
        {
            (_letters, _scratch) = (_scratch, _letters);
            Revision++;
        }
        return _letters.Count;
    }

    private readonly ByDeadline _sort = new();
    private sealed class ByDeadline : IComparer<PlayerLetter>
    {
        internal int Day;
        public int Compare(PlayerLetter a, PlayerLetter b) => a.CompareAt(b, Day);
    }

    // One sound per delivery, even if a different letter disappeared in the
    // same hour. Prime silently after observing, loading, or switching seats.
    internal bool TakeArrival()
    {
        if (_notified == Revision) return false;
        var added = false;
        if (_notified >= 0)
            foreach (var item in _letters)
                if (item.Kind != LetterKind.Event && !_heard.Contains(item)) { added = true; break; }
        _heard.Clear();
        foreach (var item in _letters) _heard.Add(item);
        _notified = Revision;
        return added;
    }

    internal void Reset()
    {
        _seat = _notified = -1;
        Notice = default;
        _letters.Clear();
        _heard.Clear();
        Revision++;
    }
}
