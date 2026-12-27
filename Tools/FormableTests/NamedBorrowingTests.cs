// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

public static class NamedBorrowingTests
{
    private static void Check(bool valid, string label)
    {
        if (!valid) throw new Exception("named borrowing: " + label);
        Console.WriteLine("PASS named borrowing: " + label);
    }

    private static bool Near(float x, float y) => MathF.Abs(x - y) < .00004f;

    internal static Campaign Fresh()
    {
        var c = new Campaign(618) { ScenarioId = "named_borrowing_fixture" };
        var borrower = new Nation { Id = 0, MapIndex = 511, Tag = "BOR", Name = "Borrower",
            Treasury = 10f, Gdp = 100f, Population = 10_000, OutputScale = 1f, CapitalStateMapIndex = 3001 };
        var state = new Nation { Id = 1, MapIndex = 512, Tag = "LEN", Name = "Lender",
            Treasury = 50f, Gdp = 1000f, Population = 20_000, OutputScale = 1f, CapitalStateMapIndex = 3002 };
        var movement = new Nation { Id = 2, MapIndex = 513, Tag = "MOV", Name = "Movement",
            Treasury = 1f, Gdp = .01f, Population = 0, OutputScale = 1f,
            Movement = new MovementState { Landless = true } };
        c.Nations.Add(borrower); c.Nations.Add(state); c.Nations.Add(movement);
        for (var i = 0; i < 2; i++)
        {
            var n = c.Nations[i];
            c.States.Add(new ScenarioState { MapIndex = n.CapitalStateMapIndex, NationMapIndex = n.MapIndex,
                Id = "loan_region_" + i, NationId = n.Tag, Name = n.Name, Population = n.Population });
        }
        var stateCells = Enumerable.Range(0, 24).Select(p => (ushort)(3001 + (p % 12) / 6)).ToArray();
        var ownerCells = Enumerable.Range(0, 24).Select(p => (ushort)(511 + (p % 12) / 6)).ToArray();
        var map = ProvinceTopology.Build(stateCells, ownerCells, 12, 2, _ => false);
        c.AttachProvinceTopology(map);
        foreach (var n in c.Nations.Take(2))
        {
            n.CapitalProvinceId = Enumerable.Range(1, map.ProvinceCount)
                .First(p => map.ProvinceToState[p] == n.CapitalStateMapIndex);
            var centre = map.CenterOf(n.CapitalProvinceId);
            n.CapitalLatitude = centre.Latitude;
            n.CapitalLongitude = centre.Longitude;
        }
        c.ConfigureSinglePlayer(borrower.Id);
        SovereignFinance.NormalizeAccounts(c);
        c.SetFeature("public_debt", true);
        return c;
    }

