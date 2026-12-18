using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The parts every serious screen is made of: a document head, a section rule, a figure with a
/// unit and a delta, and a fact row with a status edge.
///
/// Why these four and not a new theme. The interface had colour, spacing and panels, and no
/// vocabulary: every screen invented its own heading, its own way of showing a number, and its
/// own way of saying "this is unavailable". That is what makes a set of panels read as a set of
/// panels rather than as one document. A screen built from these parts looks like the last
/// screen because it is made of the same things - and a change to the head is a change to every
/// screen at once.
/// </summary>
public partial class DealOrForceGame
{
    // A descendant also exits when its parent is freed. The descendant itself need
    // not be queued for deletion. Reparenting disconnects and reconnects once.
    internal static void WhileInTree(Node view, Action subscribe, Action unsubscribe)
    {
        bool attached = false;
        void Enter()
        {
            if (attached) return;
            attached = true;
            subscribe();
        }
        void Leave()
        {
            if (!attached) return;
            attached = false;
            unsubscribe();
        }
        view.TreeEntered += Enter;
        view.TreeExiting += Leave;
        if (view.IsInsideTree()) Enter();
    }

    /// <summary>
    /// The new shell's style kit for every window: its own when the shell is up, a standalone one
    /// otherwise (the classic HUD, the screens built before the shell). The kit is only textures,
    /// fonts and boxes, so both draw a window exactly as the shell's Economy draws its own - which is
    /// the point: one look for every menu (5 December 2026, the owner's "two styles" complaint).
    /// </summary>
    internal ShellContext ChromeKit => _shell?.Context ?? SharedChromeKit;

    /// <summary>The kit for static callers (the button styles) and for any window built without the shell.</summary>
    internal static ShellContext SharedChromeKit => _sharedChromeKit ??= new ShellContext
    {
        GetViewportSize = () => (Engine.GetMainLoop() as SceneTree)?.Root?.GetVisibleRect().Size ?? new Vector2(1920f, 1080f)
    };

    private static ShellContext _sharedChromeKit;

    /// <summary>
    /// The head of a workspace, laid out as the new shell lays its own: the title and a sentence of
    /// purpose on the left, the screen's buttons on the right, one row, then a single hairline.
    ///
    /// Taken from the two styles the game had: the shell's compact row (the old head stacked a
    /// frieze, filigree, corner ticks and an engraved rule and took a sixth of a phone's height) and
    /// the old head's purpose sentence, which teaches what the screen is for and is kept whole -
    /// it wraps, it is never cut to an ellipsis. Titles are set in title case in the shell's serif;
    /// the shouting capitals of half the old heads are gone with the frieze, and `upper` no longer
    /// sets one in capitals (a caller still passing it gets the same head as everyone else).
    /// </summary>
    private PanelContainer ScreenHeader(VBoxContainer rows, string title, string subtitle,
        bool upper = false, params Control[] right)
    {
        var kit = ChromeKit;
        var header = new PanelContainer { Name = "ScreenHeader", ClipContents = true };
        header.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        rows.AddChild(header);
        var margin = new MarginContainer { Name = "ScreenHeaderMargin" };
        margin.AddThemeConstantOverride("margin_left", 0);
        margin.AddThemeConstantOverride("margin_right", 0);
        margin.AddThemeConstantOverride("margin_top", 2);
        margin.AddThemeConstantOverride("margin_bottom", 6);
        header.AddChild(margin);
        var line = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        line.AddThemeConstantOverride("separation", 12);
        margin.AddChild(line);

        var words = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        words.AddThemeConstantOverride("separation", 2);
        line.AddChild(words);
        var head = Title(title, (int)Ui.Metric("ui.font.screen_title", 22), Ui.Colour("shell.paper"));
        head.Name = "ScreenHeaderTitle";
        // A page title is read, not scanned: it may take the width it needs and wrap once.
        head.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        head.AddThemeFontOverride("font", kit.Font("shell.serif_semibold"));
        head.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.screen_title", 22)));
        words.AddChild(head);
        if (!string.IsNullOrEmpty(subtitle))
        {
            var purpose = Title(subtitle, (int)Ui.Metric("ui.font.body", 12), Ui.Colour("shell.paper_muted"));
            purpose.Name = "ScreenHeaderSubtitle";
            purpose.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            purpose.AddThemeFontOverride("font", kit.Font("shell.sans"));
            words.AddChild(purpose);
        }

        if (right.Length > 0)
        {
            var figures = new HBoxContainer { Name = "ScreenHeaderFigures", SizeFlagsVertical = SizeFlags.ShrinkCenter };
            figures.AddThemeConstantOverride("separation", 8);
            foreach (var control in right)
            {
                control.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                if (control is Button { Icon: null, Text: "×" or "?" } glyph)
                {
                    glyph.SetMeta(CornerGlyphMeta, true);
                    StyleCornerGlyph(glyph);
                }
                figures.AddChild(control);
            }
            line.AddChild(figures);
        }

        var rule = ShellContext.CreateRuledLine(title?.Length ?? 0, "shell.rule", 1f, 3f);
        rule.Name = "ScreenHeaderRule";
        rows.AddChild(rule);
        HeaderFit.Attach(header, line, words, head, words.GetNodeOrNull<Label>("ScreenHeaderSubtitle"));
        return header;
    }

