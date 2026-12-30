// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>Separate a governing body's name from its simulated representative's attributes.</summary>
internal readonly struct OfficeReadout
{
    internal readonly LeaderProfile Holder;
    internal readonly string Body;

    internal OfficeReadout(Campaign world, Nation nation, LeaderProfile holder)
    {
        Holder = holder;
        Body = OpeningAuthority.Name(world, nation, holder);
    }

    internal bool Personal => Body is null;
    internal string Title => Loc.Get(Personal ? Holder.Title : "ruler.body.heading");
    internal string Name => Body ?? Holder.DisplayName;
    internal string Caption => Body ?? $"{Title} {Name}";
    internal string Representative => Loc.Get("ruler.early.office.delegate");
    internal string Trait => Personal ? Loc.Get(Holder.TraitName) : Representative + Loc.Colon + Loc.Get(Holder.TraitName);
    internal string TraitSummary => Personal ? Loc.Get("Trait") + ": " + Trait : Trait;
    internal string Career => Personal ? Loc.Format("careers.age", Holder.Age) + "   ·   " + Trait : Trait;

    internal string CabinetHeading => Personal
        ? Title.ToUpperInvariant() + " · " + Loc.Format("{0} YRS", Holder.Age)
        : Title.ToUpperInvariant();

    internal string Party => Personal ? Loc.Format("shell.party_leader", Title, Name)
        : Loc.Format("shell.party_leader", Representative, "· " + Body);
}
