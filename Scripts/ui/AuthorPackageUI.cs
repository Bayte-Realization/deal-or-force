using System;
using System.IO;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal static string AuthorPackageName(string root)
    {
        var folder = Path.GetFileName(root);
        return folder == "editor_workspace" ? Tr("Editor workspace") : folder;
    }

    private void AddAuthorPackageBar(BoxContainer host, Action reopen, Label heading = null, float height = 32)
    {
        var bar = new HBoxContainer { Name = "AuthorPackageBar" };
        host.AddChild(bar);
        var destination = Title(Loc.Format("Editing mod: {0}", AuthorPackageName(AuthorRoot)), 13, Ui.Colour("text.caption"));
        destination.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        destination.TooltipText = Ui.Tip(AuthorRoot);
        var picker = ActionButton("Create / select mod", () => ConfirmAuthorExit(() => OpenAuthorPackagePicker(reopen)), 210, height);
        if (heading is null)
        {
            destination.AutowrapMode = TextServer.AutowrapMode.Off;
            destination.CustomMinimumSize = new Vector2(0, 32);
            destination.ClipText = true;
            bar.AddChild(destination);
        }
        else
        {
            // In the touch scenario library the mod name fits below the title
            // beside the actions, leaving the full card list its own height.
            bar.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var words = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            words.AddThemeConstantOverride("separation", 0);
            bar.AddChild(words);
            words.AddChild(heading);
            destination.Name = "AuthorPackageDestination";
            destination.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            destination.MaxLinesVisible = 2;
            destination.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            words.AddChild(destination);
            picker.Name = "WorkshopChooseMod";
            picker.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        bar.AddChild(picker);
    }

    private void OpenAuthorPackagePicker(Action reopen)
    {
        if (!IsInstanceValid(_authorCanvas)) return;
        ShowPackagePicker(_authorCanvas, AuthorRoot, AuthorModsRoot, root =>
        {
            _authorSelectedRoot = root;
            _authorDirty = false;
            reopen();
        });
    }

    internal static void ShowPackagePicker(Node host, string authorRoot, string modsRoot, Action<string> selected)
    {
        var dialog = new Window { Name = "AuthorPackagePicker", Title = Tr("Create / select mod"),
            Size = new Vector2I(640, 460), MinSize = new Vector2I(480, 400), Exclusive = true,
            Theme = ScenarioEditorTheme.Create() };
        host.AddChild(dialog);
        var surface = new Panel();
        dialog.AddChild(surface);
        surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        surface.AddThemeStyleboxOverride("panel", ScenarioEditorTheme.Surface("shell.background", "shell.border", 0));
        surface.MouseFilter = Control.MouseFilterEnum.Ignore;
        var rows = new VBoxContainer { OffsetLeft = 16, OffsetTop = 12, AnchorRight = 1, AnchorBottom = 1,
            OffsetRight = -16, OffsetBottom = -12 };
        dialog.AddChild(rows);
        var info = Title("Packages are saved to your Documents mods folder. Enable a new mod in the launcher before starting a new campaign.", 13, Ui.Colour("text.muted"));
        info.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(info);
        var existing = new OptionButton { Name = "AuthorExistingPackages", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddChild(existing);
        var error = Title("", 13, Ui.Colour("state.warning"));
        error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var packages = Array.Empty<ModWorkspaceEntry>();
        try
        {
            ContentWorkbench.EnsureMod(authorRoot);
            packages = System.Linq.Enumerable.ToArray(ModWorkspace.Discover(modsRoot));
            foreach (var package in packages) existing.AddItem(package.Name + " · " + package.Id);
        }
        catch (Exception e) { error.Text = e.Message; }
        void Select(string root)
        {
            dialog.QueueFree();
            selected(root);
        }
        var choose = ScenarioButton("Use selected mod", () =>
        {
            if (existing.Selected >= 0 && existing.Selected < packages.Length) Select(packages[existing.Selected].Root);
        }, 34);
        choose.Disabled = packages.Length == 0;
        rows.AddChild(choose);
        rows.AddChild(new HSeparator());
        rows.AddChild(Title("New mod ID", 13, Ui.Colour("text.caption")));
        var id = new LineEdit { Name = "AuthorNewModId", PlaceholderText = "my_mod", MaxLength = 64 };
        rows.AddChild(id);
        rows.AddChild(Title("New mod name", 13, Ui.Colour("text.caption")));
        var name = new LineEdit { Name = "AuthorNewModName", MaxLength = 120 };
        rows.AddChild(name);
        rows.AddChild(ScenarioButton("Create mod", () =>
        {
            try { Select(ModWorkspace.Create(modsRoot, id.Text.Trim(), name.Text).Root); }
            catch (Exception e) { error.Text = Loc.Get(e.Message); }
        }, 36, true));
        rows.AddChild(error);
        rows.AddChild(ScenarioButton("Cancel", () => dialog.QueueFree(), 32));
        dialog.CloseRequested += () => dialog.QueueFree();
        dialog.PopupCentered();
    }
}
