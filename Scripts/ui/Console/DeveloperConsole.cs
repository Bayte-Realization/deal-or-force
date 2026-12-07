using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Standalone developer console UI, history, tab completion, and command dispatch table.
/// </summary>
internal sealed class DeveloperConsole
{
    private readonly ConsoleContext _context;
    private readonly List<string> _history = new();
    private int _historyAt;
    private ConsoleCommandTable _table;
    private ConsoleWorld _world;

    private Control _layer = null!;
    private PanelContainer _panel = null!;
    private RichTextLabel _output = null!;
    private LineEdit _input = null!;
    private bool _isTouch;

    public Control Layer => _layer;

    public DeveloperConsole(ConsoleContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public void Build()
    {
        _layer = _context.CreateFullLayer("DeveloperConsole");
        _layer.Visible = false;
        _layer.MouseFilter = Control.MouseFilterEnum.Stop;
        _context.AddChildNode(_layer);

        var shade = new ColorRect { Color = new Color(0.01f, 0.016f, 0.025f, 0.48f) };
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(shade);

        var isTouch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        _isTouch = isTouch;
        _panel = _context.CreateTexturedPanel(_layer);
        if (isTouch)
        {
            _panel.AnchorLeft = 0.03f;
            _panel.AnchorRight = 0.97f;
            _panel.AnchorTop = 0.03f;
            _panel.AnchorBottom = 0.54f;
        }
        else
        {
            _panel.AnchorLeft = 0.04f;
            _panel.AnchorRight = 0.72f;
            _panel.AnchorTop = 0.03f;
            _panel.AnchorBottom = 0.48f;
        }
        var rows = _context.CreatePanelRows(_panel, 18, 14, 7);
        var header = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, isTouch ? 40 : 30),
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
            Alignment = BoxContainer.AlignmentMode.Begin
        };
        header.AddThemeConstantOverride("separation", 8);
        rows.AddChild(header);

        var title = _context.CreateTitle("COMMAND CONSOLE", 18, Ui.Colour("text.accent"));
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(title);

        if (!isTouch)
        {
            var closeHint = _context.CreateTitle("~ / Esc to close", 12, Ui.Colour("text.hint"));
            closeHint.CustomMinimumSize = new Vector2(112, 28);
            closeHint.VerticalAlignment = VerticalAlignment.Center;
            closeHint.HorizontalAlignment = HorizontalAlignment.Right;
            header.AddChild(closeHint);
        }

        var closeSize = isTouch ? 44 : 28;
        var close = _context.CreateActionButton("×", Close, closeSize, closeSize);
        close.Name = "ConsoleCloseButton";
        close.TooltipText = Ui.Tip(_context.Tr("Close console (~ or Esc)"));
        header.AddChild(close);

