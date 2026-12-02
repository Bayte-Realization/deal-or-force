using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>The way from the chronicle's chapters to the film of the map, in the shell's own dress.</summary>
internal static class ShellFilmButton
{
    public static Button Create(ShellContext ctx)
    {
        var touch = ctx.IsTouchMode?.Invoke() ?? (Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        var button = new Button
        {
            Name = "ShellMapFilmButton",
            Text = Loc.Get("film.open"),
            CustomMinimumSize = new Vector2(0, touch ? 44 : 30),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = Ui.Tip(Loc.Get("film.subtitle"))
        };
        button.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.plate_top", 0.72f, "shell.engrave", 0.75f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 4));
        var hover = Ui.ChromeBox("shell.plate_hover", 0.90f, "shell.brass_hi", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 4);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        button.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(touch ? 14 : 13));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        button.Pressed += () =>
        {
            ctx.PlayCue?.Invoke("ui_select");
            ctx.OpenMapFilm?.Invoke();
        };
        return button;
    }
}
