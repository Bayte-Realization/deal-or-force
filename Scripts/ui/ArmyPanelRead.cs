// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // The modal can close on a frame where the simulation still owns the
    // world. Remember the panels even while hidden, never the old selection.
    private Campaign _armyReadWorld;
    private bool _armyReadQueued, _readRoster, _readPlanning;

    private bool ArmyReadNeeded => _campaign != null && _simRunner is { IsActive: true } &&
        ReferenceEquals(_simRunner.Campaign, _campaign) && !_campaign.AccessGate.IsHeldByCurrentThread;

    private void RequestArmyRead(bool roster)
    {
        if (_armyReadWorld != _campaign) _readRoster = _readPlanning = false;
        _armyReadWorld = _campaign;
        _readRoster |= roster;
        _readPlanning |= !roster;
        if (!_armyReadQueued) TryDrawArmyViews();
    }

    private void TryDrawArmyViews()
    {
        _armyReadQueued = false;
        var world = _armyReadWorld;
        _armyReadWorld = null;
        if (world == null || world != _campaign) return;
        if (!IsInsideTree()) return;
        if (!world.TryEnterRead(0, requestWindowOnMiss: true))
        {
            _armyReadWorld = world;
            _armyReadQueued = true;
            GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(TryDrawArmyViews), (uint)ConnectFlags.OneShot);
            return;
        }

        try
        {
            if (_readRoster) RefreshArmyPanel();
            if (_readPlanning) RefreshPlanningBar();
        }
        finally { world.ExitRead(); }
    }
}
