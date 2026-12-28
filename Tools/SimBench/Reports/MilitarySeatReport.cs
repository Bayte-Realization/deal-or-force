using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>One human seat, one unmodified 2024 world. The bench dispatches
/// campaign commands and observes an outcome. No state is injected into the war.</summary>
internal sealed partial class MilitarySeatReport
{
    private const string Flag = "--military-seats";
    private enum Profile { Auto, Defend, Reserve, Mobilise, Ally, Recruit, Rally, Advance }
    private readonly Campaign _game;
    private readonly Nation _seat, _other;
    private readonly Profile _profile;
    private readonly ushort[] _initial;
    private readonly ushort[] _initialOwners;
    private StrategicWar _war;
    private readonly HashSet<int> _stance = new(), _orders = new();
    private int _participants;
    private bool _tested;
    private bool RequireLand { get; init; }
    private bool MovementStart { get; init; }

    [SimBenchReport(Flag, SimBenchPhase.PreCampaign, Order = 556,
        Description = "2024 human seat. Tags, Auto/Defend/Reserve/Mobilise/Ally/Recruit/Rally/Advance, declaration day or wait, optional --movement-start, --require-land, --front-log, --counter-day N or --legals for paid airlift and relief with Mobilise.")]
    internal static int Run(SimBenchContext ctx)
    {
        var entry = ScenarioLibrary.Find("2024");
        var first = ctx.Arg(Flag);
        var second = ctx.Arg(Flag, 2);
        var when = ctx.Arg(Flag, 4);
        var day = -1;
        var counterDay = 0;
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second) || first == second ||
            !Enum.TryParse<Profile>(ctx.Arg(Flag, 3), true, out var profile) || !Enum.IsDefined(profile) ||
            ctx.Has("--counter-day") && (profile != Profile.Rally || !int.TryParse(ctx.Arg("--counter-day"), out counterDay) || counterDay < 0) ||
            when != "wait" && (!int.TryParse(when, out day) || day < 0))
        {
            Console.Error.WriteLine("Example: 600 730 --military-seats SDF SYR Defend 0");
            return 2;
        }
        bool relief = ctx.Has("--legals");
        if (relief && (profile != Profile.Mobilise || ctx.Has("--movement-start")))
        {
            Console.Error.WriteLine("--legals requires Mobilise and a settled opening.");
            return 2;
        }
        var game = ScenarioLibrary.Create(entry, ctx.Seed);
        if (!ScenarioWorldCheck.AttachMap(game, out var message)) throw new InvalidOperationException(message);
        var seat = game.NationByTag(first);
        var opponent = game.NationByTag(second);
        if (seat is null || opponent is null || seat.Id == opponent.Id) return 2;
        if (ctx.Has("--movement-start") && (seat.Movement is null || game.HasOwnedLand(seat)))
        {
            Console.Error.WriteLine("--movement-start requires a movement without land at the opening.");
            return 2;
        }
        game.ConfigureSinglePlayer(seat.Id);
        game.IsPaused = false;
        Console.WriteLine($"SEAT seed={ctx.Seed} limit={ctx.Days} actor={seat.Tag} rival={opponent.Tag} plan={profile} declare={when} map={game.MapId}");
        var run = new MilitarySeatReport(game, seat, opponent, profile)
        {
            RequireLand = ctx.Has("--require-land"),
            MovementStart = ctx.Has("--movement-start"),
            LegalRelief = relief,
            FrontLog = relief || profile == Profile.Rally || ctx.Has("--front-log"),
            CounterDay = counterDay
        };
        return run.Play(ctx.Days, day);
    }

    private MilitarySeatReport(Campaign game, Nation seat, Nation other, Profile profile)
    {
        _game = game;
        _seat = seat;
        _other = other;
        _profile = profile;
        _initial = game.ProvinceController.ToArray();
        _initialOwners = game.ProvinceMap.ProvinceToNation.ToArray();
        _war = ActivePair();
    }

    private StrategicWar ActivePair() => _game.Wars.FirstOrDefault(w => !w.Ended && w.Opposes(_seat.Id, _other.Id));

    private int Play(int limit, int day)
    {
        bool configured = !MovementStart || !_seat.Landless;
        if (configured) Configure();
        for (int t = 0; t <= limit; ++t)
        {
            if (t > 0) Advance();
            if (!configured)
            {
                if (!TryMovementStart()) continue;
                Configure();
                configured = true;
                if (day >= 0) day += t;
            }
            _war ??= ActivePair();
            if (_war is null && t == day)
            {
                Declare();
                _war = ActivePair();
            }
            if (_war is null && t == day) break;
            if (_war is not null) _participants = Math.Max(_participants, _war.BelligerentCount);
            if (FrontLog) ObserveFront();
            Orders();
            if (LegalRelief) RelievePost();
            if (_war is { Ended: false }) SeekSettlement();
            if (_war is { Ended: true } || _game.Fallen.Contains(_seat.Id)) break;
        }
        var won = _war is { Ended: true } && _war.WinnerId == _seat.Id;
        var winner = _game.NationById(_war?.WinnerId ?? -1)?.Tag ?? "-";
        Console.WriteLine($"RESULT day={_game.ElapsedDays} start={_war?.StartedDay} won={won} winner={winner} " +
            $"peak={_participants} annexed={_war?.AnnexedProvinces} checked={_tested} hash={CampaignFingerprint.Of(_game)}");
        if (FrontLog) HomeReport("SETTLED");
        if (LegalRelief) ReliefReport();
        if (!won || !_tested) return 1;
        for (int i = 1; i <= 35; i++) Advance();
        if (FrontLog) HomeReport("AFTER");
        if (LegalRelief) ReliefReport();
        Console.WriteLine($"FOLLOW day={_game.ElapsedDays} held={Gained()} activeWars={_game.Wars.Count(w => !w.Ended && w.Involves(_seat.Id))}");
        if (!RequireLand) return 0;
        var retained = _awarded.Count(p => _game.ProvinceMap.ProvinceToNation[p] == _seat.MapIndex);
        Console.WriteLine($"TITLES day={_game.ElapsedDays} gained={retained} signed={_awarded.Length}");
        return retained > 0 ? 0 : 1;
    }

    private void Advance()
    {
        int day = _game.ElapsedDays;
        _game.TickDay();
        if (_game.ElapsedDays != day + 1 || _game.SimulationFault.Length > 0)
            throw new InvalidOperationException("Day did not advance cleanly. " + _game.SimulationFault);
    }

    private int Gained() => _game.ProvinceController.Where((owner, i) =>
        owner == _seat.MapIndex && _initial[i] == _other.MapIndex).Count();
}
