// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal static partial class NativePassage
{
    internal static bool FrontPassageEnabled { get; set; } = Requested();

    private static bool Requested()
    {
        var value = Environment.GetEnvironmentVariable("DOF_NATIVE_FRONT_PASSAGE");
        return value != "0" && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    // Campaign.EnsureNationMapIndex publishes a new dictionary on a roster
    // change. Preserve its first owner and iteration order even for shared
    // map codes. No guest, route or eligibility result is stored here.
    private sealed class Directory
    {
        internal readonly Host[] Entries;
        private readonly Nation[] _owners;
        private volatile SubjectList? _subjects;
        private sealed record SubjectList(long Version, Nation[] Members);
        internal readonly int[] Rows;
        internal readonly bool Valid;

        internal Directory(Dictionary<int, Nation> index, int nations)
        {
            Entries = new Host[index.Count];
            _owners = new Nation[index.Count];
            Rows = new int[nations];
            Array.Fill(Rows, -1);
            var i = 0;
            foreach (var (map, owner) in index)
            {
                if (owner is null || (uint)owner.Id >= (uint)nations || Rows[owner.Id] != -1) return;
                Entries[i] = new Host { Nation = owner.Id, Map = map };
                _owners[i] = owner;
                if (map > 0) Rows[owner.Id] = i;
                i++;
            }
            Valid = true;
        }

        // A campaign publishes an immutable roster. Only keep owners that can
        // depend on somebody, then check their overlord on each route query.
        internal Nation[] Subjects()
        {
            var version = Nation.SubjectMembership;
            var current = _subjects;
            if (current?.Version == version) return current.Members;
            var members = Array.FindAll(_owners, static owner => owner.IsSubject);
            _subjects = new SubjectList(version, members);
            return members;
        }
    }

    private static readonly ConditionalWeakTable<Dictionary<int, Nation>, Directory> Directories = new();

    // Capture the size only on a miss. A delegate allocation on every route
    // request would outweigh the savings for a small front.
    private static Directory Publish(Dictionary<int, Nation> index, int nations) =>
        Directories.GetValue(index, map => new Directory(map, nations));

    private static unsafe bool FillFrontPassage(Campaign c, int guest, Nation own, ISet<ushort> allowed,
        Scratch box, Dictionary<int, Nation> index, nint address, long pack)
    {
        const KernelId id = KernelId.FrontPassage;
        int n = c.Nations.Count;
        if (!Directories.TryGetValue(index, out var directory)) directory = Publish(index, n);
        if (!directory.Valid || directory.Rows.Length != n || directory.Entries.Length != index.Count)
            return false;

        // SubjectType and OverlordId are mutable even within one game hour.
        // Check the live owners, sending only the guest's family to Rust.
        foreach (var host in directory.Subjects())
            if (host.AnswersTo(guest)) box.Sides.Add(host.Id);
        if (own.IsSubject && own.OverlordId >= 0) box.Sides.Add(own.OverlordId);
        int home = index.TryGetValue(own.MapIndex, out var owner) ? owner.Id : -1;
        var sides = CollectionsMarshal.AsSpan(box.Sides);
        var grants = CollectionsMarshal.AsSpan(box.Grants);
        var call = (delegate* unmanaged[Cdecl]<int*, uint, int*, uint, int*, uint, int, int, byte*, int*, int>)address;
        KernelTelemetry.EndPack(id, pack);
        long start = KernelTelemetry.Begin();
        int found;
        int zero = 0;
        fixed (int* order = directory.Rows, s = sides, g = grants, rows = box.Rows)
        fixed (byte* flags = box.Flags)
            found = call(order, (uint)n, s != null ? s : &zero, (uint)sides.Length,
                g != null ? g : &zero, (uint)grants.Length, guest, home, flags, rows);

        return Apply(c, guest, own, allowed, box.Rows, directory.Entries, directory.Entries.Length,
            found, id, start, sides.Length + grants.Length + 1);
    }
}
