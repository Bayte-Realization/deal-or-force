// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// A world can temporarily select different historical sources, cultures and map data.
/// Keep those selections only once the entire load has succeeded. Editor previews
/// always restore the active world. The caller serialises changes to these catalogues.
/// </summary>
internal sealed class ScenarioCatalogScope : IDisposable
{
    private readonly string _map = MapCatalog.ActiveMapId;
    private readonly ModLayerSpec _layer = ModOverlayPolicy.ScenarioLayer;
    private readonly IReadOnlyList<string> _folders = ScenarioContent.Folders;
    private readonly Action _history = ScenarioHistory.Capture();
    private readonly Action _personnel = MilitaryBootstrap.CapturePersonnel();
    private readonly Action _unitTypes = UnitTypeCatalog.CaptureCatalog();
    private readonly DemographyCatalog.PrimarySnapshot _peoples;
    private bool _finished;

    internal ScenarioCatalogScope(bool declarePeoples = true)
    {
        if (declarePeoples) _peoples = new DemographyCatalog.PrimarySnapshot();
    }

    internal void Commit() => _finished = true;

    public void Dispose()
    {
        if (_finished) return;
        _finished = true;
        try
        {
            if (_map != MapCatalog.ActiveMapId) MapCatalog.SetActiveMap(_map);
            var before = ModOverlayPolicy.ContentSignature;
            if (!ReferenceEquals(_layer, ModOverlayPolicy.ScenarioLayer)) ModOverlayPolicy.SetScenarioLayer(_layer);
            _history();
            ScenarioContent.Use(_folders);
            ScenarioHistory.RefreshLayerCatalogues(before);
        }
        finally
        {
            _personnel();
            _unitTypes();
            _peoples?.Restore();
        }
    }
}
