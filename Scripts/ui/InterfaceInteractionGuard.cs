using Godot;
using System.Collections.Generic;

namespace DealOrForce;

/// <summary>Defer destructive background rebuilds, not simulation or explicit user actions.</summary>
public static class InterfaceInteractionGuard
{
    private const string Group = "dof_live_popup_controls";
    private const string Installed = "dof_interaction_guard_installed";
    // A held control can have FocusMode.None. Keep only instance IDs so closing a
    // workspace mid-gesture cannot keep its delegates or campaign alive.
    private static readonly List<ulong> Held = new(2);
    public static void Install(SceneTree tree)
    {
        if (tree.HasMeta(Installed)) return;
        tree.SetMeta(Installed, true);
        tree.Root.FocusExited += Held.Clear;
        tree.NodeAdded += Register;
        Scan(tree.Root);
    }
    private static void Register(Node node)
    { if (node is OptionButton or MenuButton) node.AddToGroup(Group); }
    private static void Scan(Node node)
    { Register(node); foreach (var child in node.GetChildren()) Scan(child); }
    internal static void BeginPress(BaseButton button)
    {
        var id = button.GetInstanceId();
        if (!Held.Contains(id)) Held.Add(id);
    }

    internal static void EndPress(BaseButton button) => Held.Remove(button.GetInstanceId());

    internal static bool PressIn(Control workspace) => HeldButton(workspace) is not null;

    // A real change of recipient invalidates a gesture just like a drag.
    // Never replay it at the same coordinates on the replacement control.
    internal static void CancelIn(Control workspace)
    {
        while (HeldButton(workspace) is { } button)
        {
            button.Notification((int)Control.NotificationScrollBegin);
            ButtonMotion.CancelPress(button);
        }
    }

    private static BaseButton HeldButton(Control workspace)
    {
        if (workspace is null) return null;
        for (int i = Held.Count - 1; i >= 0; --i)
        {
            if (GodotObject.InstanceFromId(Held[i]) is not BaseButton { Disabled: false } b || !b.IsVisibleInTree())
            {
                Held.RemoveAt(i);
                continue;
            }
            if (workspace == b || workspace.IsAncestorOf(b)) return b;
        }
        return null;
    }

    public static bool Busy(Control workspace) => PressIn(workspace) || BusyEditing(workspace);

    // Explicit navigation may run inside Pressed, before Godot sends ButtonUp.
    // Only the background path should wait for a held button in that case.
    internal static bool BusyEditing(Control workspace)
    {
        if (workspace is null || !workspace.IsVisibleInTree()) return false;
        return Editing(workspace) || HasOpenMenu(workspace);
    }

    private static bool Editing(Control workspace)
    {
        var focus = workspace.GetViewport().GuiGetFocusOwner();
        if (focus is null || !workspace.IsAncestorOf(focus)) return false;
        return focus is LineEdit or TextEdit or SpinBox ||
            Input.IsMouseButtonPressed(MouseButton.Left) && focus is BaseButton or Range;
    }

    private static bool HasOpenMenu(Control workspace)
    {
        foreach (var node in workspace.GetTree().GetNodesInGroup(Group))
        {
            if (node is Control control && control.IsVisibleInTree() && workspace.IsAncestorOf(node) && MenuOpen(node)) return true;
        }
        return false;
    }

    private static bool MenuOpen(Node node) => node switch
    {
        OptionButton option => option.GetPopup().Visible,
        MenuButton menu => menu.GetPopup().Visible,
        _ => false
    };
}
