using System;
using System.Collections;
using System.Reflection;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Called only by the optional verification probe on the engine thread.
    // The test owns its roots. The current campaign and any open menu stay put.
    public string VerificationSessionLifecycle()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var scale = typeof(InterfaceScale).GetField(nameof(InterfaceScale.Changed), flags);
        var languages = typeof(LanguageRows).GetField("Live", flags);
        if (scale is null || languages is null) return "Cannot read the subscription counters.";
        var languageSetting = SettingsCatalog.Of(LanguageRows.SettingId);
        if (languageSetting is null) return "No language setting available in the active catalogue.";
        int Handlers() => (scale.GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;
        int Lists() => ((ICollection)languages.GetValue(null)).Count;
        int startHandlers = Handlers(), startLists = Lists();
        void Check(string where, bool attached)
        {
            int handlerDelta = Handlers() - startHandlers, listDelta = Lists() - startLists;
            if (handlerDelta != (attached ? 2 : 0) || listDelta != (attached ? 1 : 0))
                throw new InvalidOperationException($"{where}: scale delta {handlerDelta}, language rows delta {listDelta}");
        }

        var sandbox = new Control { Name = "SessionLifetimeProbe", Visible = false };
        var rows = new VBoxContainer { Name = "ProbeRows" };
        try
        {
            var left = new Control { Name = "ProbeLeft" };
            var right = new Control { Name = "ProbeRight" };
            sandbox.AddChild(left);
            sandbox.AddChild(right);
            AddChild(sandbox);
            ScreenHeader(rows, "Probe", "");
            var note = new Label { Name = "ProbeNote", Text = "Probe" };
            rows.AddChild(note);
            FoldOnShortCanvas(note);
            LanguageRows.Build(languageSetting, rows, _ => { });
            Check("before insertion", false);
            left.AddChild(rows);
            Check("entered", true);
            for (int i = 0; i < 12; i++)
            {
                var parent = i % 2 == 0 ? right : left;
                rows.Reparent(parent, false);
                Check("reparent " + i, true);
                parent.RemoveChild(rows);
                Check("parked " + i, false);
                parent.AddChild(rows);
                Check("returned " + i, true);
            }
            RemoveChild(sandbox);
            Check("whole subtree removed", false);
            return "";
        }
        catch (Exception e) { return e.Message; }
        finally
        {
            if (IsInstanceValid(rows) && rows.GetParent() is null) rows.QueueFree();
            if (IsInstanceValid(sandbox))
            {
                if (sandbox.GetParent() == this) RemoveChild(sandbox);
                sandbox.QueueFree();
            }
        }
    }
}
