// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private Button _releaseButton;
    private Control _releaseNotes;
    private bool _restoreModActions;

    // Use the existing space below the music strip and the phone's mod actions.
    // The full-width alignment box must not intercept taps over the command column.
    private void BuildReleaseFooter(Label mark)
    {
        bool touch = IsMobileOrTouchPlatform;
        var footer = new HBoxContainer
        {
            Name = "ReleaseFooter", Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = MouseFilterEnum.Ignore, GrowVertical = GrowDirection.Begin
        };
        footer.AddThemeConstantOverride("separation", 16);
        AddChild(footer);
        footer.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        footer.OffsetRight = -24;
        footer.OffsetBottom = -6;
        footer.OffsetTop = footer.OffsetBottom - (touch ? TouchQuietHeight : 36);
        _menu.VisibilityChanged += () =>
        {
            if (IsInstanceValid(footer)) footer.Visible = _menu.Visible;
        };

        _releaseButton = MenuAction("What's new", OpenReleaseNotes, touch ? TouchQuietHeight : 36);
        _releaseButton.Name = "ReleaseNotesOpen";
        _releaseButton.CustomMinimumSize = new Vector2(touch ? 178 : 144, _releaseButton.CustomMinimumSize.Y);
        footer.AddChild(_releaseButton);

        var stamp = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        stamp.AddThemeConstantOverride("separation", 2);
        footer.AddChild(stamp);
        if (touch)
        {
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            stamp.AddChild(mark);
        }
        var version = MenuCaption(GameBuildInfo.VersionLabel, 12, MenuChromeTheme.PaperFaint);
        MenuChromeTheme.StyleExistingLabel(version, 12, MenuChromeTheme.PaperFaint, tabular: true);
        version.Name = "GameVersion";
        version.HorizontalAlignment = HorizontalAlignment.Right;
        version.MouseFilter = MouseFilterEnum.Ignore;
        stamp.AddChild(version);
    }

    private void OpenReleaseNotes()
    {
        if (_releaseNotes is not null || !_menu.Visible) return;
        _releaseNotes = ReleaseNotesView.Open(this, IsMobileOrTouchPlatform, CloseReleaseNotes);
        _restoreModActions = _modActions.Visible;
        _modActions.Hide();
        _menu.Hide();
    }

    private void CloseReleaseNotes()
    {
        if (_releaseNotes is null) return;
        _releaseNotes.Hide();
        _releaseNotes.QueueFree();
        _releaseNotes = null;
        _menu.Show();
        _modActions.Visible = _restoreModActions;
        _releaseButton.GrabFocus();
    }
}
