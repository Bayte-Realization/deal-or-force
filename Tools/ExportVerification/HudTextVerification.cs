using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Exercise both the physical window and the logical canvas. A 1280 × 720
    // desktop window still lays out 1920 units at the default interface scale.
    private async Task VerifyHudText(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("HUD verification requires isolated settings.");
        var window = GetTree().Root;
        var mode = window.Mode;
        var size = window.Size;
        var language = Loc.Language;
        var scale = InterfaceScale.Chosen;
        var shell = SettingsCatalog.Chosen("ui_shell");
        var hadScale = PlayerSettings.Has(InterfaceScale.SettingId);
        var hadShell = PlayerSettings.Has("ui_shell");
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            window.Mode = Window.ModeEnum.Windowed;
            await Wait(.2);
            var world = game.VerificationWorld;
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            game.ApplySettingChoice("ui_shell", "classic");
            var country = world.NationByTag("ESP");
            world.ConfigureSinglePlayer(country.Id);
            world.IsPaused = true;
            country.WarSupport = 1;
            country.ArmyExperience = 11637.77f;
            country.PoliticalPoints = 11637.77f;
            var narrow = phone ? Platform.GodotPlatformBridge.EmulatedCanvas : new Vector2I(1280, 720);
            var desktop = new Vector2I(1920, 1080);
            foreach (var lang in new[] { "english", "russian" })
            {
                Loc.Language = lang;
                game.Call("RefreshLocalisedText");
                if (!phone)
                {
                    await CheckHudCase(game, country, desktop, 1f, 1920, lang + "-1920");
                    await CheckHudCase(game, country, narrow, 1f, 1920, lang + "-1280-scaled");
                }
                await CheckHudCase(game, country, narrow, phone ? 1f : 1.5f, narrow.X, lang + "-" + narrow.X);
                // Movement borrows the same readouts. Switching back must restore
                // the country's semantic caption and fit after another resize.
                var movement = world.Nations.First(n => n.Movement is { Landless: true });
                world.ConfigureSinglePlayer(movement.Id);
                game.VerificationShowMovement(movement);
                game.VerificationRefreshHud();
                await Wait(.35);
                Check(game.VerificationMovementClearsHud(), "movement panel clears the actual header " + lang);
                var report = game.VerificationHudTextReport(narrow.X < 1600);
                Check(report.Length == 0, "movement figures and identity fit " + lang + " " + report);
                await Capture("hud-movement-" + lang + "-" + narrow.X);
                world.ConfigureSinglePlayer(country.Id);
                game.VerificationCloseMovement();
                game.VerificationRefreshHud();
                await Wait(.2);
                Check(game.VerificationHudCaptionsRestored(), "country captions restored after movement " + lang);
                if (!phone) await CheckHudCase(game, country, desktop, 1f, 1920, lang + "-1920-restored");
            }
        }
        finally
        {
            Loc.Language = language;
            SettingsCatalog.Store(InterfaceScale.SettingId, scale);
            if (!hadScale) PlayerSettings.Clear(InterfaceScale.SettingId);
            game.ApplySettingChoice("ui_shell", shell);
            if (!hadShell) PlayerSettings.Clear("ui_shell");
            window.Size = size;
            window.Mode = mode;
            InterfaceScale.Apply(window);
        }
    }

    private async Task CheckHudCase(DealOrForceGame game, Nation country, Vector2I size, float scale,
        int logicalWidth, string label)
    {
        var world = game.VerificationWorld;
        var window = GetTree().Root;
        window.Size = size;
        SettingsCatalog.Store(InterfaceScale.SettingId, scale);
        game.Call("ApplySetting", InterfaceScale.SettingId);
        var before = CampaignFingerprint.Of(world);
        game.VerificationRefreshHud();
        await Wait(.35);
        game.VerificationRefreshHud();
        await Wait(.15);
        Check(window.Size == size && Math.Abs(game.Size.X - logicalWidth) <= 1f,
            $"{label} actual window {window.Size} and logical canvas {game.Size}");
        var report = game.VerificationHudTextReport(logicalWidth < 1600);
        Check(report.Length == 0, "all HUD captions, values and details fit " + label + " " + report);
        Check(CampaignFingerprint.Of(world) == before, "HUD fit and history reads change no campaign state");
        await Capture("hud-text-" + label);
        country.Inflation = .45f;
        country.DebtArrears = 1;
        game.VerificationRefreshHud();
        await Wait(.15);
        var stressed = game.VerificationHudTextReport(logicalWidth < 1600, stressed: true);
        Check(stressed.Length == 0, "long inflation and overdue debt details fit " + label + " " + stressed);
        country.Inflation = .018f;
        country.DebtArrears = 0;
    }
}

