// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce.Platform;

/// <summary>A document chosen by the player. A grant is used only for the current operation.</summary>
internal sealed class CampaignDocuments(string root)
{
    private static ITransferDocument Open(string path, bool writing)
    {
        // The picker already created the SAF document. WRITE would truncate it before IsEmpty.
        if (OS.GetName() == "Android") return new AndroidSaveDocument(path,
            writing ? Godot.FileAccess.ModeFlags.ReadWrite : Godot.FileAccess.ModeFlags.Read);
        if (!Path.IsPathFullyQualified(path)) throw new IOException();
        return new StreamDocument(new FileStream(path, writing ? FileMode.CreateNew : FileMode.Open,
            writing ? System.IO.FileAccess.Write : System.IO.FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.SequentialScan));
    }

    internal SaveTransferError Read(string source, CancellationToken token, out SaveTransfer draft)
    {
        draft = null;
        using var input = Open(source, false);
        return SaveTransfer.StageImport(root, input, out draft, token);
    }

    internal string Write(string path, SaveTransfer draft, CancellationToken token)
    {
        var guard = Destination(ref path);
        if (guard != null) return guard;
        token.ThrowIfCancellationRequested();
        using (var output = Open(path, true))
        {
            if (draft.WriteTo(output, token) != SaveTransferError.None) return "partial";
        }
        // Some providers report errors only after the document is closed.
        using var check = Open(path, false);
        return draft.Matches(check, token) ? null : "partial";
    }

    private string Destination(ref string path)
    {
        if (OS.GetName() == "Android") return CheckAndroidDestination(path);
        if (string.IsNullOrEmpty(Path.GetExtension(path))) path += SaveSystem.Extension;
        if (File.Exists(path)) return "exists";
        if (!path.EndsWith(SaveSystem.Extension, StringComparison.OrdinalIgnoreCase)) return "unsupported";
        // Keep external documents out of the application's archive. The player
        // has to confirm each incoming campaign before it gets a new slot.
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        return "io";
    }

    private static string CheckAndroidDestination(string uri)
    {
        // A provider can return an existing document, or report length zero on
        // an I/O error. Prove EOF through a separate read handle before opening
        // a writer. Send also checks the position and length of the writer.
        using var existing = Open(uri, false);
        return existing.Read(stackalloc byte[1]) == 0 ? null : "exists";
    }
}
