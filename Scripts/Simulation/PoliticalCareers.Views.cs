using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class PoliticalCareers
{
    // Rendering a file must never seed a party, advance the clock or roll a name.
    public static IReadOnlyList<PoliticalLeaderView> Leaders(Campaign c, Nation n)
    {
        if (Roster(c, n) is not { } roster) return Array.Empty<PoliticalLeaderView>();
        var result = new List<PoliticalLeaderView>(roster.People.Count);
        foreach (var p in roster.People)
        {
            ref readonly var record = ref c.Characters.Records[p.Index];
            var party = PartyOf(n, p.PartyId);
            var active = p.PersonId == roster.ExecutiveId;
            var alive = (record.Flags & CharacterRecord.FlagAlive) != 0;
            var role = !alive ? "deceased" : p.PersonId == roster.StateId ? "state" : active ? "government" :
                party is null ? "former" : party.Role == PartyRole.Wing ? "wing" :
                party.Role == PartyRole.Partner ? "partner" : "opposition";
            var history = new string[p.Events.Count];
            for (int i = 0; i < p.Events.Count; i++)
            {
                var e = p.Events[^(i + 1)];
                bool regional = e.Kind.StartsWith("region.", StringComparison.Ordinal);
                var label = regional ? Loc.Get("regional.case." + e.Kind[7..]) : Loc.Get("career.event." + e.Kind);
                if (e.Goal.Length > 0) label += " · " + (regional ? Loc.Get(e.Goal) : PoliticalMandates.GoalName(e.Goal));
                history[i] = e.Year + " · " + label;
            }
            var days = p.DaysServed + (p.TookOffice < 0 ? 0 : Math.Max(0, c.ElapsedDays - p.TookOffice));
            var year = !alive && p.Events.Count > 0 ? p.Events[^1].Year : c.Date.Year;
            var view = new PoliticalLeaderView(p.PersonId, c.Characters.GetName(p.Index),
                Math.Max(0, year - record.BirthYear), p.PartyId, party is null ? "" : Loc.Get(party.NameKey),
                Loc.Get(Rulers.TraitOf(p.Trait)?.NameFor(c) ?? p.Trait), Loc.Get("career.role." + role),
                p.Terms, days, p.Victories, p.Defeats, record.PopularityBps / 10000f, party?.Support ?? 0,
                party?.Cohesion ?? 0, party?.Role is PartyRole.Ruling or PartyRole.Partner, active, history);
            if (active) result.Insert(0, view);
            else result.Add(view);
        }
        return result;
    }
}
