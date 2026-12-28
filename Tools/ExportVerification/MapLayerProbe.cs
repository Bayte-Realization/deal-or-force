// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

// Developer-only, for one disposable restored campaign on a paused globe.
// Change the view masks, never the number of countries, orders or strategic objects.
internal static class MapLayerProbe
{
    private readonly record struct Item(VisualInstance3D Visual, uint Mask, string Group)
    {
        public void Set(string omit)
        {
            if (!GodotObject.IsInstanceValid(Visual)) return;
            bool hide = omit == Group || omit == "terrain-only" && Group != "surface"
                || omit == "no-text" && (Visual is Label3D || Group == "countries");
            var target = hide ? 0u : Mask;
            if (Visual.Layers != target) Visual.Layers = target;
        }
    }

    private static string Layer(string name) => name switch
    {
        "CapitalMarkers" => "capitals",
        "Cities" or "CityMiniatures3D" => "cities",
        "ArmyMarkers" => "army",
        "CountryLabels" => "countries",
        "RegionLabels" => "regions",
        "MovementHeadquarters" => "movements",
        "LongRangeBases" => "support",
        "FleetMarkers" => "fleet",
        "BattleMarkers" => "battles",
        "EventPulses" or "TradeTraffic" => "traffic",
        _ => "surface"
    };

    internal static async Task Run(GlobePresentation globe, SubViewport view, int frames)
    {
        var scene = globe.GetTree();
        async Task Draw()
        {
            globe.WakeGlobeRendering();
            await scene.ToSignal(scene, SceneTree.SignalName.ProcessFrame);
        }
        for (int i = 0; i < 10; ++i) await Draw();
        var all = new List<Item>();
        foreach (Node root in view.GetNode<Node3D>("GlobeWorld").GetChildren())
        {
            string key = Layer(root.Name);
            int before = all.Count;
            void Walk(Node value)
            {
                if (value is VisualInstance3D visual and not Light3D) all.Add(new(visual, visual.Layers, key));
                foreach (var child in value.GetChildren()) Walk(child);
            }
            Walk(root);
            if (all.Count > before)
                GD.Print($"MAP_BRANCH group={key} node={root.Name} visuals={all.Count - before}");
        }

        string[] groups = all.GroupBy(x => x.Group).OrderByDescending(g => g.Count())
            .Where(g => g.Key != "surface" && g.Count() >= 10).Select(g => g.Key).ToArray();
        int Count(Viewport.RenderInfo query) => view.GetRenderInfo(Viewport.RenderInfoType.Visible, query);
        async Task Measure(string omit)
        {
            foreach (var item in all) item.Set(omit);
            for (int i = 0; i < 4; ++i) await Draw();
            var draw = new double[frames];
            var walls = new double[frames];
            var gc = GC.GetTotalPauseDuration();
            var previous = Stopwatch.GetTimestamp();
            for (int i = 0; i < frames; ++i)
            {
                await Draw();
                var now = Stopwatch.GetTimestamp();
                walls[i] = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
                previous = now;
                draw[i] = globe.MeasuredRenderCpuMs;
            }
            var pause = (GC.GetTotalPauseDuration() - gc).TotalMilliseconds;
            Array.Sort(draw);
            Array.Sort(walls);
            GD.Print(FormattableString.Invariant($"MAP_COST omit={omit} frames={frames} wall_ms={walls[frames/2]:F2} render_ms={draw[frames/2]:F2} wall_max={walls[^1]:F2} gc_ms={pause:F2} objects={Count(Viewport.RenderInfo.ObjectsInFrame)} calls={Count(Viewport.RenderInfo.DrawCallsInFrame)} vertices={Count(Viewport.RenderInfo.PrimitivesInFrame)}"));
        }

        try
        {
            foreach (var group in all.GroupBy(x => (x.Group, x.Visual.GetType().Name)))
                GD.Print($"MAP_CLASS group={group.Key.Group} type={group.Key.Name} count={group.Count()} visible={group.Count(x => x.Visual.IsVisibleInTree())}");
            await Measure("all");
            await Measure("terrain-only");
            await Measure("no-text");
            foreach (string key in groups) await Measure(key);
            await Measure("all");
        }
        finally
        {
            foreach (var item in all) item.Set("all");
            globe.WakeGlobeRendering();
        }
    }
}

public partial class GlobePresentation
{
    internal string VerificationCountrySignature()
    {
        var text = new System.Text.StringBuilder();
        int visible = 0;
        foreach (var (index, label) in _countryLabelCache.OrderBy(pair => pair.Key))
        {
            bool shown = _countryLabelGroups[index].IsVisibleInTree();
            if (shown) ++visible;
            text.Append(index).Append(shown ? '+' : '-').Append(label.Text).Append('\n');
        }
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        var digest = Convert.ToHexString(hash);
        GD.Print($"MAP_NAMES placed={_countryLabelCache.Count} visible={visible} hash={digest}");
        return digest;
    }
}