    /// <summary>
    /// A sentence explaining a section: whole on a tall canvas, one line on a short one (the whole of it
    /// in the tooltip). Two or three wrapped lines over every section of Trade took the room its goods
    /// table needed on a phone (fit pass, 5 December 2026).
    /// </summary>
    private static void FoldOnShortCanvas(Label note)
    {
        if (note is null) return;
        void Fit()
        {
            if (!IsInstanceValid(note)) return;
            var compact = InterfaceScale.CompactCanvas;
            note.AutowrapMode = compact ? TextServer.AutowrapMode.Off : TextServer.AutowrapMode.WordSmart;
            note.ClipText = compact;
            note.TextOverrunBehavior = compact ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming;
            note.TooltipText = compact ? note.Text : "";
        }
        Fit();
        WhileInTree(note, () => InterfaceScale.Changed += Fit, () => InterfaceScale.Changed -= Fit);
    }

    /// <summary>
    /// Put a window's row of tabs or shortcuts into its head's own line while the canvas is short
    /// (<see cref="InterfaceScale.CompactCanvas"/>), and back under the head when it is tall again.
    /// </summary>
    private static void DockInScreenHeader(PanelContainer header, Control strip)
    {
        if (header is not null && strip is not null) HeaderFit.Of(header)?.Dock(strip);
    }

    /// <summary>
    /// The head of a window on a short canvas. A phone has 720 canvas pixels of height, a monitor at a
    /// large interface size about 620, and the head of Diplomacy took 130 of them before the page
    /// began: the title over its purpose sentence, then a row of seven shortcuts under it, then a line
    /// of counts. On a short canvas the head is one line - the title, the tabs, the buttons - and the
    /// purpose sentence keeps to one line (whole in its tooltip) or, with tabs in the line, gives way
    /// to them. On a tall canvas nothing changes. The head switches when the interface size or the
    /// window changes, so a window built at one size is right at the next.
    /// </summary>
    private sealed class HeaderFit
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PanelContainer, HeaderFit> Fits = new();

        private readonly PanelContainer _header;
        private readonly HBoxContainer _line;
        private readonly VBoxContainer _words;
        private readonly Label _title;
        private readonly Label _subtitle;
        private Control _docked;
        private Node _home;
        private int _homeIndex;
        private bool _queued;

        private HeaderFit(PanelContainer header, HBoxContainer line, VBoxContainer words, Label title, Label subtitle)
        {
            (_header, _line, _words, _title, _subtitle) = (header, line, words, title, subtitle);
        }

        public static void Attach(PanelContainer header, HBoxContainer line, VBoxContainer words, Label title, Label subtitle)
        {
            var fit = new HeaderFit(header, line, words, title, subtitle);
            Fits.AddOrUpdate(header, fit);
            void Refit() { if (GodotObject.IsInstanceValid(fit._header)) fit.Queue(); }
            WhileInTree(header, () => InterfaceScale.Changed += Refit, () => InterfaceScale.Changed -= Refit);
            // The head's width decides whether the tabs fit beside the title: measured after each layout.
            header.Resized += Refit;
            fit.Fit();
        }

        public static HeaderFit Of(PanelContainer header) => header is not null && Fits.TryGetValue(header, out var fit) ? fit : null;

