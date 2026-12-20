using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// The same advance order over the same holders is the same corridor, and it is not searched again.
/// A capture on that corridor searches again. A hand order is left as the player gave it.
/// </summary>
static class AdvanceRouteCacheTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("advance route cache: " + label);
        Console.WriteLine("PASS advance route cache: " + label);
    }

    public static void Run()
    {
        PassageAcrossCampaigns();
        CheckDealPassage();
        CheckSubjectPassage();
        CheckFriendlyRoutePerWar();
        CheckPassageChanges();
        var first = World(61111, out var controllers);
        var second = World(61112, out _);
        Check(first.Nations[0].Id == 0 && first.NationById(0) == first.Nations[0] &&
              first.NationById(1) == first.Nations[1],
            "nation id is the list index");
        Check(first.Defines.SupplyCutoffDays == 14 && second.Defines.SupplyCutoffDays == 14,
            "the cutoff span is unchanged");

        var army = first.Armies[0];
        var war = first.Wars[0];
        Warfare.ResetAdvanceRouteSearches();
        Check(Warfare.PrepareAdvanceCorridor(first, war, army), "the first search finds a corridor");
        var path = army.PlannedRoute.ToArray();
        Check(path.Length >= 2 && Warfare.AdvanceRouteSearches == 1,
            "the first corridor is more than one step and was searched once: " + string.Join(",", path));

        army.PlannedRoute.Clear();
        Check(Warfare.PrepareAdvanceCorridor(first, war, army) && army.PlannedRoute.SequenceEqual(path) &&
              Warfare.AdvanceRouteSearches == 1,
            "the same order and the same holders return the same corridor and do not walk again");
        Check(Warfare.AdvanceRouteReuses == 1 && Warfare.AdvanceRouteSearches == 1,
            "a second ask with the same order and holders reuses and does not walk");

        var other = second.Armies[0];
        Check(Warfare.PrepareAdvanceCorridor(second, second.Wars[0], other), "the other campaign searches its own corridor");
        Check(Warfare.AdvanceRouteSearches == 2, "the other campaign's search is its own walk");
        army.PlannedRoute.Clear();
        Check(Warfare.PrepareAdvanceCorridor(first, war, army) && army.PlannedRoute.SequenceEqual(path) &&
              Warfare.AdvanceRouteSearches == 2,
            "the other campaign does not drop the first campaign's corridor");

        var hand = first.Armies[1];
        var handRoute = hand.PlannedRoute.ToArray();
        var handOrder = hand.OrderProvinceId;
        var walks = Warfare.AdvanceRouteSearches;
        Check(Warfare.PrepareAdvanceCorridor(first, war, hand) && hand.DirectOrder &&
              hand.OrderKind == ArmyOrder.AdvanceFront && hand.OrderProvinceId == handOrder &&
              hand.PlannedRoute.SequenceEqual(handRoute) && Warfare.AdvanceRouteSearches == walks,
            "a direct player order is not rewritten");

        var captured = path[1];
        Check(captured != path[0], "the capture is further along the corridor than the next step");
        controllers[captured] = 12;
        Check(Warfare.PrepareAdvanceCorridor(first, war, army) && Warfare.AdvanceRouteSearches == walks + 1 &&
              !army.PlannedRoute.SequenceEqual(path),
            "a controller change on the corridor walks again: " + string.Join(",", army.PlannedRoute));
        Check(first.Defines.SupplyCutoffDays == 14, "the search does not change the cutoff span");
    }

    private static Campaign PassageWorld(int countries, out ushort[] controls)
    {
        var c = World(60900, out controls);
        for (int i = c.Nations.Count; i < countries; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 10 + i, Tag = "C" + i, Name = "Third " + i, Population = 10000 });
        // The six provinces wrap around. A second neutral blocks the back
        // way, so only province 2 can connect 1 to friendly 3 and enemy 4.
        c.ProvinceMap.ProvinceToNation[2] = controls[2] = 12;
        c.ProvinceMap.ProvinceToNation[3] = controls[3] = 10;
        c.ProvinceMap.ProvinceToNation[5] = controls[5] = 13;
        c.ProvinceMap.ProvinceToNation[6] = controls[6] = 13;
        return c;
    }

    private static void CheckPassageChanges()
    {
        foreach (var mode in new[] { "home", "granted", "journal", "bulk" })
        {
            var c = PassageWorld(260, out var controls);
            if (mode == "home")
                Check(c.MapRevision == 0 && c.CouldOpenRouteSince(-1, Array.Empty<ushort>()),
                    "a default journal slot is not a controller change at revision zero");
            var war = c.Wars[0];
            var army = c.Armies[0];
            if (mode == "granted")
                MilitaryAccess.Set(c, CampaignDiplomacy.Get(c, 0, 4), 4, true);
            bool Ask() => Warfare.PrepareAdvanceCorridor(c, war, army);
            Warfare.ResetAdvanceRouteSearches();
            Check(!Ask() && Warfare.AdvanceRouteSearches == 1, "a fresh route is blocked, " + mode);
            c.SetProvinceController(6, 15);
            Check(!Ask() && Warfare.AdvanceRouteSearches == 1, "two neutral owners leave the same route blocked, " + mode);
            c.SetProvinceController(3, 11);
            Check(!Ask() && Warfare.AdvanceRouteSearches == 1, "a change between the combatants leaves the same route blocked, " + mode);
            if (mode == "bulk")
            {
                controls[2] = 10;
                c.MarkMapChanged();
            }
            else
            {
                c.SetProvinceController(2, mode == "granted" ? (ushort)14 : (ushort)10);
                if (mode == "journal")
                    for (int i = 0; i < 36; i++) c.SetProvinceController(6, (ushort)(15 + (i & 1)));
            }
            Check(Ask() && Warfare.AdvanceRouteSearches == 2 && army.PlannedRoute.SequenceEqual(new[] { 2, 3, 4 }),
                "a newly reachable province breaks the failed route, " + mode);
        }
    }

    private static void CheckSubjectPassage()
    {
        var c = PassageWorld(260, out var controls);
        var war = c.Wars[0];
        var owner = c.Nations[0];
        var subject = c.Nations[2];
        int[] Retreat() => WarCoalition.FriendlyRoute(c, war, owner.Id, 1, 3);
        int[] Advance() => WarCoalition.OperationalRoute(c, war, owner.Id, 1, 4, controls);
        bool Prepare() => Warfare.PrepareAdvanceCorridor(c, war, c.Armies[0]);
        Check(Retreat().Length == 0 && Advance().Length == 0 && !Prepare(),
            "a neutral blocks the retreat and advance before submission");
        var terms = new Ultimatum.Side { BecomeSubject = true, SubjectKind = SubjectCatalog.Imposable.First().Id };
        var outcome = Ultimatum.ResolveAgreedDeal(c, subject, owner, new Ultimatum.Deal(terms, new()));
        Check(outcome.Accepted && subject.AnswersTo(owner.Id) && MilitaryAccess.CanEnter(c, owner.Id, 12),
            "a signed submission grants passage without a separate transit clause");
        Check(Retreat().SequenceEqual(new[] { 2, 3 }) && Advance().SequenceEqual(new[] { 2, 3, 4 }) && Prepare(),
            "a new subject opens both cached routes and the blocked army order");
        SubjectSystem.Release(c, subject);
        Check(!MilitaryAccess.CanEnter(c, owner.Id, 12) && Retreat().Length == 0 && Advance().Length == 0,
            "releasing a subject closes both cached routes");
        var relation = CampaignDiplomacy.Get(c, owner.Id, subject.Id);
        MilitaryAccess.Set(c, relation, subject.Id, true);
        Check(SubjectSystem.Subjugate(c, owner, subject, terms.SubjectKind, out _) && Retreat().Length > 0,
            "a separate transit grant can coexist with subjection");
        SubjectSystem.Release(c, subject);
        Check(relation.GrantsMilitaryAccess(subject.Id) && Retreat().Length > 0,
            "release preserves the host's separate grant");
    }

    private static void CheckFriendlyRoutePerWar()
    {
        var c = PassageWorld(260, out _);
        // A controller fights alongside the guest in one war and against it
        // in another. Each query must agree with its own uncached result.
        var first = c.Wars[0];
        first.AttackerAllies.Add(2);
        var second = new StrategicWar { Id = 2, AttackerId = 0, DefenderId = 2 };
        c.Wars.Add(second);
        int[] Route(StrategicWar war) => WarCoalition.FriendlyRoute(c, war, 0, 1, 3);
        var firstCold = Route(first);
        var secondWarm = Route(second);
        WarCoalition.InvalidateRoutes(c);
        var secondCold = Route(second);
        var firstWarm = Route(first);
        Check(!firstCold.SequenceEqual(secondCold), "the two wars have different routes through the same province");
        Check(firstWarm.SequenceEqual(firstCold) && secondWarm.SequenceEqual(secondCold),
            "a retreat route does not inherit a different war's answer in either query order");
    }

    // Both deal columns can grant access. A lease on top of an existing
    // corridor must not discard an unchanged, already planned route.
    private static void CheckDealPassage()
    {
        foreach (var countries in new[] { 238, 260 })
        foreach (var lease in new[] { false, true })
        foreach (var proposedByGuest in new[] { false, true })
        foreach (var alreadyGranted in new[] { false, true })
        {
            var c = PassageWorld(countries, out var controls);
            var war = c.Wars[0];
            var guest = c.Nations[0];
            var host = c.Nations[2];
            var army = c.Armies[0];
            var relation = CampaignDiplomacy.Get(c, guest.Id, host.Id);
            int[] Retreat() => WarCoalition.FriendlyRoute(c, war, guest.Id, 1, 3);
            int[] Advance() => WarCoalition.OperationalRoute(c, war, guest.Id, 1, 4, controls);
            bool Prepare() => Warfare.PrepareAdvanceCorridor(c, war, army);

            if (alreadyGranted) MilitaryAccess.Set(c, relation, host.Id, true);
            Warfare.ResetAdvanceRouteSearches();
            var label = $"countries={countries} lease={lease} guest proposes={proposedByGuest} prior access={alreadyGranted}";
            Check((Retreat().Length > 0) == alreadyGranted && (Advance().Length > 0) == alreadyGranted &&
                  Prepare() == alreadyGranted && Prepare() == alreadyGranted && Warfare.AdvanceRouteSearches == 1,
                "the orders remember the initial corridor or failure, " + label);
            var hour = c.ElapsedHours;
            var grant = new Ultimatum.Side { BaseAccessLease = lease, EnclaveCorridor = !lease };
            var offer = proposedByGuest ? new Ultimatum.Deal(new(), grant) : new Ultimatum.Deal(grant, new());
            var outcome = proposedByGuest ? Ultimatum.ResolveAgreedDeal(c, guest, host, offer)
                                          : Ultimatum.ResolveAgreedDeal(c, host, guest, offer);
            Check(outcome.Accepted && relation.GrantsMilitaryAccess(host.Id) &&
                  !relation.GrantsMilitaryAccess(guest.Id) && c.ElapsedHours == hour,
                "the host grants passage immediately in just one direction, " + label);
            var retreat = Retreat();
            var advance = Advance();
            var ready = Prepare();
            Check(retreat.SequenceEqual(new[] { 2, 3 }) && advance.SequenceEqual(new[] { 2, 3, 4 }) &&
                  ready && army.PlannedRoute.SequenceEqual(advance) && Warfare.AdvanceRouteSearches == (alreadyGranted ? 1 : 2),
                "both routes open in the same hour and only a newly available corridor needs a search, " + label);
            MilitaryAccess.Set(c, relation, host.Id, false);
            Check(Retreat().Length == 0 && Advance().Length == 0 && !MilitaryAccess.CanEnter(c, guest.Id, 12),
                "revoking passage closes both routes again, " + label);
        }
    }

    private static void PassageAcrossCampaigns()
    {
        static Campaign Countries()
        {
            var campaign = ExclaveSupplyTests.Rack();
            for (int id = campaign.Nations.Count; id < 260; id++)
                campaign.Nations.Add(new Nation { Id = id, MapIndex = id + 100,
                    Tag = "X" + (char)('A' + id / 26) + (char)('A' + id % 26), Name = "Host " + id, Population = 1000 });
            return campaign;
        }

        var first = Countries();
        var second = Countries();
        var original = NativeKernelsLoader.EnablePassage;
        var before = first.Random.State;
        var folder = Path.Combine(Path.GetTempPath(), "dof-passage-" + Guid.NewGuid().ToString("N"));
        try
        {
            NativeKernelsLoader.EnablePassage = true;
            var a = CampaignDiplomacy.Get(first, 0, 1);
            var b = CampaignDiplomacy.Get(second, 0, 1);
            a.MilitaryAccessByB = true;
            b.MilitaryAccessByA = true;
            bool Matches(Campaign c, int guest, params ushort[] expected)
            {
                var actual = MilitaryAccess.Controllers(c, guest);
                if (!actual.SequenceEqual(expected)) return false;
                if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPassage)) return true;
                var direct = new HashSet<ushort>();
                return NativePassage.Enabled(c) && NativePassage.TryFill(c, guest, c.NationById(guest), direct) &&
                    direct.SequenceEqual(expected);
            }
            Check(Matches(first, 0, 100, 101) && Matches(first, 1, 101) &&
                  Matches(second, 0, 100) && Matches(second, 1, 100, 101),
                "two simultaneous campaigns with identical IDs grant passage in opposite directions");
            a.MilitaryAccessByB = false;
            b.MilitaryAccessByB = true;
            Check(Matches(first, 0, 100) && Matches(second, 0, 100, 101),
                "revocation and a new grant take effect in their own campaign");
            a.MilitaryAccessByB = true;
            a.Stance = DiplomaticStance.AtWar;
            Check(Matches(first, 0, 100), "a hostile relation overrides a directional grant");
            a.Stance = DiplomaticStance.Neutral;
            first.Nations[8].SubjectType = "puppet";
            first.Nations[8].OverlordId = 0;
            Check(Matches(first, 0, 100, 101, 108) && Matches(first, 8, 100, 108),
                "nation zero can be a real overlord without claiming unrelated countries");
            Check(before == first.Random.State, "passage queries do not draw randomness");

            first.Nations[8].SubjectType = "";
            // Erase both live grants before opening the save. Only its reader can
            // restore the saved host to the candidate set.
            Directory.CreateDirectory(folder);
            first.SetProvinceController(2, 101);
            first.SetProvinceController(2, 100);
            var savedRevision = first.MapRevision;
            var both = new ushort[] { 100, 101 };
            Check(!first.CouldOpenRouteSince(savedRevision - 1, both), "the live world knows its last controller change");
            SaveSystem.Save(folder, "passage", first, "");
            a.MilitaryAccessByB = false;
            b.MilitaryAccessByB = false;
            b.MilitaryAccessByA = false;
            var load = SaveSystem.Load(folder, "passage", "");
            Check(load.Success, "saved passage reopens: " + load.Warning);
            var restored = load.Campaign;
            Check(restored.MapRevision == savedRevision && restored.CouldOpenRouteSince(savedRevision - 1, both) &&
                  !restored.CouldOpenRouteSince(savedRevision, both),
                "loading restores the map revision but no transient controller history");
            Check(MilitaryAccess.Controllers(restored, 0).Contains(101) &&
                  !MilitaryAccess.Controllers(first, 0).Contains(101) &&
                  !MilitaryAccess.Controllers(second, 0).Contains(101),
                "a restored grant is visible only in the loaded campaign");
            var expected = MilitaryAccess.Controllers(restored, 0).ToArray();
            NativeKernelsLoader.EnablePassage = false;
            Check(MilitaryAccess.Controllers(restored, 0).SequenceEqual(expected),
                "managed lookup after loading returns the identical ordered map codes");
            NativeKernelsLoader.EnablePassage = true;
            CampaignDiplomacy.Get(restored, 0, 1).MilitaryAccessByB = false;
            Check(!MilitaryAccess.Controllers(restored, 0).Contains(101), "the restored grant can be withdrawn");
        }
        finally
        {
            NativeKernelsLoader.EnablePassage = original;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    static Campaign World(int seed, out ushort[] controllers)
    {
        const int width = 6, height = 1;
        var states = new ushort[width];
        var owners = new ushort[width];
        var rgb = new byte[width * 3];
        for (var x = 0; x < width; x++)
        {
            var province = x + 1;
            states[x] = (ushort)(1000 + province);
            owners[x] = (ushort)(province <= 2 || province == 6 ? 10 : 11);
            rgb[x * 3 + 2] = (byte)province;
        }
        var map = ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, rgb), Enumerable.Range(1, width).ToDictionary(p => p, p => p));
        controllers = (ushort[])map.ProvinceToNation.Clone();
        var campaign = new Campaign(seed);
        campaign.Nations.Add(new Nation { Id = 0, MapIndex = 10, Tag = "ATK", Name = "Attacker", Population = 2_000_000 });
        campaign.Nations.Add(new Nation { Id = 1, MapIndex = 11, Tag = "DEF", Name = "Defender", Population = 2_000_000 });
        campaign.Nations.Add(new Nation { Id = 2, MapIndex = 12, Tag = "NEU", Name = "Neutral", Population = 1_000_000 });
        var flags = BindingFlags.Instance | BindingFlags.Public;
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap), flags)!.SetValue(campaign, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController), flags)!.SetValue(campaign, controllers);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation), flags)!.SetValue(campaign, new float[map.ProvinceCount + 1]);
        campaign.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1 });
        campaign.Armies.Add(new Army
        {
            Id = 1, NationId = 0, ProvinceId = 1, OrderProvinceId = 4, AssignedWarId = 1,
            OrderKind = ArmyOrder.AdvanceFront, PlanActive = true, DirectOrder = false, Divisions = 1f
        });
        campaign.Armies.Add(new Army
        {
            Id = 2, NationId = 0, ProvinceId = 1, OrderProvinceId = 4, AssignedWarId = 1,
            OrderKind = ArmyOrder.AdvanceFront, PlanActive = true, DirectOrder = true, Divisions = 1f
        });
        campaign.Armies[1].PlannedRoute.Add(2);
        return campaign;
    }
}