    [TestSuite("--named-borrowing-only", Order = 1611, IncludeInDefaultRun = true,
        Description = "Borrower-initiated development loans, sovereign finance entry, cash conservation, save roundtrip and real instalments.")]
    public static void Run()
    {
        var c = Fresh();
        var map = c.ProvinceMap;
        var borrower = c.Nations[0];
        var state = c.Nations[1];
        var movement = c.Nations[2];

        void Send(NamedBorrowingCommand cmd)
        {
            c.Commands.Enqueue(cmd); c.Commands.ApplyAll(c);
        }
        NamedBorrowingCommand Make(int id, NamedLoanQuote q, float? amount = null) =>
            new() { IssuerId = borrower.Id, LenderId = id, Amount = amount ?? q.Advance, Weeks = q.Weeks, AcceptedTotal = q.Total };
        var beforeQuote = CampaignFingerprint.Of(c);
        Check(NamedBorrowing.Quote(c, borrower.Id, state.Id, 1f, 52).Refusal == "named_loan.trust" &&
            beforeQuote == CampaignFingerprint.Of(c), "quote explains low trust and does not create relations, cash or state");
        CampaignDiplomacy.Get(c, borrower.Id, state.Id).Opinion = 60f;
        var shortQuote = NamedBorrowing.Quote(c, borrower.Id, state.Id, 1f, 26);
        var longQuote = NamedBorrowing.Quote(c, borrower.Id, state.Id, 1f, 104);
        Check(shortQuote.CanSign && longQuote.CanSign && shortQuote.Total < longQuote.Total &&
            shortQuote.Weekly > longQuote.Weekly && shortQuote.Maximum > 1f, "short versus long changes cost and cash-flow");
        var cashTotal = borrower.Treasury + state.Treasury + movement.Treasury;
        c.Defines.LoanInterest += .02f;
        var stale = Make(state.Id, shortQuote);
        Send(stale);
        c.Defines.LoanInterest -= .02f;
        Check(stale.Refusal == "named_loan.terms_changed" && NamedBorrowing.Current(c, borrower.Id, state.Id) is null,
            "changed price is refused, not silently signed");
        var refreshedQuote = NamedBorrowing.Quote(c, borrower.Id, state.Id, 1f, 26);
        var cmd = Make(state.Id, refreshedQuote);
        Check(NetworkCommandCodec.TryEncode(cmd, out var type, out var json) &&
            NetworkCommandCodec.TryDecode(type, json, out var decoded) &&
            decoded is NamedBorrowingCommand wire && wire.AcceptedTotal == refreshedQuote.Total &&
            wire.LenderId == state.Id, "real command carries lender identity and the accepted price");
        Send(cmd);
        var contract = NamedBorrowing.Current(c, borrower.Id, state.Id);
        Check(cmd.Processed && cmd.Refusal == "" && contract?.LoanOutstanding == refreshedQuote.Total &&
            Near(state.Treasury, 49f) && Near(borrower.Treasury, 11f) && borrower.PublicDebt == 0f,
            "finance command transfers existing money and stores a separate named liability");
        var duplicate = Make(state.Id, refreshedQuote);
        Send(duplicate);
        Check(duplicate.Refusal == "named_loan.existing" && Near(state.Treasury, 49f) && Near(borrower.Treasury, 11f),
            "queued duplicate cannot double-disburse");

        Check(NamedBorrowing.Quote(c, borrower.Id, movement.Id, .025f, 52).Refusal == "named_loan.movement_trust",
            "movement with no relationship can refuse");
        movement.Movement.RecognisedBy.Add(borrower.Id);
        var movementQuote = NamedBorrowing.Quote(c, borrower.Id, movement.Id, .025f, 52);
        var movementOrder = Make(movement.Id, movementQuote);
        Send(movementOrder);
        Check(movementQuote.CanSign && movementOrder.Processed && movementOrder.Refusal == "" &&
            Near(movement.Treasury, .975f) && Near(borrower.Treasury, 11.025f) &&
            Near(cashTotal, borrower.Treasury + state.Treasury + movement.Treasury),
            "a landless zero-population movement can actually lend from an independent funded treasury");

        var imported = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "named-loans"), "named-loans");
        if (!imported.Success) throw new Exception(imported.Warning);
        c = imported.Campaign;
        c.AttachProvinceTopology(map);
        borrower = c.NationById(borrower.Id); state = c.NationById(state.Id); movement = c.NationById(movement.Id);
        contract = NamedBorrowing.Current(c, borrower.Id, state.Id);
        var motionContract = NamedBorrowing.Current(c, borrower.Id, movement.Id);
        Check(contract?.LoanOutstanding == refreshedQuote.Total && contract.LoanWeekly == refreshedQuote.Weekly &&
            motionContract?.LoanOutstanding == movementQuote.Total && motionContract.LoanWeekly == movementQuote.Weekly &&
            Near(state.Treasury, 49f) && Near(movement.Treasury, .975f), "normal campaign snapshot roundtrip saves both creditors and exact terms");
        var manual = new NamedBorrowingCommand { IssuerId = borrower.Id, LenderId = movement.Id,
            Amount = movementQuote.Total, IsRepayment = true, ExpectedOutstanding = movementQuote.Total };
        Send(manual);
        Check(manual.Refusal == "" && NamedBorrowing.Current(c, borrower.Id, movement.Id) is null &&
            Near(movement.Treasury, .975f + movementQuote.Total), "early payoff reaches the real movement and closes only its contract");

        c.RestoreRuntimeState(c.Date, 6, true, c.Random.State, c.Player.Id, c.HumanSeats.ToArray(),
            c.ActiveSeat, c.NextBattleId, c.MapRevision, c.InitialDeploymentCompleted, c.ProvinceController,
            c.ProvinceOccupation, c.ProvinceMap.ProvinceToNation, c.ProvinceMap.ProvinceToState);
        var prior = borrower.Treasury;
        DiplomaticGestures.Tick(c);
        Check(Near(contract.LoanOutstanding, refreshedQuote.Total - refreshedQuote.Weekly) &&
            Near(state.Treasury, 49f + refreshedQuote.Weekly) && Near(borrower.Treasury, prior - refreshedQuote.Weekly),
            "existing weekly instalment stage services the new contract from cash");
        Check(Near(borrower.Treasury + state.Treasury + movement.Treasury, cashTotal),
            "disbursement and both kinds of payment conserve the treasuries' total");

        var oldBalance = contract.LoanOutstanding;
        var partial = new NamedBorrowingCommand { IssuerId = borrower.Id, LenderId = state.Id,
            Amount = .01f, IsRepayment = true, ExpectedOutstanding = oldBalance };
        Send(partial);
        var once = borrower.Treasury;
        Send(partial);
        Check(partial.Refusal == "named_loan.terms_changed" && Near(borrower.Treasury, once) &&
            Near(contract.LoanOutstanding, oldBalance - .01f), "replayed partial payment from a stale displayed balance cannot debit twice");

        var root = Directory.GetCurrentDirectory();
        var financeScreen = File.ReadAllText(Path.Combine(root, "Scripts", "ui", "SovereignFinanceWorkspaceUI.cs"));
        var namedScreen = File.ReadAllText(Path.Combine(root, "Scripts", "ui", "SovereignBorrowingUI.cs"));
        Check(financeScreen.Contains("FinanceOpenNamedBorrowing", StringComparison.Ordinal) &&
            financeScreen.Contains("OpenNamedBorrowing", StringComparison.Ordinal) &&
            financeScreen.Contains("Issue bonds", StringComparison.Ordinal) &&
            namedScreen.Contains("NamedBorrowing.Preview(world", StringComparison.Ordinal) &&
            namedScreen.Contains("CommitImmediateCampaignCommand(cmd)", StringComparison.Ordinal) &&
            namedScreen.Contains("IsRepayment = true", StringComparison.Ordinal),
            "existing sovereign finance keeps its bond action and routes the named-loans window through the tested command");
        foreach (var language in new[] { "english", "russian" })
        {
            using var locale = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "game", "localization", language, "zz_named_borrowing.json")));
            Check(locale.RootElement.GetProperty("named_loan.quote").GetString().Contains("{4}", StringComparison.Ordinal),
                $"the signed price and limit have {language} localization");
        }
    }
}
