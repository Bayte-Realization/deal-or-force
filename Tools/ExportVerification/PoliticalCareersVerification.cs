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
        bool Visible(string name) => game.FindChild(name, true, false) is Control widget && widget.IsVisibleInTree();
        void CheckOwner(string stage)
        {
            Check(!world.ObserverMode && world.Player == poland &&
                Visible("CareersCountryName") && Find<Label>("CareersCountryName").Text == poland.DisplayName &&
                !Visible("CareersCountry") && Find<Button>("CareersCountry").Disabled &&
                !Visible("CareersCountryPicker") && !Visible("CareersCountrySearch") && Visible("CareersBody"),
                stage + " shows the player's own country, with no switcher");
        }
        var original = Loc.Language;
        try
        {
            var other = world.NationByTag("USA");
            if (game.IsNewShellActive)
            {
                game.OpenNewShellCountryDossier(other);
                await Wait(.25);
                var work = Find<Control>("ShellWorkPanel");
                async Task Tab(string title)
                {
                    var tab = work.FindChildren("*", "Button", true, false).OfType<Button>()
                        .First(b => b.IsVisibleInTree() && b.Text == Loc.Get(title));
                    tab.EmitSignal(BaseButton.SignalName.Pressed);
                    await Wait(.25);
                }
                await Tab("Society");
                Check(Visible("ShellSocietyMetersCard") && !Visible("ShellSocietyCareers") &&
                    !Visible("ShellEstateCouncil"), "foreign public society stays open without internal affairs");
                game.VerificationOpenCareersFor(other.Id);
                await Wait(.2);
                Check(work.IsVisibleInTree() && Visible("ShellSocietyMetersCard") && !Visible("PoliticalCareersPanel"),
                    "a stale foreign link cannot replace an open public dossier");
                await Tab("Diplomacy");
                Check(Visible("ShellDipBilateralCard"), "foreign diplomacy remains reachable");
                game.OpenNewShellCountryDossier(poland);
                await Wait(.2);
                await Tab("Society");
                Check(Visible("ShellSocietyCareers"), "own dossier keeps its internal affairs entry");
                game.CloseNewShellWorkPanel(unpinnedOnly: false);
                await Wait(.15);
            }
            var before = CampaignFingerprint.Of(world);
            game.Call("OpenScreen", "State Affairs");
            await Wait(.65);
            await Click("StateAffairsCareers");
            CheckOwner("Legacy leadership");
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
            CheckOwner("State Affairs");
            var beforeVisit = CampaignFingerprint.Of(world);
            // Stale input can outlive a hidden button or a previous role.
            Find<Button>("CareersCountry").EmitSignal(BaseButton.SignalName.Pressed);
            game.VerificationOpenCareersFor(other.Id);
            await Wait(.2);
            CheckOwner("Foreign callback refused");
            Check(beforeVisit == CampaignFingerprint.Of(world), "refused entry issues no order");
            game.VerificationToggleObserverMode();
            await Wait(.35);
            Check(world.ObserverMode && Visible("CareersCountry") && !Visible("CareersCountryName"),
                "F7 makes the observer's country switcher available");
            var beforeBrowse = CampaignFingerprint.Of(world);
            await Click("CareersCountry");
            var search = Find<LineEdit>("CareersCountrySearch");
            search.Text = other.Tag;
            search.EmitSignal(LineEdit.SignalName.TextChanged, other.Tag);
            await Wait(.2);
            await Click("CareersNation" + other.Id);
            Check(Find<Button>("CareersCountry").Text.Contains(other.DisplayName, StringComparison.Ordinal) &&
                Find<Label>("CareersCurrentRuler").Text == Loc.Get(Rulers.HeadOfState(world, other).Name) &&
                world.Player == poland && beforeBrowse == CampaignFingerprint.Of(world),
                "observer sees a foreign office without transferring authority");
            game.VerificationToggleObserverMode();
            await Wait(.35);
            CheckOwner("F7 returns from foreign offices");
            Check(Visible("CareersPersonName") && !Visible("CareersCurrentRuler"),
                "the player's roster replaces the foreign profile");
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
            game.VerificationToggleObserverMode();
            await Wait(.35);
            await Click("CareersCountry");
            var focused = Find<LineEdit>("CareersCountrySearch");
            focused.GrabFocus();
            Check(focused.IsVisibleInTree(), "observer can search again after taking a seat");
            game.VerificationToggleObserverMode();
            await Wait(.35);
            CheckOwner("Returning while the search field has focus");
            Check(Find<Control>("CareersCountryPicker").GetChildCount() == 0,
                "the old country results are removed");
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

public partial class DealOrForceGame
{
    internal void VerificationOpenCareersFor(int nationId) => OpenCareersFor(nationId);
}