        _output = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, isTouch ? 130 : 260),
            Text = ConsoleContext.Bb("text.accent") + "Deal or Force console[/color]\n" +
                   ConsoleContext.Bb("state.info") + "help[/color] lists everything · " +
                   ConsoleContext.Bb("state.info") + "help NAME[/color] explains one" +
                   (isTouch ? "" : " · Tab completes · Up and Down are the history") +
                   "\nCommands are local and deterministic."
        };
        _output.AddThemeFontSizeOverride("normal_font_size", Ui.Text((int)Ui.Metric("ui.font.console", isTouch ? 15 : 14)));
        rows.AddChild(_output);

        // Through Placeholder rather than straight into the field, so the hint follows a change
        // of language like every other caption instead of staying in the one it was built in.
        _input = _context.ApplyPlaceholder(new LineEdit
        {
            CustomMinimumSize = new Vector2(0, isTouch ? 44 : 38),
            ClearButtonEnabled = true,
            VirtualKeyboardEnabled = true,
            VirtualKeyboardShowOnFocus = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        }, "Enter command…");
        _input.TextSubmitted += Execute;
        _input.GuiInput += OnInputKey;
        if (isTouch)
        {
            _input.FocusEntered += AdjustTouchPanelForKeyboard;
            _input.FocusExited += AdjustTouchPanelForKeyboard;
            var inputRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            inputRow.AddThemeConstantOverride("separation", 8);
            inputRow.AddChild(_input);
            var runButton = _context.CreateActionButton("Run", () => Execute(_input.Text), 96, 44);
            runButton.Name = "ConsoleRunButton";
            inputRow.AddChild(runButton);
            rows.AddChild(inputRow);
        }
        else
        {
            rows.AddChild(_input);
        }
        EnsureCommands();
    }

    public void Toggle()
    {
        if (_layer is null) return;
        if (_layer.Visible) Close();
        else
        {
            _layer.Visible = true;
            _layer.MoveToFront();
            if (_isTouch) _input.CallDeferred(Control.MethodName.GrabFocus);
            else _input.GrabFocus();
            AdjustTouchPanelForKeyboard();
        }
        SyncFreeCameraPointer();
    }

    public void Close()
    {
        if (_layer is null) return;
        _layer.Visible = false;
        _input.ReleaseFocus();
        if (_isTouch && DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard))
            DisplayServer.VirtualKeyboardHide();
        if (_panel is not null && GodotObject.IsInstanceValid(_panel))
            _panel.AnchorBottom = _isTouch ? 0.54f : 0.48f;
        SyncFreeCameraPointer();
    }

    public void UpdateTouchKeyboardLayout()
    {
        if (!_isTouch || _layer is not { Visible: true }) return;
        AdjustTouchPanelForKeyboard();
    }

    private void AdjustTouchPanelForKeyboard()
    {
        if (!_isTouch || _panel is null || !GodotObject.IsInstanceValid(_panel)) return;
        const float defaultBottom = 0.54f;
        var target = defaultBottom;
        if (DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard) && !DisplayServer.HasHardwareKeyboard())
        {
            var kbHeight = DisplayServer.VirtualKeyboardGetHeight();
            if (kbHeight > 0)
            {
                var vpHeight = _layer.GetViewportRect().Size.Y;
                var scaleY = _layer.GetViewport().GetScreenTransform().Scale.Y;
                if (vpHeight > 0f && scaleY > 0.01f)
                {
                    var kbUiPx = kbHeight / scaleY;
                    var marginUiPx = MathF.Max(8f, vpHeight * 0.015f);
                    target = Math.Clamp((vpHeight - kbUiPx - marginUiPx) / vpHeight, 0.28f, defaultBottom);
                }
                else
                {
                    var winHeight = (float)DisplayServer.WindowGetSize().Y;
                    if (winHeight > 0f)
                    {
                        var marginPx = MathF.Max(8f, winHeight * 0.015f);
                        target = Math.Clamp((winHeight - kbHeight - marginPx) / winHeight, 0.28f, defaultBottom);
                    }
                }
            }
        }
        if (MathF.Abs(_panel.AnchorBottom - target) > 0.002f)
            _panel.AnchorBottom = target;
    }

    public void Execute(string raw)
    {
        raw = (raw ?? "").Trim();
        if (raw.Length == 0) return;
        _output.AppendText($"\n{ConsoleContext.Bb("text.caption")}> {ConsoleContext.EscapeBb(raw)}[/color]");
        _input.Clear();
        // Remembered before it is run, so a command that throws is still one Up away.
        if (_history.Count == 0 || _history[^1] != raw) _history.Add(raw);
        if (_history.Count > 200) _history.RemoveAt(0);
        _historyAt = _history.Count;

        EnsureCommands();
        var parts = raw.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var command = parts[0].ToLowerInvariant();
        var argument = parts.Length > 1 ? parts[1] : "";
        var entry = _table.Find(command);
        if (entry is null)
        {
            _output.AppendText(
                $"\n{ConsoleContext.Bb("state.warning")}{ConsoleText.L("No command '{0}'.", ConsoleContext.EscapeBb(command))}[/color]{_table.Suggest(command)}");
            _input.GrabFocus();
            return;
        }

        try
        {
            var response = _table.Run(entry, argument, _context.GetNetworkConnected());
            if (!string.IsNullOrEmpty(response)) _output.AppendText($"\n{response}");
        }
        catch (Exception exception)
        {
            DiagnosticLogs.Write("errors", $"CONSOLE_EXCEPTION command={command} error={exception}");
            _output.AppendText(
                $"\n{ConsoleContext.Bb("state.negative")}{ConsoleContext.EscapeBb(entry.Name)} failed: {ConsoleContext.EscapeBb(exception.Message)}[/color]" +
                $"\n{ConsoleContext.Bb("text.muted")}{ConsoleContext.EscapeBb(entry.Usage)}[/color]");
        }
        _input.GrabFocus();
    }

    internal string Clear()
    {
        _output.Text = ConsoleContext.Bb("text.accent") + "Console cleared.[/color]";
        return "";
    }

    internal string Help(string argument)
    {
        EnsureCommands();
        return _table.Help(argument);
    }

    internal string CommandList(string argument)
    {
        EnsureCommands();
        return _table.CommandList(argument);
    }

    internal string SelfTest()
    {
        EnsureCommands();
        var broken = new List<string>();
        var ran = 0;
        foreach (var command in _table.Commands.ToArray())
        {
            // Not itself, or it recurses; not `clear`, or the report is wiped as it is written;
            // not `touchgrass`, or the test closes the game it is testing; not the curses, or
            // it spoils the world it is testing for good.
            if (command.Name is "selftest" or "clear" or "touchgrass" or "snowgrave" or "weirdroute") continue;
            try
            {
                _table.Run(command, "", _context.GetNetworkConnected());
                ran++;
            }
            catch (Exception exception)
            {
                broken.Add($"  {ConsoleContext.Bb("state.negative")}{command.Name}[/color] threw " +
                           $"{exception.GetType().Name}: {ConsoleContext.EscapeBb(exception.Message)}");
            }
        }
        return broken.Count == 0
            ? $"{ConsoleContext.Bb("state.positive")}All {ran} command(s) ran.[/color] " +
              "Whether each said something true is still your problem."
            : $"{ran} ran, {broken.Count} threw:\n" + string.Join("\n", broken);
    }

    private void EnsureCommands()
    {
        if (_table is not null) return;
        var table = new ConsoleCommandTable();
        ConsoleDebugCommands.RegisterConsole(this, _context, table.Add);
        ConsoleWorldCommands.Register(_context, table.Add);
        ConsoleDiplomacyCommands.Register(this, _context, table.Add);
        ConsoleDebugCommands.RegisterTools(this, _context, table.Add);
        table.MarkCheat(ConsoleCheat.Always, ConsoleCommandTable.DirectWriters);
        table.MarkCheat(ConsoleCheat.WithArgument, ConsoleCommandTable.DirectWritersWithArgument);

        _world = new ConsoleWorld
        {
            GetCampaign = _context.GetCampaign,
            IsNetworkGame = _context.GetNetworkConnected,
            GetSelectedNation = _context.GetSelectedNation,
            SelectNation = _context.SetSelectedNation,
            GetSelectedState = _context.GetSelectedState,
            SelectState = _context.SetSelectedState,
            GetSelectedProvinceId = _context.GetSelectedProvinceId,
            Focus = (latitude, longitude, distance) => _context.Globe?.FocusOn(latitude, longitude, distance),
            Refresh = _context.Refresh,
            ModFingerprint = _context.GetModFingerprint,
            Packages = () => _context.GetModLoader()?.Packages
                .Select(package => package.Manifest?.Name ?? package.VirtualRoot).ToArray() ?? Array.Empty<string>(),
            EngineVersion = () => Engine.GetVersionInfo()["string"].AsString(),
            TakePerfSample = TakePerfSample,
            RunWrite = ConsoleWorldCommands.RunCampaignWrite
        };
        ConsoleInspectCommands.Register(_world, table);
        ConsoleCheatCommands.Register(_world, table);
        _table = table;
    }

    private ConsolePerfSample TakePerfSample() => new(
        Time.GetTicksUsec() / 1_000_000.0,
        (long)Engine.GetFramesDrawn(),
        _context.Campaign?.ElapsedDays ?? 0,
        GC.CollectionCount(0),
        GC.CollectionCount(1),
        GC.CollectionCount(2),
        GC.GetTotalPauseDuration().TotalMilliseconds,
        GC.GetTotalAllocatedBytes(false),
        GC.GetTotalMemory(false),
        Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0);

    /// <summary>
    /// Tab, Up and Down. Godot hands the line edit every key first, so these three have to be
    /// taken here and swallowed, or Tab moves the focus out of the console and Up walks the
    /// caret instead of the history.
    /// </summary>
    private void OnInputKey(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true } key) return;
        switch (key.Keycode)
        {
            case Key.Tab:
                Complete();
                _input.AcceptEvent();
                break;
            case Key.Up:
                Recall(-1);
                _input.AcceptEvent();
                break;
            case Key.Down:
                Recall(1);
                _input.AcceptEvent();
                break;
        }
    }

    private void Recall(int step)
    {
        if (_history.Count == 0) return;
        _historyAt = Math.Clamp(_historyAt + step, 0, _history.Count);
        _input.Text = _historyAt >= _history.Count
            ? ""
            : _history[_historyAt];
        _input.CaretColumn = _input.Text.Length;
    }

    /// <summary>
    /// The first word completes to a command; any later word to a country's tag or a region's
    /// name, so `cede Alsa` Tab `DE` Tab is two keystrokes from done.
    /// </summary>
    private void Complete()
    {
        EnsureCommands();
        var typed = _input.Text ?? "";
        var space = typed.LastIndexOf(' ');
        var head = space < 0 ? "" : typed[..(space + 1)];
        var word = space < 0 ? typed : typed[(space + 1)..];
        var matches = space < 0
            ? _table.CompleteName(word)
            : ConsoleCommandTable.CompleteArgument(_context.Campaign, word);
        if (matches.Count == 0) return;
        if (matches.Count == 1)
        {
            _input.Text = head + matches[0] + " ";
            _input.CaretColumn = _input.Text.Length;
            return;
        }

        var shared = ConsoleCommandTable.SharedPrefix(matches);
        if (shared.Length < word.Length) shared = word;
        _input.Text = head + shared;
        _input.CaretColumn = _input.Text.Length;
        _output.AppendText($"\n{ConsoleContext.Bb("text.muted")}{ConsoleContext.EscapeBb(string.Join("  ", matches))}[/color]");
    }

    private void SyncFreeCameraPointer()
    {
        var globe = _context.Globe;
        if (globe is null || !globe.FreeCamera) return;
        Input.MouseMode = _layer is { Visible: true }
            ? Input.MouseModeEnum.Visible
            : Input.MouseModeEnum.Captured;
    }
}
