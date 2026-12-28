// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class Escalation
{
    internal sealed partial class ReviewWars
    {
        private Dictionary<int, List<Fleet>> _fleets;

        // Only the first review after a truce can inherit the compulsory 100 from war.
        // Leave the actual drivers, incidents and subsequent escalation in force.
        internal float StartingTension(Campaign c, DiplomaticRelation row, Nation a, Nation b, bool border)
        {
            if (border || row.TruceUntil <= c.ElapsedDays || StageOf(row) != TensionStage.War ||
                row.Tension <= c.Defines.TensionCrisisAt || c.ProvinceMap is null ||
                (c.FeatureEnabled("navy") && AtSea(c, a, b))) return row.Tension;
            return c.Defines.TensionCrisisAt;
        }

        private bool AtSea(Campaign c, Nation a, Nation b)
        {
            if (_fleets is null)
            {
                _fleets = new();
                foreach (var fleet in c.Fleets)
                {
                    if (fleet.Hulls <= 0) continue;
                    if (!_fleets.TryGetValue(fleet.NationId, out var list)) _fleets[fleet.NationId] = list = new();
                    list.Add(fleet);
                }
            }

            var left = _fleets.GetValueOrDefault(a.Id);
            var right = _fleets.GetValueOrDefault(b.Id);
            // Even a fleet in harbour can be reached by the other side.
            if (left is not null)
                foreach (var ship in left)
                {
                    if (NavalOperations.CoastReach(c, ship, b) <= c.Defines.FleetBlockadeRangeDegrees) return true;
                    if (right is null) continue;
                    foreach (var other in right)
                        if (NavalOperations.Distance(ship.Latitude, ship.Longitude, other.Latitude, other.Longitude)
                            <= c.Defines.FleetContactRangeDegrees) return true;
                }
            if (right is not null)
                foreach (var ship in right)
                    if (NavalOperations.CoastReach(c, ship, a) <= c.Defines.FleetBlockadeRangeDegrees) return true;
            return false;
        }
    }
}
