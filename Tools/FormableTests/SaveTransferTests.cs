// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using DealOrForce.Simulation;

internal static class SaveTransferTests
{
    [TestSuite("--save-transfer-only", IncludeInDefaultRun = false,
        Description = "Copy single JSON and BDF3 campaigns through non-seekable streams, verify and commit explicitly.")]
    internal static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("transfer");
        var prior = MapCatalog.ActiveMapId;
        try
        {
            Check(MapCatalog.SetActiveMap(MapCatalog.StandardId), "fixture map");
            foreach (bool text in new[] { false, true })
            {
                var root = Path.Combine(sandbox.Folder, text ? "text" : "binary");
                var pair = Make(root, text);
                RoundTrip(pair);
                Previous(pair);
                FailurePaths(pair);
                OutputFailure(pair);
                SeekableTargets(pair);
                ArchiveSuffixes(pair);
                SaveTransferDataTests.Rejections(root, pair.Bytes, text);
            }
            sandbox.Passed();
        }
        finally { MapCatalog.SetActiveMap(prior); }
        Console.WriteLine("PASS save transfer");
    }

    internal static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Save transfer: " + detail);
    }

    private sealed record Copies(string Root, byte[] Bytes);

    private static Copies Make(string root, bool text)
    {
        var world = ExclaveSupplyTests.Rack();
        world.ConfigureSinglePlayer(0);
        world.Defines.SaveTextFormat = text;
        SaveSystem.Save(root, "quicksave", world, "", "Śląsk · Тест");
        var bytes = File.ReadAllBytes(Path.Combine(root, "quicksave.dofsave"));
        File.WriteAllBytes(Path.Combine(root, "other.dofsave"), bytes);
        return new(root, bytes);
    }

    private static void RoundTrip(Copies pair)
    {
        var (root, bytes) = pair;
        var before = SaveSystem.List(root);
        var selected = before.Single(s => s.Slot == "other");
        var original = SaveSystem.Load(root, selected.Slot, "", selected.ProvinceCount);
        Check(original.Success, original.Warning);
        var exported = Export(pair, new ArchiveSelection(selected, false));
        Check(exported.SequenceEqual(bytes), "export selected bytes without rewriting embedded quicksave");
        var slot = Import(pair with { Bytes = exported });
        var archive = SaveSystem.List(root);
        Check(archive.Count == 3 && archive.Single(s => s.Slot == slot).DisplayName == selected.DisplayName, "local archive identity");
        foreach (var name in new[] { "other", "quicksave", slot })
            Check(File.ReadAllBytes(Path.Combine(root, name + ".dofsave")).SequenceEqual(bytes), "no replacement");
        var loaded = SaveSystem.Load(root, slot, "", selected.ProvinceCount);
        Check(loaded.Success && loaded.Metadata.Slot == slot, "load exactly new slot");
        Check(CampaignFingerprint.Of(loaded.Campaign) == CampaignFingerprint.Of(original.Campaign), "same restored campaign");
    }

    private static byte[] Export(Copies pair, ArchiveSelection selected)
    {
        Check(SaveTransfer.StageExport(pair.Root, selected, out var draft) == SaveTransferError.None, "stage export");
        using var close = draft;
        using var file = new Document(Array.Empty<byte>());
        Check(draft.Metadata.Slot == selected.Save.Slot, "export actual card");
        Check(draft.Commit(out _) != SaveTransferError.None, "export cannot import");
        Check(draft.WriteTo(file) == SaveTransferError.None, "write only");
        VerifyDestination(draft, file.Bytes);
        Check(draft.WriteTo(file) != SaveTransferError.None, "no second append");
        return file.Bytes;
    }

    private static void VerifyDestination(SaveTransfer draft, byte[] exported)
    {
        using var valid = new Document(exported);
        using var truncated = new Document(exported[..^1]);
        using var appended = new Document([.. exported, 0]);
        var damaged = (byte[])exported.Clone();
        damaged[^1] ^= 1;
        using var replaced = new Document(damaged);
        Check(draft.Matches(valid), "read the final document in short blocks");
        Check(!draft.Matches(truncated), "reject incomplete write");
        Check(!draft.Matches(appended), "reject extra bytes after the copy");
        Check(!draft.Matches(replaced), "reject a same-length change");
    }

    private static string Import(Copies pair)
    {
        var (root, bytes) = pair;
        using var file = new Document(bytes);
        var map = MapCatalog.ActiveMapId;
        var count = SaveSystem.List(root).Count;
        var result = SaveTransfer.StageImport(root, file, out var draft);
        Check(result == SaveTransferError.None, "stage import " + result);
        using var close = draft;
        Check(draft.Bytes == bytes.Length && draft.Sha256 == Convert.ToHexString(SHA256.HashData(bytes)), "exact length and hash");
        Check(MapCatalog.ActiveMapId == map && SaveSystem.List(root).Count == count, "preview changes no map or archive");
        Check(!file.Disposed && draft.WriteTo(file) != SaveTransferError.None, "caller owns input");
        draft.Metadata.Slot = "../quicksave";
        Check(draft.Commit(out var slot) == SaveTransferError.None, "commit");
        Check(slot.StartsWith("import_", StringComparison.Ordinal) && slot.Length == 39, "generated slot");
        Check(draft.Commit(out _) != SaveTransferError.None, "confirmation once");
        return slot;
    }

    private static void Previous(Copies pair)
    {
        var (root, original) = pair;
        var old = SaveSystem.List(root).Single(s => s.Slot == "quicksave");
        var changed = ExclaveSupplyTests.Rack();
        changed.ConfigureSinglePlayer(1);
        SaveSystem.Save(root, "quicksave", changed, "", "Replacement");
        Check(SaveTransfer.StageExport(root, new ArchiveSelection(old, false), out _) == SaveTransferError.Changed, "rotated since selection");
        var backup = SaveSystem.ListPrevious(root).Single();
        Check(Export(pair, new ArchiveSelection(backup, true)).SequenceEqual(original), "intentional previous version only");
        backup.Slot = "quick save";
        Check(SaveTransfer.StageExport(root, new ArchiveSelection(backup, true), out _) == SaveTransferError.NotFound, "no normalized fallback");
    }

    private static void FailurePaths(Copies pair)
    {
        var (root, bytes) = pair;
        var before = SaveSystem.List(root).Count;
        using var file = new Document(bytes);
        Check(SaveTransfer.StageImport(root, file, out var draft) == SaveTransferError.None, "cancellable draft");
        draft.Dispose();
        Check(draft.Commit(out _) == SaveTransferError.Invalid, "discarded");
        using var stop = new CancellationTokenSource();
        using var slow = new Document(bytes) { OnRead = stop.Cancel };
        Check(SaveTransfer.StageImport(root, slow, out _, stop.Token) == SaveTransferError.Cancelled, "cancel during stream");
        using var broken = new Document(bytes) { OnRead = () => throw new IOException() };
        Check(SaveTransfer.StageImport(root, broken, out _) == SaveTransferError.Io, "interrupted input");
        Check(SaveSystem.List(root).Count == before, "unchanged archive after cancellation");
        Check(!Directory.EnumerateFiles(root, "*.part", SearchOption.AllDirectories).Any(), "no partial files");
    }

    private static void ArchiveSuffixes(Copies pair)
    {
        var index = 0;
        foreach (var suffix in new[] { ".dfsave", ".bdfsave", ".bdfsave.json", ".dofsave.json", ".dfsave.json" })
        {
            var slot = "Imported copy " + ++index;
            var path = Path.Combine(pair.Root, slot + suffix);
            File.WriteAllBytes(path, pair.Bytes);
            var card = SaveSystem.List(pair.Root).Single(s => s.Slot == slot);
            Check(Export(pair, new ArchiveSelection(card, false)).SequenceEqual(pair.Bytes), "recognised contents in " + suffix);
            Check(File.ReadAllBytes(path).SequenceEqual(pair.Bytes), "retained original " + suffix);
            Check(!File.Exists(Path.Combine(pair.Root, slot + SaveSystem.Extension)), "no source rename");
        }
    }

    private static void SeekableTargets(Copies pair)
    {
        using var occupied = new MemoryStream(new byte[] { 1, 2, 3 }, writable: true);
        using var offset = new MemoryStream { Position = 17 };
        using var empty = new MemoryStream();
        Check(Output(pair, occupied) == SaveTransferError.Io, "non-empty output refused");
        Check(occupied.Position == 0 && occupied.ToArray().SequenceEqual(new byte[] { 1, 2, 3 }), "no overwrite");
        Check(Output(pair, offset) == SaveTransferError.Io, "mispositioned output refused");
        Check(offset.Position == 17 && offset.Length == 0, "no seek or padding");
        Check(Output(pair, empty) == SaveTransferError.None && empty.ToArray().SequenceEqual(pair.Bytes), "new file");
    }

    private static SaveTransferError Output(Copies pair, Stream destination)
    {
        var card = SaveSystem.List(pair.Root).Single(s => s.Slot == "other");
        Check(SaveTransfer.StageExport(pair.Root, new ArchiveSelection(card, false), out var draft) == SaveTransferError.None, "fresh draft");
        using var release = draft;
        return draft.WriteTo(new StreamDocument(destination));
    }

    private static void OutputFailure(Copies pair)
    {
        var card = SaveSystem.List(pair.Root).Single(s => s.Slot == "other");
        Check(SaveTransfer.StageExport(pair.Root, new ArchiveSelection(card, false), out var draft) == SaveTransferError.None, "output fixture");
        using var release = draft;
        using var destination = new Document(Array.Empty<byte>()) { OnWrite = () => throw new IOException("Full disk", 112) };
        Check(draft.WriteTo(destination) == SaveTransferError.NoSpace, "partial output is not success");
        Check(!destination.Disposed, "caller owns output on failure");
        var original = File.ReadAllBytes(Path.Combine(pair.Root, "other.dofsave"));
        Check(original.SequenceEqual(pair.Bytes), "output failure left the selected campaign intact");
    }

    private sealed class Document(byte[] source) : ITransferDocument
    {
        private int _position;
        private readonly MemoryStream _out = new();
        internal byte[] Bytes => _out.ToArray();
        internal bool Disposed { get; private set; }
        internal Action OnRead { get; init; }
        internal Action OnWrite { get; init; }
        public int Read(Span<byte> buffer)
        {
            OnRead?.Invoke();
            int size = Math.Min(Math.Min(_position < 4 ? 1 : 73, buffer.Length), source.Length - _position);
            source.AsSpan(_position, size).CopyTo(buffer);
            _position += size;
            return size;
        }
        public void Write(ReadOnlySpan<byte> buffer)
        {
            OnWrite?.Invoke();
            _out.Write(buffer);
        }
        public bool IsEmpty => _out.Length == 0;
        public void Flush() { }
        public void Dispose()
        {
            Disposed = true;
            _out.Dispose();
        }
    }
}
