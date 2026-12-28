// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

/// <summary>One local reader. A confirmation follows the same city and threat through
/// ranking changes, new dates and translations. A missing or changed notice expires it.</summary>
public sealed class CapitalReadMarks
{
    private Dictionary<CapitalPeril.Notice, int> _seen = new();
    private Dictionary<CapitalPeril.Notice, int> _keep = new();

    internal void Confirm(ShellAlertEntry row, int day)
    {
        if (row.Capital.Active && day >= 0) _seen[row.Capital] = day;
    }

    internal int ViewedOn(CapitalPeril.Notice notice)
    {
        if (!notice.Active || !_seen.TryGetValue(notice, out var day)) return -1;
        _keep[notice] = day;
        return day;
    }

    // Only confirmed, still-present rows survive. Reuse both tables without
    // retaining a country, a campaign or a formatted line from the last read.
    internal void Finish()
    {
        (_seen, _keep) = (_keep, _seen);
        _keep.Clear();
    }

    internal void Clear()
    {
        _seen.Clear();
        _keep.Clear();
    }
}
