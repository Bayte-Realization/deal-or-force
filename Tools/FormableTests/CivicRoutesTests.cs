// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

static class CivicRoutesTests
{
    private sealed record Route(string Year, string Owner, string Tag, string Id, string Card, string Action);
    private static readonly Route[] Routes =
    [
        new("1986", "JPN", "HNS", "hokkaido_night_schools", "hokkaido_last_bus", "services"),
        new("1986", "ARG", "PXC", "patagonia_crossroads_clinics", "patagonia_fork_in_the_road", "hospital"),
        new("2024", "BRA", "ARC", "amazon_river_councils", "amazon_missing_receipts", "services"),
        new("2024", "AUS", "TSC", "tasmania_strait_convention", "tasmania_ferry_hearing", "lobby")
    ];

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL civic routes " + detail);
        Console.WriteLine("PASS civic routes " + detail);
    }

    [TestSuite("--civic-routes-only", IncludeInDefaultRun = false,
        Description = "Conditional civic groups, local services, elections, event choices and saves.")]
    public static void Run() => Exercise(null);

    internal static void Exercise(Action<Campaign> applyPackage)
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-civic-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        var language = Loc.Language;
        try
        {
            SpriteCatalog.Load();
            FlagCatalog.ResetCatalog();
            var installed = ScenarioLibrary.Discover([], null);
            foreach (var year in new[] { "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(installed.Single(s => s.Id == year), 293);
                applyPackage?.Invoke(world);
                if (!ScenarioWorldCheck.AttachMap(world, out var reason)) throw new InvalidOperationException(reason);
                var routes = Routes.Where(r => r.Year == year).ToArray();
                Check(Routes.All(r => world.NationByTag(r.Tag) == null), year + " opening unchanged");
                foreach (var route in routes) VerifySeat(world, route);
                foreach (var route in routes)
                {
                    var seat = Movements.StateById(world, MovementCatalog.Of(route.Id).Headquarters);
                    seat.Radicalism = .62f;
                    seat.Stability = .48f;
                }
                // Exercise the scheduled reviews with a fixed seed, without changing chance or action costs.
                for (var day = 30; day <= 1080 && routes.Any(r => world.NationByTag(r.Tag) == null); day += 30)
                {
                    Day(world, day);
                    MovementLifecycle.Tick(world);
                }
                foreach (var route in routes) Act(world, route);
                Check(Routes.Where(r => r.Year != year).All(r => world.NationByTag(r.Tag) == null),
                    year + " no movements from the other opening");
                var before = CampaignFingerprint.Of(world);
                SaveSystem.Save(path, year, world, "");
                var load = SaveSystem.Load(path, year, "");
                Check(load.Success && CampaignFingerprint.Of(load.Campaign) == before &&
                    routes.All(r => load.Campaign.NationByTag(r.Tag)?.Movement?.Id == r.Id),
                    year + " civic save fingerprint " + load.Warning);
            }
        }
        finally
        {
            Loc.Language = language;
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    private static void VerifySeat(Campaign world, Route route)
    {
        var def = MovementCatalog.Of(route.Id);
        Check(def is { StartActive: false, CanEmerge: true } && def.Tag == route.Tag &&
            def.Worlds.SequenceEqual(new[] { route.Year }) && def.BelongsTo(world) &&
            def.Has("humanitarian") && def.Has("nonviolence") && !def.Has("armed_wing") &&
            MovementLifecycle.Pressure(world, def) < def.EmergenceThreshold, route.Tag + " dormant at initial pressure");
        foreach (var id in def.Homeland)
        {
            var area = Movements.StateById(world, id);
            Check(area != null && MovementRules.OwnerOf(world, area).Tag == route.Owner &&
                MovementRules.PeopleOf(area, def, out _) >= area.Population * world.Defines.MovementMinimumAudienceShare &&
                def.Support.ContainsKey(id), route.Tag + " local audience in " + id);
        }
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Act(Campaign world, Route route)
    {
        var n = world.NationByTag(route.Tag);
        var owner = world.NationByTag(route.Owner);
        var d = MovementCatalog.Of(route.Id);
        var seat = Movements.StateById(world, d.Headquarters);
        Check(n?.Movement?.Id == d.Id && n.Landless && MovementMethods.Peaceful(world, n) &&
            Movements.HostOf(world, n) == owner && !MovementActions.CanDo(world, n, "rise", seat.MapIndex, -1),
            route.Tag + " civic emergence under pressure");
        var flag = "flag_" + route.Tag.ToLowerInvariant();
        Check(FlagCatalog.Resolve(world, n) == flag && SpriteCatalog.Has(flag), route.Tag + " own banner");
        if (route.Action == "hospital") seat.StandardOfLiving = .1f;
        if (route.Action == "lobby") n.Movement.Heat = .68f;
        var cadence = world.Defines.AiCalmCadenceDays;
        var cycle = cadence > 1 ? cadence : Math.Max(1, world.Defines.EconomyTickDays);
        Day(world, world.ElapsedDays + cycle - (world.ElapsedDays + n.Id) % cycle);
        MovementAi.Tick(world);
        Check(n.Movement.ReadyOnDay.Keys.Any(k => k == route.Action ||
            k.StartsWith(route.Action + ":", StringComparison.Ordinal)), route.Tag + " AI uses " + route.Action);

        world.ConfigureSinglePlayer(owner.Id);
        Deal("sponsor");
        Check(n.Movement.SponsoredBy.ContainsKey(owner.Id), route.Owner + " agreed to fund " + route.Tag);
        Deal("stop_sponsoring");
        Check(!n.Movement.SponsoredBy.ContainsKey(owner.Id), route.Owner + " ended the agreement");
        if (route.Action == "lobby")
        {
            Deal("authorise_referendum");
            Check(CivilIndependence.ParentConsents(world, n, owner) &&
                CivilIndependence.ResidentSupport(n, seat) < world.Defines.CivilReferendumHoldAt &&
                !MovementActions.CanDo(world, n, "referendum", seat.MapIndex, -1),
                "permission alone cannot substitute for enough resident support");
            var old = (Support: n.Movement.Support[seat.MapIndex], n.Movement.Legitimacy);
            n.Movement.Support[seat.MapIndex] = 1f;
            n.Movement.Legitimacy = .95f;
            Check(MovementActions.CanDo(world, n, "referendum", seat.MapIndex, -1), "consent and local backing enable a vote");
            Deal("revoke_referendum");
            Check(!MovementActions.CanDo(world, n, "referendum", seat.MapIndex, -1), "the host can withdraw consent");
            n.Movement.Support[seat.MapIndex] = old.Support;
            n.Movement.Legitimacy = old.Legitimacy;
        }
        world.ConfigureSinglePlayer(n.Id);
        PlayerAction(world, route, n, seat);
        Choices(world, route, n, owner);

        void Deal(string action)
        {
            world.Commands.Enqueue(new MovementDealingCommand { IssuerId = owner.Id, MovementId = n.Id, Action = action });
            world.Commands.ApplyAll(world);
        }
    }

    private static void PlayerAction(Campaign world, Route route, Nation n, ScenarioState seat)
    {
        var key = route.Action == "lobby" ? "lobby" : $"{route.Action}:{seat.MapIndex}";
        var ready = n.Movement.ReadyOnDay;
        if (ready.TryGetValue(key, out var day) && day > world.ElapsedDays) Day(world, day);
        n.Treasury = .2f;
        world.Commands.Enqueue(new MovementActionCommand
            { IssuerId = n.Id, StateMapIndex = seat.MapIndex, Action = route.Action });
        world.Commands.ApplyAll(world);
        Check(n.Treasury < .2f && ready[key] > world.ElapsedDays &&
            !MovementActions.CanDo(world, n, route.Action, seat.MapIndex, -1), route.Tag + " player pays and observes cooldown");
    }

    private static void Choices(Campaign world, Route route, Nation n, Nation owner)
    {
        var card = EventCatalog.Find(route.Card);
        var d = MovementCatalog.Of(route.Id);
        var state = n.Movement;
        n.Treasury = .2f;
        state.Heat = .25f;
        Check(card != null && card.Options.Length == 2 && card.Eligible(world, n) && !card.Eligible(world, owner) &&
            Routes.Where(r => r.Id != route.Id).All(r => EventCatalog.Find(r.Card)?.Eligible(world, n) != true),
            route.Tag + " only the matching movement can draw its card");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var keys = new[] { d.Description, "movement." + d.Id + ".state_name", card.Title, card.Description }
                .Concat(card.Options.SelectMany(o => new[] { o.Title, o.Consequence }));
            Check(n.DisplayName == Loc.TextIn(language, "movement." + d.Id + ".name") &&
                keys.All(key => Loc.TextIn(language, key) is { Length: > 0 } text && text != key),
                route.Tag + " translated names and choices in " + language);
        }
        for (int i = 0; i < card.Options.Length; i++)
        {
            var before = (n.Treasury, state.Cadres, state.Legitimacy, state.Heat, Support: state.Support.Values.Max());
            var item = EventSystem.RaiseDefinition(world, n.Id, card);
            world.Commands.Enqueue(new ResolveCampaignEventCommand { IssuerId = n.Id, EventId = item.Id, OptionIndex = i });
            world.Commands.ApplyAll(world);
            var support = state.Support.Values.Max();
            var outcome = (route.Tag, i) switch
            {
                ("HNS", 0) => n.Treasury < before.Treasury && support > before.Support,
                ("HNS", 1) => state.Cadres > before.Cadres && state.Legitimacy < before.Legitimacy,
                ("PXC", 0) => n.Treasury < before.Treasury && state.Legitimacy > before.Legitimacy,
                ("PXC", 1) => state.Cadres < before.Cadres && support > before.Support,
                ("ARC", 0) => state.Legitimacy > before.Legitimacy && state.Heat > before.Heat,
                ("ARC", 1) => n.Treasury < before.Treasury && state.Heat < before.Heat,
                ("TSC", 0) => support < before.Support && state.Heat < before.Heat,
                ("TSC", 1) => support > before.Support && state.Heat > before.Heat,
                _ => false
            };
            Check(!world.PendingEvents.Contains(item) && outcome,
                route.Tag + " player response " + (i + 1));
        }
    }
}
