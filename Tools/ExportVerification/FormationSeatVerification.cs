using DealOrForce.Simulation;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-formation-seat-only. Exercise the authority at the button as well
    // as its presentation. The interceptor records attempts before any effects.
    private async Task VerifyFormationSeat(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("The formation seat probe requires isolated documents.");
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var language = Loc.Language;
        foreach (var locale in new[] { "english", "russian" })
            Check(!string.IsNullOrWhiteSpace(Loc.TextIn(locale, "agenda.inspected.readonly")) &&
                !string.IsNullOrWhiteSpace(Loc.TextIn(locale, "obs.ui.action.readonly")), locale + " includes both seat explanations");
        var world = game.VerificationWorld;
        var founder = world.NationByTag("BEL");
        var partner = world.NationByTag("NLD");
        var displaced = world.Nations.FirstOrDefault(n => n.Movement is { Landless: true, Dissolved: false });
        const string id = "benelux_union";
        var definition = FormableNations.Find(world, id);
        Check(founder is not null && partner is not null && displaced is not null && definition is not null,
            "a landed founder, peaceful partner and actual landless movement exist");
        if (founder is null || partner is null || displaced is null || definition is null) return;
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(founder.Id);
            world.IsPaused = true;
            founder.Stability = partner.Stability = 1f;
            CampaignDiplomacy.Get(world, founder.Id, partner.Id).Opinion = 100;
        }
        finally { world.AccessGate.ExitWrite(); }
        var refusal = PeacefulFormation.Refusal(world, founder, partner, definition);
        Check(refusal.Length == 0, "the owner has a genuine invitation available: " + refusal);
        if (refusal.Length > 0) return;
        var previous = world.Commands.SubmitInterceptor;
        var submitted = new List<ICampaignCommand>();
        world.Commands.SubmitInterceptor = command => { submitted.Add(command); return true; };
        Button Find(string name) => game.FindChild(name, true, false) as Button;
        async Task<Button> OpenProject()
        {
            game.VerificationInspectFormationCountry(founder);
            game.Call("SelectDossierTab", "Formables");
            await Wait(.25);
            if (Find("FormationChoice_" + id) is { } choice && choice.IsVisibleInTree())
            {
                await PressRosterTarget(choice, "open a foundation", true);
                await Wait(.18);
            }
            return Find("InviteFoundation_" + id + "_" + partner.Tag);
        }
        async Task Inspect(string stage, string reason)
        {
            // MovementPanelDriver opens the movement's own card once, on the
            // next frame after the first displaced seat is taken. It closes
            // any old dossier. Enter Decisions again as the new viewer.
            await Wait(.4);
            game.Call("CloseMovementPanel");
            game.VerificationInspectFormationCountry(founder);
            game.Call("OpenScreen", "Decisions");
            await Wait(.25);
            var dossier = game.FindChild("CampaignDossier", true, false) as Control;
            Check(dossier?.IsVisibleInTree() == true, stage + " opens a visible decisions dossier after changing seats");
            var invite = await OpenProject();
            var proclamation = Find("FormNation_" + id);
            Check(invite is { Disabled: true } && invite.IsVisibleInTree() &&
                proclamation is { Disabled: true } && proclamation.IsVisibleInTree(),
                $"{stage} reads both formation actions without control, invite disabled={invite?.Disabled}, proclamation disabled={proclamation?.Disabled}, panel visible={dossier?.IsVisibleInTree()}");
            await Capture("formation-seat-" + stage + "-project");
            var before = CampaignFingerprint.Of(world);
            // Even a delayed signal from a previously enabled control must be harmless.
            invite?.EmitSignal(BaseButton.SignalName.Pressed);
            proclamation?.EmitSignal(BaseButton.SignalName.Pressed);
            game.Call("SelectDossierTab", "Decisions");
            game.VerificationSelectAgenda(AgendaWorkspace.Section.Goals, GoalCatalog.All.First().Id);
            await Wait(.22);
            var apply = game.VerificationPhoneAction;
            var explanation = game.FindChild("AgendaReason", true, false) as Label;
            Check(apply is { Disabled: true } && apply.IsVisibleInTree() && Loc.IsTranslated(reason) && explanation?.Text == Loc.Get(reason),
                $"{stage} ordinary initiative is read-only, visible={apply?.IsVisibleInTree()} disabled={apply?.Disabled} explanation={explanation?.Text}");
            apply?.EmitSignal(BaseButton.SignalName.Pressed);
            Check(submitted.Count == 0 && before == CampaignFingerprint.Of(world),
                stage + " sends no orders and changes no campaign state");
            await Capture("formation-seat-" + stage);
        }
        try
        {
            Loc.Language = Platform.GodotPlatformBridge.EmulatedPhone ? "russian" : "english";
            game.Call("RefreshLocalisedText");
            game.Call("OpenScreen", "Decisions");
            var invitation = await OpenProject();
            Check(invitation is { Disabled: false } && invitation.IsVisibleInTree(), "the founding seat can invite its partner");
            if (invitation is null) return;
            world.ViewAs(partner.Id);
            invitation.EmitSignal(BaseButton.SignalName.Pressed);
            Check(submitted.Count == 0, "a stale invitation cannot speak for the previous founder");
            world.ViewAs(founder.Id);
            invitation.EmitSignal(BaseButton.SignalName.Pressed);
            Check(submitted.Count == 1 && submitted[0] is InviteFormationCommand issued &&
                issued.IssuerId == founder.Id && issued.PartnerId == partner.Id && issued.FormableId == id,
                "only the owning seat submits the exact invitation");
            submitted.Clear();
            game.Call("SelectDossierTab", "Decisions");
            world.ConfigureSinglePlayer(displaced.Id);
            Check(world.Player == displaced && !world.ObserverMode, "the displaced country is a playable seat");
            await Inspect("landless", "agenda.inspected.readonly");
            game.VerificationOrderObserver(true);
            foreach (var nation in world.Nations) nation.IsHuman = false;
            world.HumanSeats.Clear();
            world.SetPlayer(-1);
            world.IsPaused = true;
            Check(world.ObserverMode && world.Player is null, "true observer has no player country");
            await Inspect("observer", "obs.ui.action.readonly");
            game.Call("SelectDossierTab", "Opportunities");
            await Wait(.25);
            Check(game.VerificationFormationCaption.Contains(founder.DisplayName, StringComparison.Ordinal),
                "the observer's opportunity atlas names the inspected country");
            var prefixes = new[] { "HealthAction_", "DisasterAction_", "SituationAction_", "SelectAmbition_", "ExecuteDirective_" };
            var actions = game.FindChildren("*", "Button", true, false).OfType<Button>().Where(b =>
                b.IsVisibleInTree() && prefixes.Any(prefix => b.Name.ToString().StartsWith(prefix, StringComparison.Ordinal))).ToList();
            Check(actions.Count > 0 && actions.All(b => b.Disabled), "observer sees read-only atlas actions: " + actions.Count);
            foreach (var action in actions) action.EmitSignal(BaseButton.SignalName.Pressed);
            Check(submitted.Count == 0, "the opportunity atlas does not submit orders as an observer");
            await Capture("formation-seat-observer-atlas");
        }
        finally
        {
            world.Commands.SubmitInterceptor = previous;
            game.Call("CloseSidePanel");
            Loc.Language = language;
        }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationInspectFormationCountry(Nation nation) => _selectedNation = nation;
    internal string VerificationFormationCaption => _sideBody.Text;
}
