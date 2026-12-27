using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class ExileTerritorySaveTests
{
    [TestSuite("--exile-save-territory-only", Order = 3293, IncludeInDefaultRun = false,
        Description = "Disk saves distinguish exile population, foreign control and restored ownership.")]
    public static void Run()
    {
        Exercise(ownsHome: false, controlsHome: false);
        Exercise(ownsHome: false, controlsHome: true);
        Exercise(ownsHome: true, controlsHome: false);
        Exercise(ownsHome: true, controlsHome: true, legacyOwners: true);
        Exercise(ownsHome: false, controlsHome: true, retired: true);
        Exercise(ownsHome: true, controlsHome: false, retired: true);
    }

    private static void Exercise(bool ownsHome, bool controlsHome, bool legacyOwners = false, bool retired = false)
    {
        const ushort hostIndex = 501, exileIndex = 502;
        var caption = $"owner={ownsHome} control={controlsHome} legacy={legacyOwners} retired={retired}";
        var c = new Campaign(20260830, new Defines()) { ScenarioId = "exile_disk_fixture" };
        var host = c.AddNation(new Nation { Tag = "HST", MapIndex = hostIndex, Population = 1_000_000,
            Gdp = 10, Treasury = 10, CapitalStateMapIndex = 3001 });
        var exile = c.AddNation(new Nation { Tag = "G25", MapIndex = exileIndex,
            Gdp = .05f, Treasury = 1, Government = "parliamentary_republic" });
        var homeOwner = ownsHome ? exile : host;
        foreach (var (index, owner) in new[] { (3001, host), (3002, homeOwner) })
        {
            var region = new ScenarioState { Id = "exile_" + index, Name = "Region " + index,
                MapIndex = index, NationId = owner.Tag, NationMapIndex = owner.MapIndex, Population = 500_000 };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = region.Population });
            c.States.Add(region);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 700);
        var cells = Enumerable.Range(0, 128).Select(i => (ushort)(i % 16 < 8 ? 3001 : 3002)).ToArray();
        var owners = cells.Select(cell => cell == 3001 ? hostIndex : (ushort)homeOwner.MapIndex).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 16, 8, _ => false));
        c.ConfigureSinglePlayer(host.Id);
        SovereignFinance.NormalizeAccounts(c);
        var home = c.ProvinceMap.ProvincesOfState(3002);
        Check(home.Length > 0 && c.HasOwnedLand(exile) == ownsHome, caption + " fixture ownership");
        foreach (var p in home) c.ProvinceController[p] = controlsHome ? exileIndex : hostIndex;

        // A government may still have people abroad. Older same-format saves
        // can instead contain a government already home with stale exile flags.
        exile.Population = ownsHome ? 0 : 17_000;
        exile.Movement = new MovementState { Exile = true, Landless = true,
            HeadquartersStateMapIndex = 3001, Legitimacy = .6f, Cadres = 4000 };
        exile.Movement.RecognisedBy.Add(host.Id);
        exile.Movement.Homeland.Add("exile_3002");
        exile.DebtInitialized = exile.DebtMechanicActive = true;
        exile.PublicDebt = 12.79f;
        exile.DebtArrears = .08f;
        exile.DebtCondition = DebtCondition.Default;
        c.Fallen.Add(exile.Id);
        if (retired) exile.Movement = null;
        else Movements.Place(c);

        var dir = Directory.CreateTempSubdirectory("dof-exile-disk-");
        var path = Path.Combine(dir.FullName, "case" + SaveSystem.Extension);
        try
        {
            // Use the real disk reader. ImportNetworkSnapshot bypasses the
            // disk-only migration that caused the 1904 checkpoint mismatch.
            var payload = SaveSystem.CampaignSave.Capture(c, "");
            if (legacyOwners) payload.ProvinceOwner = Array.Empty<ushort>();
            using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
                SaveSystem.WriteBinary(stream, payload, null, SaveContainer.BrotliCodec, 1);
            var load = SaveSystem.Load(dir.FullName, "case", "");
            Check(load.Success, caption + " disk load " + load.Warning);
            var back = load.Campaign;
            var nation = back.NationById(exile.Id);
            if (!ownsHome && !retired)
                Check(back.StatesOf(nation).Length == 0 && nation.Movement is { Landless: true } &&
                    nation.Movement.RecognisedBy.SetEquals(new[] { host.Id }), caption + " prior to map attachment");

            var raster = c.ProvinceMap.CloneForOverrides();
            if (!legacyOwners)
                foreach (var p in home) raster.ProvinceToNation[p] = ownsHome ? hostIndex : exileIndex;
            back.AttachProvinceTopology(raster);
            Check(back.HasOwnedLand(nation) == ownsHome && (back.StatesOf(nation).Length > 0) == ownsHome,
                caption + " loaded boundaries");
            if (retired)
                Check(nation.Movement is null, caption + " no movement created by repair");
            else
                Check(nation.Movement is { Exile: true } && nation.Movement.Landless == !ownsHome &&
                    back.Fallen.Contains(nation.Id) == !ownsHome, caption + " status follows ownership");
            Check(ownsHome
                ? nation.PublicDebt == 12.79f && nation.DebtArrears == .08f && nation.DebtCondition == DebtCondition.Default
                : nation.PublicDebt == 0 && nation.DebtArrears == 0 && nation.DebtCondition == DebtCondition.Current,
                caption + " only actual loss of the last province discharges state debt");
            if (!retired)
                Check(ownsHome ? nation.Movement.RecognisedBy.Count == 0 :
                    nation.Movement.RecognisedBy.SetEquals(new[] { host.Id }), caption + " recognition follows ownership");
        }
        finally
        {
            File.Delete(path);
            dir.Delete();
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Exile disk: " + label);
        Console.WriteLine("PASS exile disk: " + label);
    }
}