public partial class DealOrForceGame
{
    internal void VerificationRefreshHud()
    {
        // UI-only history samples ensure the graph competes for space as in a running campaign.
        foreach (var stat in _hudStats)
        {
            stat.Spark.Push(-14, 1);
            stat.Spark.Push(-7, 2);
        }
        RefreshTopBar(_campaign.Player);
    }

    internal bool VerificationHudCaptionsRestored() =>
        _hudStats.All(stat => stat.CaptionKey == stat.CountryCaption);

    internal bool VerificationMovementClearsHud() => _movementPanel.Visible &&
        _movementPanel.GetGlobalRect().Position.Y >= _hudTopPanel.GetGlobalRect().End.Y;

    internal string VerificationHudTextReport(bool compact, bool stressed = false)
    {
        if (!_hudTopPanel.IsVisibleInTree() || !_hudStats.Any(stat => stat.Box.IsVisibleInTree()))
            return "the Classic resource plate is hidden";
        if ((_hudStatRow.GetParent() == _hudTopStack) != compact)
            return $"wrong row layout for {Size.X:0} logical pixels";
        if (stressed && (_publicDebt?.Delta?.IsVisibleInTree() != true ||
            _publicDebt.FullDelta != Tr("Overdue payments") || _inflation?.Delta?.IsVisibleInTree() != true ||
            _inflation.FullDelta != Tr("above the comfortable rate")))
            return "the overdue and inflation readouts did not both update on screen";
        var panel = _hudTopPanel.GetGlobalRect();
        // A figure waiting in the drawer behind "…" is not on the plate (step 2 of the interface plan).
        foreach (var stat in _hudStats.Where(stat => stat.Box.IsVisibleInTree()))
        foreach (var label in new[] { stat.Caption, stat.Value, stat.Delta })
        {
            if (!label.Visible || label.Text.Length == 0) continue;
            var needed = label.GetThemeFont("font").GetStringSize(label.Text, HorizontalAlignment.Left, -1,
                label.GetThemeFontSize("font_size")).X;
            if (needed > label.Size.X + 1) return stat.CountryCaption + ": " + label.Text +
                $" needs {needed:0.0}, has {label.Size.X:0.0}";
            var rect = label.GetGlobalRect();
            if (rect.Position.Y < panel.Position.Y || rect.End.Y > panel.End.Y + 1 || rect.End.X > panel.End.X)
                return stat.CountryCaption + ": outside top panel";
            if (_hudDatePlate.IsVisibleInTree() && _hudDatePlate.GetGlobalRect().Intersects(rect))
                return stat.CountryCaption + ": overlapped by date and inbox";
        }
        if (_campaign.Player?.Movement is { Landless: true }) return VerificationMovementReadouts();
        var support = Loc.Format("war support {0}", Fmt.Percent(_campaign.Player.WarSupport));
        if (!_stability.Delta.TooltipText.Contains(support) ||
            !_stability.Delta.Text.Contains(Fmt.Percent(_campaign.Player.WarSupport)))
            return "war support missing from text or full tooltip";
        return "";
    }

    private string VerificationMovementReadouts()
    {
        if (_hudSecondRow)
        {
            var required = _identity.GetThemeFont("font").GetStringSize(_identity.Text,
                fontSize: _identity.GetThemeFontSize("font_size")).X;
            if (required > _identity.Size.X + 1f || _identity.GetGlobalRect().Intersects(_hudDatePlate.GetGlobalRect()) ||
                _identity.GetGlobalRect().Intersects(_hudStatRow.GetGlobalRect()))
                return $"movement identity needs {required}, got {_identity.GetGlobalRect()} ahead of {_hudDatePlate.GetGlobalRect()}";
        }
        var title = _movementPanel.FindChild("MovementIdentity", true, false) as Label;
        if (title?.IsVisibleInTree() != true || title.Text != _campaign.Player.DisplayName)
            return "the movement title differs from its active identity";
        var labels = _movementPanel.FindChildren("MovementFigureCaption_*", "Label", true, false).OfType<Label>().ToArray();
        if (labels.Length < 5 || !labels.Any(l => l.Name == "MovementFigureCaption_movement_support"))
            return "the movement's readiness count is missing";
        foreach (var label in labels.Append(title))
            if (label.ClipText || label.GetVisibleLineCount() != label.GetLineCount() || label.Size.Y + 1 < label.GetMinimumSize().Y)
                return "clipped movement heading " + label.Text;
        if (_population.CaptionKey != "Support" || _population.Caption.TooltipText != Ui.Tip(Tr("Support")))
            return "the regional support caption lost its meaning";
        return "";
    }
}
