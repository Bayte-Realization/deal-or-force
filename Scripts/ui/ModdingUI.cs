using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly ModLoader _modLoader = new();
    private ModApi _modApi;
    private Label _modStatus = null!;

    private void InitializeModding()
    {
        _modLoader.Discover();
        _modApi = new ModApi(message => GD.Print($"[mod-api] {message}"));
    }

    /// <summary>
    /// Compiled mods, scripts and workers belong to one world. Every place that swaps the campaign
    /// calls this: left on the world before, a mod's pass replacements stay there and the new world
    /// runs the built-in passes without a word, and a network client would desync from its host.
    /// </summary>
    private void RebindCodeMods(bool fromSave)
    {
        if (fromSave) _modLoader.RefreshUnitCatalogs(_campaign);
        _modApi.Bind(_campaign);
        _modLoader.StartCode(_modApi, _campaign, fromSave);
    }

    private void BindCampaignMods(bool applyHistory = true)
    {
        if (applyHistory && _modLoader.HasCampaignLayers)
        {
            _modLoader.ApplyCampaignData(_campaign);
            MarketSystem.Seed(_campaign);
            _campaign.History.Reset();
            _campaign.History.Capture(_campaign, true);
        }
        else if (applyHistory) _modLoader.ClearInactiveScripts();
        ApplySkinOverlay();
        RebindCodeMods(fromSave: false);
        if (_modStatus is null) return;
        _modStatus.Text = _modLoader.StatusLine;
        // What is actually loaded, and what is present but locked. The menu line has room
        // for a count; the reason a pack is not loading needs a sentence.
        var lines = new System.Collections.Generic.List<string>();
        foreach (var pack in _modLoader.Dlc.Packages)
            lines.Add($"{(pack.Active ? "✓" : "·")} {pack.Manifest.Name} {pack.Manifest.Version}" +
                (pack.Active ? "" : pack.Errors.Count > 0 ? $" — {pack.Errors[0]}" : Tr(" — not owned")));
        foreach (var package in _modLoader.Packages)
            if (!package.IsContentPack)
                lines.Add(Loc.Format("mods.loaded_item", package.Manifest.Name, package.Manifest.Version));
        if (lines.Count == 0) lines.Add(Tr("Nothing loaded beyond the base game."));
        lines.Add("");
        lines.Add(Tr("Content packs load after the base game and before mods."));
        _modStatus.TooltipText = Ui.Tip(string.Join(System.Environment.NewLine, lines));
    }
}
