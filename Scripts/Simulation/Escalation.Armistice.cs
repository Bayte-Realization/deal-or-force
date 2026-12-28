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
            if (border || c.ProvinceMap is null || row.TruceUntil <= c.ElapsedDays) return row.Tension;
            var crisis = c.Defines.TensionCrisisAt;
            if (row.Tension <= crisis || StageOf(row) != TensionStage.War) return row.Tension;
            return c.FeatureEnabled("navy") && AtSea(c, a, b) ? row.Tension : crisis;
        }

        private static Dictionary<int, List<Fleet>> LiveFleets(Campaign c)
        {
            var fleets = new Dictionary<int, List<Fleet>>();
            foreach (var fleet in c.Fleets)
            {
                if (fleet.Hulls <= 0) continue;
                if (!fleets.TryGetValue(fleet.NationId, out var list)) fleets[fleet.NationId] = list = new();
                list.Add(fleet);
            }
            return fleets;
        }

        // Even a fleet in harbour can be reached by the other side.
        private bool AtSea(Campaign c, Nation a, Nation b)
        {
            _fleets ??= LiveFleets(c);
            var right = _fleets.GetValueOrDefault(b.Id);
            if (_fleets.TryGetValue(a.Id, out var left))
                foreach (var ship in left)
                    if (InRange(c, ship, b, right)) return true;
            if (right is null) return false;
            foreach (var ship in right)
                if (NavalOperations.CoastReach(c, ship, a) <= c.Defines.FleetBlockadeRangeDegrees) return true;
            return false;
        }

        private static bool InRange(Campaign c, Fleet ship, Nation coast, List<Fleet> patrols)
        {
            if (NavalOperations.CoastReach(c, ship, coast) <= c.Defines.FleetBlockadeRangeDegrees) return true;
            if (patrols is null) return false;
            foreach (var other in patrols)
                if (NavalOperations.Distance(ship.Latitude, ship.Longitude, other.Latitude, other.Longitude)
                    <= c.Defines.FleetContactRangeDegrees) return true;
            return false;
        }
    }
}
