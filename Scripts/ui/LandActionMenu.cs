// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>One set of actions and terms for the region dossier and its classic view.
/// Capture the contract number when the user sees the terms, before a second tap.</summary>
internal sealed class LandActionMenu
{
    internal sealed record Choice(string Name, string Action, string Hint, string Refusal = "", bool Confirm = true);

    private readonly Campaign _world;
    private readonly Nation _player;
    private readonly Nation _owner;
    private readonly LandArrangement _agreement;
    private readonly ScenarioState _region;
    private readonly int _contract;

    public LandActionMenu(Campaign world, ScenarioState region)
    {
        _world = world;
        _player = world.Player;
        _region = region;
        _owner = world.NationByMapIndex(region.NationMapIndex);
        _agreement = LandArrangementSystem.Covering(world, region.MapIndex);
        _contract = _agreement?.Id ?? -1;
    }

    public (int Region, int Contract) Identity => (_region.MapIndex, _contract);
    public string Description => LandArrangementSystem.Describe(_world, _region);
    public string Scope => LandArrangementSystem.AgreementScope(_world, _agreement);

    public string Key(Choice option) => option.Confirm
        ? $"arr:{option.Action}:{_player.Id}:{_region.MapIndex}:{_contract}" : "";

    public LandArrangementCommand Order(Choice option) => new()
    {
        IssuerId = _player.Id, RegionMapIndex = _region.MapIndex,
        ArrangementId = _contract, Action = option.Action, Years = _world.Defines.LeaseDefaultYears
    };

    private Choice LeaseAction(string label, string action) =>
        new(label, action, LandArrangementSystem.ExitPreview(_world, _agreement, action, _region));

    public IEnumerable<Choice> Options()
    {
        if (_owner is null || _player is null) yield break;
        if (_player.Id == _owner.Id)
        {
            if (_agreement is { Kind: LandArrangementSystem.Lease, LeavingOnDay: < 0 })
                yield return LeaseAction("End the lease", "end_lease");
            yield break;
        }
        if (_owner.Movement is not null) yield break;
        if (_agreement is null)
        {
            var rent = LandArrangementSystem.FairRent(_world, new[] { _region });
            yield return new("Ask to lease it", "request_lease",
                Loc.Format("Ask {0} to let us hold this region for {1} years at {2:0.000} bn a year. Ours to garrison and to base fleets in; theirs in law.",
                    _owner.DisplayName, _world.Defines.LeaseDefaultYears, rent),
                LandArrangementSystem.LeaseRefusal(_world, _player, _region), Confirm: false);
            yield return Entry();
            yield break;
        }
        if (_agreement.HolderId != _player.Id) yield break;
        if (_agreement.Kind == LandArrangementSystem.Lease)
        {
            yield return LeaseAction("Give up the lease", "withdraw");
            if (_agreement.LeavingOnDay >= 0) yield return LeaseAction("Keep the troops there", "stay");
            yield return Entry();
            yield break;
        }
        yield return new("Withdraw the troops", "withdraw", Loc.Get("Our soldiers come home and the region goes back to its owner."));
        var refusal = LandArrangementSystem.ReferendumRefusal(_world, _player, _agreement);
        yield return new("Hold a referendum", "referendum",
            Loc.Get("A vote on joining us, counted by our soldiers, and the region is ours. Who lives there decides how much of the world believes it."), refusal);
        yield return new("Proclaim a republic", "republic",
            Loc.Get("The region declares itself a state, under our protection: theirs on paper, ours in practice. Its old country will call it a breakaway and may come back for it."), refusal);
    }

    private Choice Entry()
    {
        var hint = Loc.Format("Our soldiers take the region without a war - for our people there, from a base we hold, or because nobody is left to stop us. {0} may swallow it, or fight.",
            _owner.DisplayName);
        var split = LandArrangementSystem.ExitPreview(_world, _agreement, "send_troops", _region);
        if (split.Length > 0) hint = split + "\n" + hint;
        return new("Send troops in", "send_troops", hint, LandArrangementSystem.PresenceRefusal(_world, _player, _region));
    }
}
