using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyPoliticalCareers(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var poland = world.NationByTag("POL");
        world.ConfigureSinglePlayer(poland.Id);
        world.IsPaused = true;
        world.Defines.PoliticsStrikesPlayers = true;
        poland.Inflation = .065f;
        game.VerificationSelectPlayerCountry();
        await Wait(.6);
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing control " + name);
        async Task Click(string name)
        {
            var target = Find<Button>(name);
            Check(target.IsVisibleInTree() && !target.Disabled, "available " + name);
            target.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.35);
        }
        var original = Loc.Language;
        try
        {
            var before = CampaignFingerprint.Of(world);
            game.Call("OpenScreen", "State Affairs");
            await Wait(.65);
            await Click("StateAffairsCareers");
            Check(Find<Label>("CareersCurrentRuler").Text == Loc.Get(Rulers.HeadOfState(world, poland).Name) &&
                game.FindChild("CareersEnable", true, false) is null && !PoliticalCareers.Enabled(world) &&
                before == CampaignFingerprint.Of(world), "legacy dossier shows the sitting ruler without changing the world");
            await Capture("legacy-leadership");
            await Click("CareersBack");
            // This paused fixture supplies the initial household observations.
            foreach (var state in world.StatesOf(poland)) state.NonBuildingJobs = 0f;
            game.StartLocalPoliticalCareers(observing: false);
            Check(PoliticalCareers.Incumbent(world, poland) > 0, "identity assigned at single-player entry");
            await Click("StateAffairsCareers");
            Check(Find<Button>("CareersCountry").Text.Contains(poland.DisplayName, StringComparison.Ordinal),
                "State Affairs opens the player's country");
            var other = world.NationByTag("USA");
            var beforeVisit = CampaignFingerprint.Of(world);
            await Click("CareersCountry");
            var search = Find<LineEdit>("CareersCountrySearch");
            search.Text = other.Tag;
            search.EmitSignal(LineEdit.SignalName.TextChanged, other.Tag);
            await Wait(.2);
            await Click("CareersNation" + other.Id);
            Check(Find<Label>("CareersCurrentRuler").Text == Loc.Get(Rulers.HeadOfState(world, other).Name) &&
                world.Player == poland && beforeVisit == CampaignFingerprint.Of(world),
                "foreign offices are visible before the first week without changing control");
            await Click("CareersBack");
            await Click("StateAffairsCareers");
            // Standalone fixture: a real coalition partner petitions after a local jobs shock.
            var partner = poland.Parties.Parties.First(x => x.Role != PartyRole.Ruling && x.Status == PartyStatus.Legal);
            partner.Role = PartyRole.Partner;
            poland.PoliticalPoints = 100;
            var region = world.StatesOf(poland).OrderByDescending(x => x.Population).First();
            void SurveyAt(int day, float jobs)
            {
                region.EmploymentTarget = jobs;
                typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(world, 24L * day);
                RegionalPolitics.Review(world, poland);
            }
            SurveyAt(28, .91f);
            SurveyAt(56, .69f);
            Check(RegionalPolitics.HasPendingAnswer(world, poland), "coalition request available");
            var untouched = CampaignFingerprint.Of(world);
            foreach (var language in new[] { "english", "russian" })
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                Loc.Language = language;
                GetTree().Root.Size = size;
                game.Call("RefreshLocalisedText");
                await Wait(.6);
                if (!Find<Control>("PoliticalCareersPanel").IsVisibleInTree()) game.OpenPoliticalCareers();
                await Wait(.3);
                await Click("CareersLeaders");
                CheckFits(Find<Control>("PoliticalCareersPanel"), "political careers " + language + " " + size.X);
                Check(Find<Label>("CareersPersonName").Text.Length > 0, "named executive");
                Check(Find<Control>("CareersHistory").IsVisibleInTree(), "visible career history");
                await Capture("leaders-" + language + "-" + size.X);
                await Click("CareersMandates");
                CheckFits(Find<Button>("CareersAdopt0"), "choose mandate " + language + " " + size.X);
                await Capture("mandates-" + language + "-" + size.X);
                await Click("CareersRegions");
                Check(Find<Control>("RegionalSponsor").IsVisibleInTree(), "regional sponsor is visible");
                CheckFits(Find<Button>("RegionalOption1"), "agreement " + language + " " + size.X);
                await Capture("regions-" + language + "-" + size.X);
                if (size.X == 1920)
                {
                    await Click("RegionalMap");
                    await Click("RegionalReturn");
                }
            }
            Check(untouched == CampaignFingerprint.Of(world), "view and resize leave simulation unchanged");
            await Click("RegionalOption1");
            Check(RegionalPolitics.Stats(world, poland).Deals == 1 && poland.PoliticalPoints == 92,
                "agreement costs political points");
            await Capture("region-agreement");
            await Click("CareersMandates");
            await Click("CareersAdopt0");
            Check(PoliticalCareers.Mandate(world, poland) is { Active: true, Goal: "inflation" }, "mandate starts");
            await Capture("mandate-active");
            await Click("CareersLeaders");
            await Click("CareersCountry");
            Check(Find<LineEdit>("CareersCountrySearch").IsVisibleInTree(), "search for foreign careers");
            await Click("CareersCountry");
            await Click("CareersBack");
            Check(Find<Button>("StateAffairsCareers").IsVisibleInTree(), "state affairs controls still present");
            if (game.FindChild("StateStaffToggleAll", true, false) is not Button { Visible: true })
                await Click("StateAffairsOpenStaff");
            var beforeHelp = CampaignFingerprint.Of(world);
            await Click("StateStaffInfo_budget");
            Check(Find<Label>("StateStaffNote_budget").IsVisibleInTree() && beforeHelp == CampaignFingerprint.Of(world),
                "reading staff terms does not issue orders");
            await Capture("delegation-budget");
            await Click("StateStaffInfo_budget");
            var portfolios = Delegation.Portfolios;
            bool Held(string portfolio) => Delegation.Holds(poland, portfolio);
            void VerifyStaff(string stage)
            {
                foreach (var portfolio in portfolios)
                    Check(Find<CheckButton>("StateStaff_" + portfolio).ButtonPressed == Held(portfolio),
                        stage + " matches actual authority " + portfolio);
            }
            VerifyStaff("initial");
            var construction = Held(Delegation.Construction);
            Find<CheckButton>("StateStaff_budget").ButtonPressed = !Held(Delegation.Budget);
            await Wait(.4);
            Check(Held(Delegation.Construction) == construction, "treasury switch does not alter construction");
            VerifyStaff("treasury");
            await Click("StateStaffToggleAll");
            Check(portfolios.All(Held), "single handover covers every portfolio");
            VerifyStaff("all");
            await Capture("delegation-all");
            await Click("StateStaffToggleAll");
            Check(!portfolios.Any(Held), "all portfolios restored to manual control");
            VerifyStaff("manual");
            Check(PoliticalCareers.Mandate(world, poland) is { Active: true }, "returning authority does not erase the promise");
        }
        finally { Loc.Language = original; }
    }
}
