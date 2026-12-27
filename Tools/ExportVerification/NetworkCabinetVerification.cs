// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Private QA lobby only. The client receives these conditions from the host.
    private void VerificationPrepareCabinet()
    {
        _campaign.IsPaused = true;
        var home = _campaign.NationByTag("KOR");
        var partner = _campaign.NationByTag("JPN");
        var lender = _campaign.NationByTag("FRA");
        home.PoliticalPoints = partner.PoliticalPoints = 80f;
        home.Treasury = partner.Treasury = lender.Treasury = 60f;
        CampaignDiplomacy.Get(_campaign, home.Id, lender.Id).Opinion = 60f;
        CampaignDiplomacy.Get(_campaign, partner.Id, home.Id).LastActionDay = -30;
        home.SwayStakes = new()
        {
            new SwayStake { Actor = lender.Id, Stake = 60f, Passive = 10f, Tier = 3 }
        };
        _campaign.SwayHeld = null;
    }
}

public partial class ExportVerification
{
    // Files here only rendezvous the two local test processes. Every action and
    // authoritative checkpoint crosses the actual multiplayer connection.
    private async Task VerifyCabinetPeer(DealOrForceGame game, string[] args)
    {
        int at = Array.IndexOf(args, "--verify-recovery-signal");
        if (at < 0 || at + 1 == args.Length || !game.VerificationNetworkStarted)
            throw new InvalidOperationException("The cabinet probe needs the private two-peer runner.");
        var host = args[Array.IndexOf(args, "--verify-scenario-peer") + 1] == "host";
        var root = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        var file = Path.GetFullPath(args[at + 1]);
        if (file != Path.Combine(Directory.GetParent(root)!.FullName, "client.result"))
            throw new InvalidOperationException("Unexpected cabinet proof directory.");
        string mine = host ? ".host" : ".guest", peer = host ? ".guest" : ".host";
        Campaign World() => game.VerificationWorld;
        var firstHour = World().ElapsedHours;
        var lender = World().NationByTag("FRA").Id;
        var guest = World().NationByTag("KOR").Id;
        var owner = World().NationByTag("JPN").Id;
        var previous = 0UL;
        async Task Until(string name, Func<bool> test)
        {
            var limit = Time.GetTicksMsec() + 55_000;
            while (!test())
            {
                if (Time.GetTicksMsec() > limit || File.Exists(file + ".failed" + peer))
                    throw new InvalidOperationException("Cabinet checkpoint stalled at " + name);
                await Wait(.08);
            }
        }

        async Task Sync(string name, Func<bool> arrived, bool changes = true)
        {
            await Until(name, arrived);
            var fingerprint = CampaignFingerprint.ForNetwork(World());
            Check(Loc.Language == (host ? "english" : "russian"), name + " kept each player's interface language");
            Check(World().IsPaused && World().ElapsedHours == firstHour, name + " kept the shared clock paused");
            Check(changes == (fingerprint != previous), name + " applied the expected change exactly at the boundary");
            previous = fingerprint;
            string marker = file + "." + name;
            File.WriteAllText(marker + mine + ".tmp", fingerprint.ToString("X16"));
            File.Move(marker + mine + ".tmp", marker + mine);
            await Until(name + " peer", () => File.Exists(marker + peer));
            var other = File.ReadAllText(marker + peer);
            Check(other == fingerprint.ToString("X16"), name + " peer state agrees with the local campaign");
            GD.Print($"CABINET_SYNC {name} {fingerprint:X16}");
        }

        DiplomaticRelation Contract() => NamedBorrowing.Current(World(), guest, lender);
        bool Mission() => DiplomaticOutreach.Forecast(World(), World().NationById(owner), World().NationById(guest)) is { NextPaymentIn: 7 };
        bool Counter() => ForeignSway.StakeOf(World().NationById(guest), lender)?.CounteredUntilDay > World().ElapsedDays;
        bool Receipt(int seat) => BatchActionUndo.CanUndo(World(), seat);
        var disclosure = PoliticalPolicyCatalog.Find("party_finance_disclosure");
        bool Enacted() => PoliticalPolicies.Effective(World().NationById(guest), disclosure)?.Id == disclosure.Id;
        bool Restyled() => World().NationById(guest) is { NameConvention: "region", FoundNameKind: "region", FoundNameBase.Length: > 0 };
        void Issue(ICampaignCommand command) => game.CommitImmediateCampaignCommand(command, refreshHud: false);
        try
        {
            var sites = World().Construction.Count(p => p.NationId == guest);
            var quote = NamedBorrowing.Quote(World(), guest, lender, .01f, 52, LoanPlan.GraceMonth);
            Check(quote.CanSign, "the guest can finance a project through a named lender " + quote.Refusal);
            await Sync("start", () => game.VerificationNetworkSeats == 2);
            if (host) Issue(new ImproveRelationsCommand { IssuerId = owner, TargetId = guest });
            await Sync("mission", Mission);

            if (!host) Issue(NamedBorrowingCommand.Accept(guest, lender, quote));
            await Sync("credit", () => Contract()?.Schedule?.Plan == LoanPlan.GraceMonth);

            if (!host) Issue(new SwayCommand { IssuerId = guest, TargetId = lender, Action = SwayAction.Counter });
            await Sync("counter", Counter);

            var cost = World().NationById(guest).Gdp * disclosure.CostShare;
            var balance = World().NationById(guest).Treasury;
            if (!host)
            {
                var law = new AdoptPoliticalPolicyCommand { IssuerId = guest, PolicyId = disclosure.Id };
                Issue(law);
                Check(!law.Applied && !Enacted(), "the guest does not approve their own reform before the host");
            }
            await Sync("law", Enacted);
            Check(World().NationById(guest).Treasury == balance - cost, "one debit for the reform on both machines");
            if (!host) Issue(new NameConventionCommand { IssuerId = guest, Convention = "region" });
            await Sync("title", Restyled);
            var storedName = World().NationById(guest).FoundNameBase;
            Check(World().NationById(guest).DisplayName.Length > 0, "the founding name is readable in this language");

            if (!host) game.CommitImmediateCampaignWrite(c =>
                BatchActionUndo.ExecuteEverywhereConstruction(c, c.Player,
                    new[] { c.StateByMapIndex(c.Player.CapitalStateMapIndex) }, BuildingKind.Infrastructure, 2), false);
            await Sync("sites", () => Receipt(guest) && World().Construction.Count(p => p.NationId == guest) == sites + 2);

            if (host) game.CommitImmediateCampaignWrite(c => BatchActionUndo.ExecuteZeroBudget(c, c.Player, true), false);
            await Sync("budget", () => Receipt(owner) && Receipt(guest));
            var before = World();
            if (!host)
            {
                before.Construction.Last(p => p.NationId == guest).Cost += .01f;
                Check(CampaignFingerprint.ForNetwork(before) != previous, "a different unstarted site price is detected before spending");
                game.VerificationRequestRecovery("verify-cabinet");
            }
            await Sync("recovered", () => (host || !ReferenceEquals(before, World())) &&
                Receipt(guest) && Receipt(owner) && Mission() && Counter() && Enacted() && Restyled() &&
                Contract() is not null, changes: false);
            Check(storedName == World().NationById(guest).FoundNameBase, "recovery preserves the canonical regional name");

            if (!host) game.CommitImmediateCampaignWrite(c => BatchActionUndo.TryUndo(c, guest, out _), false);
            await Sync("sites-undo", () => !Receipt(guest) && Receipt(owner) &&
                World().Construction.Count(p => p.NationId == guest) == sites);
            if (host) game.CommitImmediateCampaignWrite(c => BatchActionUndo.TryUndo(c, owner, out _), false);
            await Sync("budget-undo", () => !Receipt(owner));
            if (!host)
            {
                var debt = Contract().LoanOutstanding;
                Issue(new NamedBorrowingCommand
                {
                    IssuerId = guest, LenderId = lender, Amount = debt, IsRepayment = true, ExpectedOutstanding = debt
                });
            }
            await Sync("repay", () => Contract() is null && Counter() && Mission());
            File.WriteAllText(file + ".done" + mine, "done");
            await Until("completion", () => File.Exists(file + ".done" + peer));
        }
        catch
        {
            File.WriteAllText(file + ".failed" + mine, "fail");
            throw;
        }
        finally { game.VerificationCloseRecoveryTransport(); }
    }
}