        /// <summary>The window's row of tabs: the next thing under the head, taken into its line on a short canvas.</summary>
        public static HeaderFit Above(Node rows) =>
            rows?.GetChildren().OfType<PanelContainer>().Select(Of).LastOrDefault(fit => fit is not null);

        public void Dock(Control strip)
        {
            if (_docked is not null || strip.GetParent() is not { } home) return;
            (_docked, _home, _homeIndex) = (strip, home, strip.GetIndex());
            Queue();
        }

        // Once per frame at most, after the layout that asked for it: a head is measured when it has its width.
        private void Queue()
        {
            if (_queued) return;
            _queued = true;
            Callable.From(() => { _queued = false; if (GodotObject.IsInstanceValid(_header)) Fit(); }).CallDeferred();
        }

        /// <summary>
        /// Whether the tabs fit beside the title and the buttons in the head's width without making the
        /// head taller than its own buttons: in one row, or in two where two are no taller (Diplomacy's
        /// seven shortcuts in Russian, beside a close button 64 pixels high on a phone). Decided from
        /// minimum widths, which do not move while a layout settles - the tabs' own size does: a row of
        /// tabs given the width of its widest tab for a frame is seven rows tall for that frame.
        /// </summary>
        private bool TabsFitBeside()
        {
            var width = _header.Size.X;
            if (width < 1f || _docked is null || !GodotObject.IsInstanceValid(_docked)) return false;
            var font = _title.GetThemeFont("font");
            var title = font?.GetStringSize(_title.Text, HorizontalAlignment.Left, -1, _title.GetThemeFontSize("font_size")).X ?? _title.Size.X;
            var figures = _line.GetNodeOrNull<Control>("ScreenHeaderFigures");
            var gap = _line.GetThemeConstant("separation");
            var room = width - title - (figures?.GetCombinedMinimumSize().X ?? 0f) - gap * 2f - 4f;
            if (room < 1f) return false;
            var natural = Math.Max(_title.GetCombinedMinimumSize().Y, figures?.GetCombinedMinimumSize().Y ?? 0f);
            return HeightIn(_docked, room) <= natural + 8f;
        }

        /// <summary>How tall a row of tabs is laid into this width: an HFlow's rows packed as it packs them.</summary>
        private static float HeightIn(Control control, float width)
        {
            switch (control)
            {
                case HFlowContainer flow:
                {
                    var gapX = flow.GetThemeConstant("h_separation");
                    var gapY = flow.GetThemeConstant("v_separation");
                    float used = 0f, rowHeight = 0f, total = 0f;
                    var rows = 0;
                    foreach (var child in flow.GetChildren().OfType<Control>().Where(c => c.Visible))
                    {
                        var size = child.GetCombinedMinimumSize();
                        if (size.X > width) return float.MaxValue;
                        if (rows == 0 || used + gapX + size.X > width)
                        {
                            if (rows > 0) total += rowHeight + gapY;
                            rows++;
                            used = size.X;
                            rowHeight = size.Y;
                        }
                        else
                        {
                            used += gapX + size.X;
                            rowHeight = Math.Max(rowHeight, size.Y);
                        }
                    }
                    return total + rowHeight;
                }
                case PanelContainer frame when frame.GetChildCount() > 0 && frame.GetChild(0) is Control inner:
                {
                    var box = frame.GetThemeStylebox("panel")?.GetMinimumSize() ?? Vector2.Zero;
                    return box.Y + HeightIn(inner, width - box.X);
                }
                default:
                    return control.GetCombinedMinimumSize().X <= width ? control.GetCombinedMinimumSize().Y : float.MaxValue;
            }
        }

