// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private PanelContainer _sessionNotice;

    private static SaveMetadata LatestMenuSave()
    {
        var root = DealOrForceGame.ResolveSaveRoot();
        if (!System.IO.Directory.Exists(root)) return null;
        var saves = SaveSystem.List(root);
        return saves.Count == 0 ? null : saves[0];
    }

    private void OfferSessionRecovery(SaveMetadata latest)
    {
        // An explicitly requested previous-version archive takes precedence.
        if (!BootCrashDiagnostics.TakeRecoveryNotice() || !_menu.Visible) return;
        _sessionNotice = new PanelContainer { Name = "SessionRecoveryCard" };
        MenuChromeTheme.StyleArchitecturalPlate(_sessionNotice, brassCorners: true, padX: 16, padY: 14);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 6);
        _sessionNotice.AddChild(body);
        body.AddChild(RecoveryLine(Loc.Get("session.recovery.title"), 17, MenuChromeTheme.BrassHi, true));
        body.AddChild(MenuChromeTheme.CreateEngravedRule("RecoveryRule", 2f));
        AddRecoverySave(body, latest);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        actions.AddChild(RecoveryButton("session.recovery.archive", ShowArchive, true));
        actions.AddChild(RecoveryButton("Close", DismissSessionNotice, false));
        body.AddChild(actions);
        AddChild(_sessionNotice);
        _menu.VisibilityChanged += DismissSessionNotice;
        Resized += FitSessionNotice;
        FitSessionNotice();
    }

    private static void AddRecoverySave(VBoxContainer body, SaveMetadata latest)
    {
        if (latest is null)
        {
            body.AddChild(RecoveryLine(Loc.Get("session.recovery.empty"), 14, MenuChromeTheme.Paper));
            return;
        }
        var when = Loc.Get("session.recovery.latest");
        if (latest.SavedUtc != default) when += " · " + latest.SavedUtc.ToLocalTime().ToString("g");
        body.AddChild(RecoveryLine(when, 14, MenuChromeTheme.PaperDim));
        body.AddChild(RecoveryLine(latest.ContinueLine(), 15, MenuChromeTheme.Paper));
    }

    private static Label RecoveryLine(string text, int size, Color ink, bool bold = false)
    {
        var line = new Label
        {
            Text = text.Replace('\r', ' ').Replace('\n', ' '),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true
        };
        MenuChromeTheme.StyleExistingLabel(line, size, ink, serif: false, bold: bold);
        return line;
    }

    private Button RecoveryButton(string key, Action action, bool primary)
    {
        var button = MenuAction(key, action, IsMobileOrTouchPlatform ? TouchQuietHeight : 42, primary);
        button.Name = primary ? "RecoveryArchive" : "RecoveryDismiss";
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return button;
    }

    private void FitSessionNotice()
    {
        var view = Size.X > 100 && Size.Y > 100 ? Size : GetViewportRect().Size;
        float margin = IsMobileOrTouchPlatform ? 36 : 24;
        float beside = view.X - _menu.GetRect().End.X - margin * 2;
        float width = MathF.Min(452, beside >= 300 ? beside : view.X - margin * 2);
        _sessionNotice.Size = new Vector2(MathF.Max(1, width), 0);
        _sessionNotice.Position = new Vector2(view.X - margin - _sessionNotice.Size.X, margin);
    }

    private void DismissSessionNotice()
    {
        if (_sessionNotice is null) return;
        _menu.VisibilityChanged -= DismissSessionNotice;
        Resized -= FitSessionNotice;
        _sessionNotice.Hide();
        _sessionNotice.QueueFree();
        _sessionNotice = null;
    }
}
