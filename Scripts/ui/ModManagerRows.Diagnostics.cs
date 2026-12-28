// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public static partial class ModManagerRows
{
    private sealed partial class Page
    {
        private int RecoverySize => Math.Max(Ui.Text(Ui.TypeStep(14)), (int)Math.Ceiling(
            (Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 16f : 14f) /
            Math.Clamp(Ui.PixelScale(_parent), .5f, 4f)));

        private Label RecoveryText(string text, Color colour)
        {
            var label = Caption(text, colour);
            label.AddThemeFontSizeOverride("font_size", RecoverySize);
            return label;
        }

        private void ShowDiagnostics()
        {
            IReadOnlyDictionary<string, WasmDiagnostics> reports = null;
            IReadOnlyDictionary<string, ModLoadProblem> problems = null;
            var busy = _runtime is not null &&
                (!_runtime.TryReadWasmDiagnostics(out reports) || !_runtime.TryReadLoadProblems(out problems));
            ClearRows(_diagnostics);
            var blocked = _preview.AvailableMods.Where(p =>
                _selection.IsEnabled(p.Manifest.Id, false, p.Manifest.Enabled) && !_selected.Contains(p.Manifest.Id)).ToList();
            var rejected = _preview.RejectedManifests;
            // Only offer the switch for a package still enabled in this profile.
            // A missing dependency has its own recovery action below.
            var warnings = _preview.Packages.Where(p => problems?.ContainsKey(p.Manifest.Id) == true).ToArray();
            _diagnostics.Visible = busy || reports is { Count: > 0 } || warnings.Length > 0 ||
                blocked.Count > 0 || rejected.Count > 0;
            if (!_diagnostics.Visible) return;

            var top = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            top.AddThemeConstantOverride("separation", 10);
            _diagnostics.AddChild(top);
            var heading = Caption(Loc.Get(_campaignRunning ? "MOD_RECOVERY_LIVE" : "MOD_RECOVERY_CHECK"),
                Ui.Colour("text.accent"));
            MenuChromeTheme.StyleExistingLabel(heading, 18, Ui.Colour("text.accent"), serif: true);
            top.AddChild(heading);
            if (_runtime is not null)
            {
                var refresh = Action(Loc.Get("MOD_RECOVERY_REFRESH"), ShowDiagnostics);
                refresh.Name = "ModRecoveryRefresh";
                refresh.AddThemeFontSizeOverride("font_size", RecoverySize);
                top.AddChild(refresh);
            }
            if (busy) _diagnostics.AddChild(RecoveryText(Loc.Get("MOD_RECOVERY_BUSY"), Ui.Colour("text.muted")));

            if (reports is not null)
                foreach (var report in reports.Values.Where(r => r.Failed))
                    AddReport(report);
            foreach (var package in warnings)
                AddLoadProblem(package, problems[package.Manifest.Id]);
            foreach (var package in blocked)
                if (reports is null || !reports.TryGetValue(package.Manifest.Id, out var stopped) || !stopped.Failed)
                    AddBlocked(package);
            foreach (var problem in rejected) AddRejected(problem);
            if (rejected.Count > 0 || blocked.Count > 0)
                Buttons(_diagnostics).AddChild(Action(Loc.Get("MOD_RECOVERY_RECHECK"), () => Rebuild()));
            if (reports is not null)
                foreach (var report in reports.Values.Where(r => !r.Failed))
                    AddReport(report);
        }

        private void AddReport(WasmDiagnostics report)
        {
            var package = _preview.AvailableMods.FirstOrDefault(p =>
                string.Equals(p.Manifest.Id, report.Id, StringComparison.OrdinalIgnoreCase));
            var name = package?.Manifest.Name ?? report.Id;
            var rows = ReportCard(name, report.Failed ? "MOD_RECOVERY_STOPPED" : "MOD_RECOVERY_RUNNING", report.Failed);
            if (report.Failed)
            {
                var reason = RecoveryText(StopExplanation(report), Ui.Colour("text.body"));
                reason.Name = "ModRecoveryReason";
                rows.AddChild(reason);
            }

            var details = RecoveryText(TechnicalDetails(report), Ui.Colour("text.body_soft"));
            details.Name = "ModRecoveryMetrics";
            details.Visible = _expanded.Contains(report.Id);
            var actions = Buttons(rows);
            if (report.Failed && package is not null && _selection.IsEnabled(report.Id, false, package.Manifest.Enabled))
                AddRecoveryButton(actions, package);

            var more = Action(Loc.Get("MOD_RECOVERY_DETAILS"), null);
            more.Name = "ModRecoveryDetails";
            more.AddThemeFontSizeOverride("font_size", RecoverySize);
            more.SetMeta("mod_id", report.Id);
            more.ToggleMode = true;
            more.SetPressedNoSignal(details.Visible);
            more.Toggled += visible =>
            {
                if (visible) _expanded.Add(report.Id);
                else _expanded.Remove(report.Id);
                details.Visible = visible;
                if (visible) Reveal(details);
            };
            actions.AddChild(more);
            rows.AddChild(details);
        }

        private void AddLoadProblem(ModPackage package, ModLoadProblem problem)
        {
            var rows = ReportCard(package.Manifest.Name, "MOD_RECOVERY_LOAD_WARNING", warning: true);
            var text = problem switch
            {
                { MissingAssembly: true } => Loc.Format("MOD_RECOVERY_LOAD_ASSEMBLY", problem.File),
                { Field.Length: > 0 } => Loc.Format("MOD_RECOVERY_LOAD_FIELD", problem.Field, problem.File),
                { File.Length: > 0 } => Loc.Format("MOD_RECOVERY_LOAD_FILE", problem.File),
                _ => Loc.Get("MOD_RECOVERY_LOAD_UNKNOWN")
            };
            var reason = RecoveryText(text, Ui.Colour("text.body"));
            reason.Name = "ModLoadReason";
            reason.SetMeta("mod_id", package.Manifest.Id);
            rows.AddChild(reason);
            AddRecoveryButton(Buttons(rows), package);
        }

        private void AddBlocked(ModPackage package)
        {
            var dependency = package.Manifest.Dependencies?.FirstOrDefault(id => !_selected.Contains(id));
            var rows = ReportCard(package.Manifest.Name, "MOD_RECOVERY_BLOCKED", warning: true);
            var reason = string.IsNullOrEmpty(dependency) ? Loc.Get("MOD_RECOVERY_DEPENDENCIES") :
                Loc.Format("MOD_RECOVERY_MISSING_DEPENDENCY", dependency);
            rows.AddChild(RecoveryText(reason, Ui.Colour("text.body")));
            AddRecoveryButton(Buttons(rows), package);
        }

        private void AddRejected(RejectedManifest rejected)
        {
            var rows = ReportCard(rejected.Folder + "/manifest.json", "MOD_RECOVERY_BLOCKED", warning: true);
            var reason = rejected.Problem switch
            {
                ManifestProblem.MissingId => Loc.Get("MOD_RECOVERY_NO_ID"),
                ManifestProblem.MixedCode => Loc.Get("MOD_RECOVERY_MIXED_CODE"),
                ManifestProblem.InvalidJson when rejected.Line > 0 => Loc.Format("MOD_RECOVERY_BAD_JSON", rejected.Line),
                _ => Loc.Get("MOD_RECOVERY_BAD_FILE")
            };
            rows.AddChild(RecoveryText(reason, Ui.Colour("text.body")));
        }

        private void AddRecoveryButton(HFlowContainer actions, ModPackage package)
        {
            var turnOff = Action(Loc.Get("MOD_RECOVERY_DISABLE"), () =>
                ChangeSwitch(package, expected: true, enabled: false, recovery: true));
            turnOff.Name = "ModRecoveryDisable";
            turnOff.SetMeta("mod_id", package.Manifest.Id);
            MenuChromeTheme.StylePrimaryCta(turnOff, RecoverySize, serif: false);
            actions.AddChild(turnOff);
        }

        private VBoxContainer ReportCard(string name, string key, bool warning)
        {
            var rows = Card(_diagnostics);
            var heading = Caption(Loc.Format(key, name), Ui.Colour(warning ? "state.warning" : "state.positive"));
            heading.Name = "ModRecoveryTitle";
            heading.AddThemeFontSizeOverride("font_size", Math.Max(Ui.Text(16), RecoverySize + 1));
            rows.AddChild(heading);
            return rows;
        }

        private static void Reveal(Control target)
        {
            // Wait for wrapping and the parent panel's new minimum size. Scrolling
            // to the label alone on the first frame hides the recovery action.
            target.GetTree().CreateTimer(.05).Timeout += () =>
            {
                if (!GodotObject.IsInstanceValid(target) || !target.IsVisibleInTree()) return;
                for (Node node = target; node is not null; node = node.GetParent())
                {
                    if (node is not ScrollContainer scroll) continue;
                    var card = target.GetParent()?.GetParent() as PanelContainer;
                    var focus = card is not null && card.Size.Y <= scroll.Size.Y ? card : target;
                    if (!scroll.GetGlobalRect().Encloses(focus.GetGlobalRect())) scroll.EnsureControlVisible(focus);
                    break;
                }
            };
        }

        private static string TechnicalDetails(WasmDiagnostics report)
        {
            var title = Loc.Format("MOD_RECOVERY_ABI", WasmModBackend.AbiVersion, report.Id);
            if (string.IsNullOrEmpty(report.Hook))
                return title + "\n" + Loc.Format("MOD_RECOVERY_LIMITS", report.FuelLimit, report.PageLimit);
            var hook = report.Day < 0 ? report.Hook : Loc.Format("MOD_RECOVERY_HOOK", report.Day, report.Hook);
            return title + "\n" + hook + "\n" +
                Loc.Format("MOD_RECOVERY_USAGE", report.Fuel, report.FuelLimit, report.Pages, report.PageLimit) + "\n" +
                Loc.Format("MOD_RECOVERY_ORDERS", report.Queued, report.Submitted) + OrderNames(report.QueuedKinds);
        }

        private static string OrderNames(WasmOrderKind kinds)
        {
            if (kinds == WasmOrderKind.None) return "";
            var names = new List<string>();
            if ((kinds & WasmOrderKind.Debt) != 0) names.Add(Loc.Get("MOD_RECOVERY_DEBT"));
            if ((kinds & WasmOrderKind.Policy) != 0) names.Add(Loc.Get("MOD_RECOVERY_POLICY"));
            if ((kinds & WasmOrderKind.Course) != 0) names.Add(Loc.Get("MOD_RECOVERY_COURSE"));
            if ((kinds & WasmOrderKind.Doctrine) != 0) names.Add(Loc.Get("MOD_RECOVERY_DOCTRINE"));
            if ((kinds & WasmOrderKind.Diplomacy) != 0) names.Add(Loc.Get("MOD_RECOVERY_DIPLOMACY"));
            return "\n" + string.Join(" · ", names);
        }

        private static string StopExplanation(WasmDiagnostics report)
        {
            if (report.Trap == WasmTrapKind.UnapprovedImport && report.RejectedImport.Length > 0)
                return Loc.Format("MOD_RECOVERY_IMPORT_NAME", report.RejectedImport);
            var key = report.Stop switch
            {
                WasmStopReason.Missing => "MOD_RECOVERY_MISSING",
                WasmStopReason.Unreadable => "MOD_RECOVERY_UNREADABLE",
                WasmStopReason.SinglePlayer => "MOD_RECOVERY_SINGLE_PLAYER",
                WasmStopReason.Incompatible => "MOD_RECOVERY_INCOMPATIBLE",
                _ => TrapKey(report.Trap)
            };
            return Loc.Get(key);
        }

        private static string TrapKey(WasmTrapKind? trap) => trap switch
        {
            WasmTrapKind.FuelExhausted => "MOD_RECOVERY_FUEL",
            WasmTrapKind.UnapprovedImport => "MOD_RECOVERY_IMPORT",
            WasmTrapKind.MemoryOutOfBounds => "MOD_RECOVERY_MEMORY",
            WasmTrapKind.CallStackOverflow or WasmTrapKind.ValueStackOverflow => "MOD_RECOVERY_STACK",
            WasmTrapKind.IntegerDivideByZero => "MOD_RECOVERY_DIVIDE",
            WasmTrapKind.IntegerOverflow or WasmTrapKind.InvalidConversionToInteger => "MOD_RECOVERY_NUMBER",
            WasmTrapKind.UndefinedElement or WasmTrapKind.UninitializedElement or
                WasmTrapKind.IndirectCallTypeMismatch => "MOD_RECOVERY_FUNCTION",
            WasmTrapKind.Unreachable => "MOD_RECOVERY_UNREACHABLE",
            WasmTrapKind.ValidationError => "MOD_RECOVERY_INCOMPATIBLE",
            _ => "MOD_RECOVERY_HOST"
        };
    }
}
