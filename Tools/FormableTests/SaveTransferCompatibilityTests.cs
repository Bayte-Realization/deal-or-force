// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using static SaveTransferDataTests;
using static SaveTransferTests;

internal static class SaveTransferCompatibilityTests
{
    internal static void OlderLayouts(string root, byte[] original)
    {
        using var sections = new MemoryStream();
        SaveContainer.Write(sections, graph => graph.Write(original), new(), SaveContainer.BrotliCodec, 1, SaveSystem.FormatVersion);
        Reject(root, sections.ToArray(), SaveTransferError.Unsupported);
        OlderLedger();
        var world = JsonNode.Parse(original)!.AsObject();
        world["ScenarioId"] = "campaign.v2";
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Unsupported);
        world["ScenarioId"] = "exclave_supply";
        var first = world["EmbeddedMetadata"];
        world.Remove("EmbeddedMetadata");
        world["EmbeddedMetadata"] = first;
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Unsupported);
    }

    internal static void LargeTimeline(string root, byte[] original)
    {
        var world = JsonNode.Parse(original)!.AsObject();
        var value = new string('A', 1_707_834) + "==";
        byte[] Bytes() => Encoding.UTF8.GetBytes(world.ToJsonString());
        world["MapTimeline"] = value;
        using var source = new StreamDocument(new MemoryStream(Bytes()));
        var status = SaveTransfer.StageImport(root, source, out var draft);
        Check(status == SaveTransferError.None, "long political map history " + status);
        draft.Dispose();

        world["MapTimeline"] = value[..600_000] + "=" + value[600_001..];
        Reject(root, Bytes(), SaveTransferError.Invalid);
        world["MapTimeline"] = value[..^1];
        Reject(root, Bytes(), SaveTransferError.Invalid);
        world["MapTimeline"] = null;
        world["Unrelated"] = value;
        Reject(root, Bytes(), SaveTransferError.TooLarge);
    }

    private static void OlderLedger()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            SaveHistoryTable.Write(writer, new(), SaveHistoryTable.Columns - 1);
        stream.Position = 0;
        using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            Check(SaveHistoryTable.Read(reader).Count == 0, "old columns still load locally");
        stream.Position = 0;
        var section = new SaveContainer.Section(SaveContainer.HistorySection, 0, 0, 0, stream.Length, stream.Length);
        var code = TransferFailure.Try(() => TransferTables.Check(stream, section, default));
        Check(code == SaveTransferError.Unsupported, "old columns are unsupported, not corrupt");
    }
}
