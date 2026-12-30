// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using static SaveTransferTests;

internal static class SaveTransferDataTests
{
    internal static void Rejections(string root, byte[] original, bool text)
    {
        int count = SaveSystem.List(root).Count;
        Reject(root, Array.Empty<byte>(), SaveTransferError.Invalid);
        Reject(root, Encoding.UTF8.GetBytes("BDF2-not-a-campaign"), SaveTransferError.Unsupported);
        if (text)
        {
            SaveTransferCompatibilityTests.OlderLayouts(root, original);
            SaveTransferCompatibilityTests.LargeTimeline(root, original);
            Json(root, original);
        }
        else Container(root, original);
        Check(SaveSystem.List(root).Count == count, "rejected entries stay out");
        Check(!Directory.EnumerateFiles(root, "*.part", SearchOption.AllDirectories).Any(), "bad inputs removed");
    }

    private static void Container(string root, byte[] original)
    {
        byte[] Change(int at)
        {
            var bytes = (byte[])original.Clone();
            bytes[at] ^= 1;
            return bytes;
        }

        Reject(root, Change(12), SaveTransferError.Invalid);
        Reject(root, Change(8), SaveTransferError.Incompatible);
        Reject(root, Change(44), SaveTransferError.Unsupported);
        Reject(root, original[..^1], SaveTransferError.Invalid);
        Reject(root, original.Append((byte)1).ToArray(), SaveTransferError.Invalid);
        var oversized = (byte[])original.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(oversized.AsSpan(56), SaveTransfer.ExpandedLimit);
        Reject(root, oversized, SaveTransferError.TooLarge);
    }

    private static void Json(string root, byte[] original)
    {
        var world = JsonNode.Parse(original)!.AsObject();
        var meta = world["EmbeddedMetadata"]!;
        meta["Slot"] = "../unsafe";
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Invalid);
        meta["Slot"] = "quicksave";
        world["MapId"] = "another_map";
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Invalid);
        world["MapId"] = meta["MapId"]!.GetValue<string>();
        var controllers = world["ProvinceController"]!.AsArray();
        controllers[1] = 55555;
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Invalid);
        world["ProvinceController"] = new JsonArray();
        Reject(root, Encoding.UTF8.GetBytes(world.ToJsonString()), SaveTransferError.Invalid);
        Reject(root, original[..(original.Length / 2)], SaveTransferError.Invalid);
        Reject(root, original.Concat("{}"u8.ToArray()).ToArray(), SaveTransferError.Invalid);
        WithPreamble(root, original);
    }

    private static void WithPreamble(string root, byte[] original)
    {
        var text = Encoding.UTF8.GetString(original).TrimStart('\ufeff').ReplaceLineEndings("\r\n");
        using var source = new StreamDocument(new MemoryStream(Encoding.UTF8.GetBytes("\ufeff" + text)));
        Check(SaveTransfer.StageImport(root, source, out var draft) == SaveTransferError.None, "BOM and CRLF");
        draft.Dispose();
    }

    internal static void Reject(string root, byte[] bytes, SaveTransferError expected)
    {
        using var source = new StreamDocument(new MemoryStream(bytes, writable: false));
        var actual = SaveTransfer.StageImport(root, source, out var draft);
        Check(actual == expected && draft is null, $"rejection expected {expected}, got {actual}");
    }
}
