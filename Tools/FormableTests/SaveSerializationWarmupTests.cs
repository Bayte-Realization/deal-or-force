using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using DealOrForce.Simulation;

static class SaveSerializationWarmupTests
{
    public static void Run()
    {
        RelationDefaults();
        var campaign = Campaign.CreateBootstrap(61109);
        var state = campaign.States.First(s => s.NationMapIndex == campaign.Player.MapIndex);
        campaign.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)state.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)campaign.Player.MapIndex, 512).ToArray(), 32, 16, _ => false));
        campaign.Armies.Clear();
        foreach (var nation in campaign.Nations) TacticalDoctrines.EnsureShelves(nation);
        var fingerprint = CampaignFingerprint.Of(campaign);
        var random = campaign.Random.State;

        SaveStringTable.Use(new[] { "", "modded_faith", "modded_culture" });
        SaveStringTable.InternIds = false;
        var callerThread = Environment.CurrentManagedThreadId;
        var workerThread = Task.Run(() =>
        {
            SaveSystem.WarmSerializationContracts();
            return Environment.CurrentManagedThreadId;
        }).GetAwaiter().GetResult();
        Check(workerThread != callerThread, "contracts can be prepared on a worker without a campaign argument");
        Check(!SaveStringTable.InternIds && SaveStringTable.At(1) == "modded_faith",
            "warming leaves the active readable-save string context alone");
        SaveStringTable.InternIds = true;
        Check(SaveStringTable.IndexOf("modded_culture") == 2, "warming does not replace compact population IDs");
        Check(CampaignFingerprint.Of(campaign) == fingerprint && campaign.Random.State == random,
            "warming neither advances nor changes the existing world");

        var types = SaveDefaults.Types;
        var members = SaveDefaults.Members;
        Task.WaitAll(Enumerable.Range(0, 4).Select(_ => Task.Run(SaveSystem.WarmSerializationContracts)).ToArray());
        Check(SaveDefaults.Types == types && SaveDefaults.Members == members,
            "repeated and concurrent warming reuses the same contracts");

        using var fixture = new SaveFixtureDirectory("save-warmup");
        var folder = fixture.Folder;
        foreach (var text in new[] { false, true })
        {
            campaign.Defines.SaveTextFormat = text;
            fingerprint = CampaignFingerprint.Of(campaign);
            // The save is prepared in one pass: history is emptied, the payload is written, and
            // the real history is spliced into the tail. A field ordered after History breaks
            // that and the whole payload is serialized twice - invisible in the file, 0.45 s of
            // every autosave, and exactly the kind of freeze a player reports as "it hangs".
            SimProfiler.Reset();
            var prepared = SaveSystem.Prepare(folder, text ? "readable" : "compact", campaign, "warmup-test");
            var writtenTwice = SimProfiler.All.Any(sample =>
                sample.Name.Trim() == "save:serialize_again" && sample.Runs > 0);
            Check(!writtenTwice,
                $"{(text ? "readable" : "compact")} save is written once, not twice: no field may be ordered after History");
            Check(SaveDefaults.Types == types && SaveDefaults.Members == members,
                $"first {(text ? "readable" : "compact")} save does not discover more default contracts");
            Task.Run(prepared.Commit).GetAwaiter().GetResult();
            var loaded = SaveSystem.Load(folder, text ? "readable" : "compact", "warmup-test");
            Check(loaded.Success && CampaignFingerprint.Of(loaded.Campaign) == fingerprint,
                $"{(text ? "readable" : "compact")} save still loads as the captured world");
        }
        Check(CampaignFingerprint.Of(campaign) == fingerprint && campaign.Random.State == random,
            "preparing and committing both formats leaves the source world unchanged");
        fixture.Passed();
    }

    private static void RelationDefaults()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SaveDefaults.Modify } }
        };
        const string legacy = """{"MediatorId":"0","AllianceCohesion":"0","AllianceProgramRelief":true}""";
        var row = JsonSerializer.Deserialize<DiplomaticRelation>(legacy, options);
        var saved = JsonSerializer.Serialize(row, options);
        var restored = JsonSerializer.Deserialize<DiplomaticRelation>(saved, options);
        Check(restored.MediatorId == 0 && restored.AllianceCohesion == 0 && restored.AllianceProgramRelief,
            "quoted zero overrides nonzero diplomacy defaults and the relief flag survives");
        foreach (var name in new[] { "MediatorId", "AllianceCohesion", "AllianceProgramRelief" })
            RejectNullScalar(options, name);

        if (Environment.GetEnvironmentVariable("DOF_SAVE_KEEP_DEFAULTS") == "1") return;
        var rows = Enumerable.Repeat(new DiplomaticRelation(), 1024).ToArray();
        JsonSerializer.Serialize(Stream.Null, rows, options);
        var before = GC.GetAllocatedBytesForCurrentThread();
        JsonSerializer.Serialize(Stream.Null, rows, options);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(allocated < 1024 * rows.Length,
            $"unchanged diplomacy properties avoid per-number boxing ({allocated / rows.Length} bytes per row)");
    }

    private static void RejectNullScalar(JsonSerializerOptions options, string name)
    {
        var rejected = false;
        try { JsonSerializer.Deserialize<DiplomaticRelation>($"{{\"{name}\":null}}", options); }
        catch (JsonException) { rejected = true; }
        Check(rejected, $"null remains invalid for {name}");
    }

    private static void Check(bool ok, string note)
    {
        if (!ok) throw new Exception("FAIL save warmup: " + note);
        Console.WriteLine("PASS save warmup: " + note);
    }
}