        private void Fit()
        {
            var compact = InterfaceScale.CompactCanvas;
            var docked = _docked is not null && GodotObject.IsInstanceValid(_docked) && _docked.GetParent() == _line;
            var docking = compact && _docked is not null && GodotObject.IsInstanceValid(_docked) && TabsFitBeside();
            // Without tabs beside it, the purpose sentence stands beside the title on a short canvas: one
            // line for the head instead of two (the space right of a short title was empty).
            var inline = compact && !docking && _subtitle is not null;
            if (_subtitle is not null)
            {
                _subtitle.Visible = !docking;
                _subtitle.AutowrapMode = compact ? TextServer.AutowrapMode.Off : TextServer.AutowrapMode.WordSmart;
                _subtitle.TextOverrunBehavior = compact ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming;
                _subtitle.ClipText = compact;
                _subtitle.TooltipText = compact ? _subtitle.Text : "";
                _title.TooltipText = docking ? _subtitle.Text : "";
                var inLine = _subtitle.GetParent() == _line;
                if (inline && !inLine)
                {
                    _subtitle.Reparent(_line, false);
                    _line.MoveChild(_subtitle, _words.GetIndex() + 1);
                    _subtitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    _subtitle.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                }
                else if (!inline && inLine)
                {
                    _subtitle.Reparent(_words, false);
                    _subtitle.SizeFlagsHorizontal = SizeFlags.Fill;
                    _subtitle.SizeFlagsVertical = SizeFlags.Fill;
                }
            }
            if (_docked is not null && GodotObject.IsInstanceValid(_docked))
            {
                if (docking && !docked)
                {
                    _docked.Reparent(_line, false);
                    _line.MoveChild(_docked, _words.GetIndex() + 1);
                    _docked.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    _docked.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                }
                else if (!docking && docked && GodotObject.IsInstanceValid(_home))
                {
                    _docked.Reparent(_home, false);
                    _home.MoveChild(_docked, Math.Min(_homeIndex, _home.GetChildCount() - 1));
                    _docked.SizeFlagsVertical = SizeFlags.Fill;
                }
            }
            // The title takes its own width when something stands beside it, and the line's otherwise.
            var beside = docking || inline;
            _words.SizeFlagsHorizontal = beside ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
            _title.AutowrapMode = beside ? TextServer.AutowrapMode.Off : TextServer.AutowrapMode.WordSmart;
        }
    }

    /// <summary>Marks a window head's "×" or "?" for <see cref="StyleCornerGlyph"/>, which StyleButton then keeps.</summary>
    internal const string CornerGlyphMeta = "shell_corner_glyph";

    /// <summary>
    /// A window head's own cross or "?" as the new shell draws its own (Economy, Construction, the region
    /// panel): a square engraved well with the glyph in the shell's serif, the brass edge under the pointer.
    /// Every head made by <see cref="ScreenHeader"/> gets it - Research, Diplomacy, the Book of War, Laws,
    /// the Ledger - where the old rounded chips stood out beside the rest of the new look (owner, 9 December 2026).
    /// </summary>
    internal static void StyleCornerGlyph(Button button)
    {
        if (button is null) return;
        var kit = SharedChromeKit;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var side = touch ? MathF.Max(44f, Platform.PlatformProfile.Current.RecommendedCloseButtonPx) : 34f;
        button.CustomMinimumSize = new Vector2(side, side);
        var well = kit.BorderedBox("shell.well", "shell.engrave", 1, 2, 0, 0, 0, 0);
        var hover = kit.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 0, 0, 0, 0);
        var pressed = kit.PressedWellStyle();
        button.AddThemeStyleboxOverride("normal", well);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", well);
        button.AddThemeFontOverride("font", kit.Font("shell.serif_semibold"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(touch ? 22 : 18));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        button.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_pressed_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_focus_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
        button.MouseDefaultCursorShape = CursorShape.PointingHand;
        ButtonFocusPresentation.Style(button, false);
    }

    /// <summary>The display-face title a <see cref="ScreenHeader"/> created, for a head whose words change.</summary>
    private static Label HeaderTitle(Control header) =>
        header.FindChild("ScreenHeaderTitle", true, false) as Label;

    /// <summary>
    /// A row of tabs with the one geometry every workspace uses.
    ///
    /// Three screens had grown their own: the ledger spaced its tabs 6 by 6, the conflict board
    /// 6 by 4, the settings screen 6 by 5, and each picked its own height. None of that is
    /// visible in any single screenshot and all of it is visible when the screens are seen one
    /// after another, which is the whole of what makes an interface look assembled rather than
    /// designed. The numbers live in `63_spacing_grid.json` now, so the rhythm can be retuned
    /// without touching the screens.
    /// </summary>
    private HFlowContainer TabStrip(VBoxContainer rows, string name = "TabStrip")
    {
        var strip = new HFlowContainer { Name = name };
        strip.AddThemeConstantOverride("h_separation", (int)Ui.Metric("tab.gap", 6));
        strip.AddThemeConstantOverride("v_separation", (int)Ui.Metric("tab.gap", 6));
        // On a short canvas the tabs stand in the head's own line (HeaderFit).
        var headAbove = HeaderFit.Above(rows);
        if (ChromePlateArt.BuildTabStripStyle() is { } tabStripStyle)
        {
            var host = new PanelContainer { Name = name + "Host" };
            host.AddThemeStyleboxOverride("panel", tabStripStyle);
            rows.AddChild(host);
            host.AddChild(strip);
            headAbove?.Dock(host);
            return strip;
        }
        rows.AddChild(strip);
        headAbove?.Dock(strip);
        return strip;
    }

    /// <summary>One tab in a <see cref="TabStrip"/>: same height, same type step, caller's width.</summary>
    private Button TabButton(Container strip, string label, System.Action action, int width, bool selected = false)
    {
        // A phone has its own two numbers (`tab.height.touch`, `ui.font.tab.touch`): 32 canvas pixels
        // there are 16 dp, and the tabs are what a player presses most on every screen.
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var height = touch ? (int)Ui.Metric("tab.height.touch", 56) : (int)Ui.Metric("tab.height", 32);
        var button = ActionButton(label, action, width, height, selected);
        StyleFolderTab(button, selected);
        button.AddThemeFontSizeOverride("font_size",
            Ui.Text(touch ? (int)Ui.Metric("ui.font.tab.touch", 15) : (int)Ui.Metric("ui.font.tab", 13)));
        // A label longer than its tab (French "Nations formables", "Opportunités", "Voisins" on a phone's
        // narrow strip) used to be cut in the middle of a letter. It ends with an ellipsis now, and the
        // tooltip holds the whole word.
        if (touch)
        {
            button.ClipText = true;
            button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            if (string.IsNullOrEmpty(button.TooltipText)) button.TooltipText = Ui.Tip(button.Text);
        }
        strip.AddChild(button);
        return button;
    }

    /// <summary>
    /// A tab in the shell's look: the open one a folder tab joined to the page, the others pressed
    /// wells, serif lettering - the tabs of Economy and the region panel, now every screen's.
    /// </summary>
    private void StyleFolderTab(Button button, bool selected)
    {
        var kit = ChromeKit;
        var open = kit.NineSlice("tab_folder_9s", 10, 10, 4, 10, 4, "shell.body_bottom", "shell.brass_hi", 2);
        var closed = kit.PressedWellStyle(padX: 10, padY: 4);
        var hover = kit.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 10, 4, 10, 4);
        button.AddThemeStyleboxOverride("normal", selected ? open : closed);
        button.AddThemeStyleboxOverride("hover", selected ? open : hover);
        button.AddThemeStyleboxOverride("pressed", open);
        button.AddThemeStyleboxOverride("hover_pressed", open);
        button.AddThemeStyleboxOverride("disabled", closed);
        button.AddThemeFontOverride("font", kit.Font("shell.serif_semibold"));
        button.AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.paper" : "shell.paper_faint"));
        button.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_pressed_color", Ui.Colour("shell.paper"));
    }

    /// <summary>Insert a leading badge or flag before the words column inside a <see cref="ScreenHeader"/>.</summary>
    private static void PrependToScreenHeader(PanelContainer header, Control leading)
    {
        if (header is null || leading is null) return;
        var margin = header.GetNodeOrNull<MarginContainer>("ScreenHeaderMargin")
            ?? header.GetChildren().OfType<MarginContainer>().FirstOrDefault();
        if (margin?.GetChildCount() > 0 && margin.GetChild(0) is HBoxContainer line)
        {
            leading.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            line.AddChild(leading);
            line.MoveChild(leading, 0);
        }
    }

    /// <summary>
    /// A section inside a page: a tracked caption, a hairline drawn to the far edge, and
    /// an optional count on the right. Sections are what makes a long screen navigable, and the
    /// count is what makes it honest - "3 of 12" says more than a list of twelve.
    /// </summary>
    private VBoxContainer SectionRule(VBoxContainer rows, string caption, string rightText = null)
    {
        var block = new VBoxContainer { Name = "SectionRule_" + caption };
        block.AddThemeConstantOverride("separation", 4);
        rows.AddChild(block);
        // One line, as the shell draws its sections: the tracked caption, a hairline to the far
        // edge, the count on the right. The medallion divider on a line of its own is gone - it
        // took a second line for every section and was the old style's loudest ornament.
        var line = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        line.AddThemeConstantOverride("separation", 10);
        block.AddChild(line);
        var label = Title(caption, (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.caption"), upper: true);
        label.Name = "SectionCaption";
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        line.AddChild(label);
        var rule = ShellContext.CreateRuledLine(caption?.Length ?? 0, "shell.rule", 1f, 3f);
        rule.Name = "SectionRuleLine";
        rule.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        line.AddChild(rule);
        if (!string.IsNullOrEmpty(rightText))
        {
            var count = Title(rightText, (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.body_soft"));
            count.Name = "SectionCount";
            count.AddThemeFontOverride("font", Ui.NumberFont);
            count.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            line.AddChild(count);
        }
        return block;
    }

    /// <summary>
    /// One row of a list: a status edge, a title, one line of meta, and the action that belongs
    /// to the row.
    ///
    /// Rows and not buttons, because a button can say one thing. A row says what the thing is,
    /// what it costs, whether it is available, and what pressing it does - and a column of rows
    /// with the same edges, the same meta line and the same action on the right is what makes a
    /// list read as a table of options rather than as a tray of buttons.
    /// </summary>
    private (HBoxContainer Row, Panel Edge, Label Meta, Button Action) ActionRow(
        string name, string title, string meta, System.Action action, string actionCaption,
        string statusToken = "surface.line_faint", string tooltip = "")
    {
        var row = new StructuredFactRow
        {
            Name = name,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AccentToken = statusToken
        };
        row.AddThemeConstantOverride("separation", Ui.Gap(8));
        var edge = new Panel
        {
            Name = name + "_Edge",
            CustomMinimumSize = new Vector2(3, 0),
            MouseFilter = MouseFilterEnum.Ignore
        };
        var edgeStyle = new StyleBoxFlat { BgColor = Ui.Colour(statusToken) };
        edgeStyle.SetCornerRadiusAll(1);
        edge.AddThemeStyleboxOverride("panel", edgeStyle);
        row.AddChild(edge);

        var words = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        words.AddThemeConstantOverride("separation", 0);
        row.AddChild(words);
        var caption = Title(title, (int)Ui.Metric("ui.font.body", 12), Ui.Colour("text.body"));
        caption.Name = name + "_Title";
        caption.AutowrapMode = TextServer.AutowrapMode.Off;
        caption.ClipText = true;
        words.AddChild(caption);
        var line = Title(meta, (int)Ui.Metric("ui.font.micro", 10), Ui.Colour("text.caption"));
        line.Name = name + "_Meta";
        line.AutowrapMode = TextServer.AutowrapMode.Off;
        line.ClipText = true;
        words.AddChild(line);

        var button = ActionButton(actionCaption, action, 0, 30);
        button.Name = name + "_Action";
        row.AddChild(button);
        if (!string.IsNullOrEmpty(tooltip)) button.TooltipText = Ui.Tip(tooltip);
        return (row, edge, line, button);
    }

    /// <summary>
    /// A figure: its caption above in tracked caps, the number itself in tabular digits, and a
    /// delta under it. Digit columns that line up are half of what makes a screen look measured
    /// rather than typed.
    /// </summary>
    private VBoxContainer NumberCell(string caption, string value, string delta = "",
        string colourToken = "text.bright", string deltaToken = "")
    {
        var cell = new StructuredMetricCell
        {
            Name = "Figure_" + caption,
            AccentToken = colourToken
        };
        cell.AddThemeConstantOverride("separation", 4);
        var cap = Title(caption, (int)Ui.Metric("ui.font.micro", 10), Ui.Colour("text.caption"), upper: true);
        cap.Name = "FigureCaption";
        cap.AutowrapMode = TextServer.AutowrapMode.Off;
        cell.AddChild(cap);
        var number = Title(value, (int)Ui.Metric("ui.font.title", 20), Ui.Colour(colourToken));
        number.Name = "FigureValue";
        number.AddThemeFontOverride("font", Ui.NumberFont);
        number.AutowrapMode = TextServer.AutowrapMode.Off;
        cell.AddChild(number);
        if (!string.IsNullOrEmpty(delta))
        {
            var change = Title(delta, (int)Ui.Metric("ui.font.caption", 11),
                Ui.Colour(string.IsNullOrEmpty(deltaToken) ? "text.muted" : deltaToken));
            change.Name = "FigureDelta";
            change.AddThemeFontOverride("font", Ui.NumberFont);
            cell.AddChild(change);
        }
        return cell;
    }

    /// <summary>
    /// One fact in a dossier: a status edge on the left, the label, and the value set in
    /// tabular digits against the right edge.
    ///
    /// The edge is what carries the state - ours, theirs, warning, at war - so a column of facts
    /// can be read at a glance without reading the words. Colour alone was not enough: on a dark
    /// panel a red and an amber caption are the same shape.
    /// </summary>
    private HBoxContainer FactRow(string label, string value, string statusToken = "surface.line_faint",
        string valueToken = "text.body")
    {
        var row = new StructuredFactRow
        {
            Name = "Fact_" + label,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 24),
            AccentToken = statusToken
        };
        row.AddThemeConstantOverride("separation", 8);
        var edge = new Panel { CustomMinimumSize = new Vector2(2, 0), MouseFilter = MouseFilterEnum.Ignore };
        var edgeStyle = new StyleBoxFlat { BgColor = Ui.Colour(statusToken) };
        edgeStyle.SetCornerRadiusAll(1);
        edge.AddThemeStyleboxOverride("panel", edgeStyle);
        row.AddChild(edge);
        var name = Title(label, (int)Ui.Metric("ui.font.body", 12), Ui.Colour("text.muted"));
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.AutowrapMode = TextServer.AutowrapMode.Off;
        name.ClipText = true;
        row.AddChild(name);
        var amount = Title(value, (int)Ui.Metric("ui.font.button", 13), Ui.Colour(valueToken));
        amount.AddThemeFontOverride("font", Ui.NumberFont);
        amount.HorizontalAlignment = HorizontalAlignment.Right;
        amount.AutowrapMode = TextServer.AutowrapMode.Off;
        row.AddChild(amount);
        return row;
    }
}

/// <summary>
/// Recessed/alternating fact row with a subtle bottom rule, left status bar, and hover glow.
/// </summary>
public partial class StructuredFactRow : HBoxContainer
{
    public bool Alternate;
    public string AccentToken = "surface.line_faint";
    private bool _hot;

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationMouseEnter) { _hot = true; QueueRedraw(); }
        else if (what == NotificationMouseExit) { _hot = false; QueueRedraw(); }
    }

    public override void _Draw()
    {
        if (Size.X <= 1f || Size.Y <= 1f) return;
        var bg = _hot
            ? Ui.Colour("button.fill_hover", 0.52f)
            : Ui.Colour(Alternate ? "shell.row_alternate" : "shell.row", Alternate ? 0.56f : 0.38f);
        DrawRect(new Rect2(0, 1, Size.X, MathF.Max(0f, Size.Y - 2f)), bg, true);
        DrawLine(new Vector2(0, Size.Y - 0.5f), new Vector2(Size.X, Size.Y - 0.5f),
            Ui.Colour("surface.line_faint", _hot ? 0.65f : 0.36f), 1f);
        var stripe = Ui.Colour(InterfaceSkin.Has(AccentToken) ? AccentToken : "surface.line_faint", _hot ? 0.90f : 0.55f);
        DrawRect(new Rect2(0, 2, _hot ? 3f : 2f, MathF.Max(0f, Size.Y - 4f)), stripe, true);
    }
}

/// <summary>
/// Quiet inset KPI cell with a hairline top light.
/// </summary>
public partial class StructuredMetricCell : VBoxContainer
{
    public string AccentToken = "text.bright";

    public override void _Draw()
    {
        if (Size.X <= 1f || Size.Y <= 1f) return;
        // Paint inside the cell; negative extents used to spill over neighbouring labels.
        DrawRect(new Rect2(Vector2.Zero, Size), Ui.Colour("surface.inset", 0.28f), true);
        DrawLine(new Vector2(0, 0.5f), new Vector2(Size.X, 0.5f), Ui.Colour("surface.line_faint", .45f), 1);
    }
}
