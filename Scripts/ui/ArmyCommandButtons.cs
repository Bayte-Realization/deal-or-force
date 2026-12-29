// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private static string Icon(string name) =>
        Simulation.SpriteCatalog.TextureOf($"icon_{name}", $"res://game/gfx/interface/icons/icon_{name}.png");

    private Button ArmyIconButton(string caption, System.Action action, float width, float height, bool primary, string icon)
    {
        var button = ActionButton(caption, action, width, height, primary, Icon(icon));
        if (icon != "stability")
        {
            button.SetMeta("army_monochrome_icon", true);
            button.SetMeta("army_icon_sprite", "icon_" + icon);
            StyleButton(button, primary);
        }
        button.AddThemeConstantOverride("icon_max_width", ArmyTouch ? 16 : 20);
        if (ArmyTouch) button.AddThemeConstantOverride("h_separation", 4);
        button.SetMeta("army_icon_min_width", width);
        _armyCaptionIconButtons.Add(button);
        ReserveArmyIconSpace(button);
        return button;
    }

    private static void ReserveArmyIconSpace(Button button)
    {
        var textWidth = button.GetThemeFont("font").GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X;
        var padding = button.GetThemeStylebox("normal").GetMinimumSize().X;
        var iconWidth = button.Icon is null ? 0 : button.GetThemeConstant("icon_max_width") + button.GetThemeConstant("h_separation");
        var minimum = button.GetMeta("army_icon_min_width").AsSingle();
        button.CustomMinimumSize = new Vector2(Mathf.Max(minimum, textWidth + padding + iconWidth + 2), button.CustomMinimumSize.Y);
    }

    private void AddOrderButton(Container parent, string icon, ArmyOrder order, string name, string help)
    {
        var button = ActionButton(Tr(name), () =>
        {
            if (_armyStripMode != ArmyStripMode.Automatic || !CanOrderFromStrip()) return;
            LeaveArmyOrderMode();
            IssueArmyOrder(order);
        }, 0, ArmyPointOrderUsesTouch ? 44 : 33, false, Icon(icon));
        button.Name = "ArmyAuto" + order;
        button.FocusMode = FocusModeEnum.All;
        button.ClipText = true;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        ArmyCommandTip(button, name, help);
        _armyOrderButtons[order] = button;
        parent.AddChild(button);
    }

    private void AddStanceButton(Container parent, string caption, ArmyStance stance, string help)
    {
        var icon = stance switch
        {
            ArmyStance.Cautious or ArmyStance.LastStand => "stance_cautious",
            ArmyStance.Aggressive or ArmyStance.ForceAttack => "stance_aggressive",
            _ => "stability"
        };
        var button = ArmyIconButton(caption, () => IssueArmyStance(stance), 96, ArmyCommandHeight, false, icon);
        button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(14));
        button.Name = "ArmyStance" + stance;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Tip(button, help);
        _armyStanceButtons[stance] = button;
        parent.AddChild(button);
    }

    private static void ArmyCommandTip(Button button, string heading, string help)
    {
        Tip(button, help);
        button.SetMeta("loc_tip_heading", heading);
        button.TooltipText = Ui.Tip(Tr(heading) + "\n" + Tr(help));
        button.SetMeta(LocTipAppliedMeta, button.TooltipText);
    }
}
