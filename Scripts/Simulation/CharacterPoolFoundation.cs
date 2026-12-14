using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    /// <summary>
    /// Zero-GC contiguous 32-byte character record pool with 6 role slots per nation.
    /// Empty by default so untouched 2024 saves and fingerprints stay bit-identical.
    /// </summary>
    public readonly CharacterPool Characters = new();
}

/// <summary>Six fixed national leadership/cabinet role slots indexed per nation inside <see cref="CharacterPool"/>.</summary>
public enum CharacterRole : byte
{
    HeadOfState = 0,
    HeadOfGovernment = 1,
    Commander = 2,
    Admiral = 3,
    Spymaster = 4,
    Envoy = 5,
    SlotCount = 6,
    None = 255
}

/// <summary>
/// Strictly 32-byte value-type character record packed for cache locality (two records per 64-byte cache line)
/// and zero GC pressure in large multi-era campaigns.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct CharacterRecord
{
    public const byte FlagAlive = 1 << 0;
    public const byte FlagAssigned = 1 << 1;

    public int CharacterId;       // 4B
    public int NationId;          // 4B
    public int AppointedDay;      // 4B
    public float Experience;      // 4B
    public short PopularityBps;   // 2B (-10000..10000 basis points)
    public ushort PortraitSeed;   // 2B
    public ushort CultureId;      // 2B
    public ushort BirthYear;      // 2B
    public ushort DynastyId;      // 2B
    public ushort AffinityMask;   // 2B
    public CharacterRole Role;    // 1B
    public byte TraitId;          // 1B
    public byte SkillLevel;       // 1B
    public byte Flags;            // 1B
}

public sealed class CharacterRecordSaveDto
{
    public int CharacterId { get; set; }
    public int NationId { get; set; }
    public int AppointedDay { get; set; }
    public float Experience { get; set; }
    public short PopularityBps { get; set; }
    public ushort PortraitSeed { get; set; }
    public ushort CultureId { get; set; }
    public ushort BirthYear { get; set; }
    public ushort DynastyId { get; set; }
    public ushort AffinityMask { get; set; }
    public CharacterRole Role { get; set; }
    public byte TraitId { get; set; }
    public byte SkillLevel { get; set; }
    public byte Flags { get; set; }
    public string Name { get; set; } = "";
}

public sealed class CharacterPoolSaveData
{
    public int NextId { get; set; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CharacterRecordSaveDto> Records { get; set; }
}

/// <summary>
/// Contiguous zero-GC record pool with O(1) 6-role-per-nation lookup.
/// Allocates no arrays when empty.
/// </summary>
public sealed class CharacterPool
{
    public const int RolesPerNation = (int)CharacterRole.SlotCount;

    private CharacterRecord[] _records = Array.Empty<CharacterRecord>();
    private string[] _names = Array.Empty<string>();
    private int[] _nationRoleSlots = Array.Empty<int>();
    private int _nationCapacity;
    private int _count;
    private int _nextId = 1;

    public int Count => _count;
    public ReadOnlySpan<CharacterRecord> Records => _records.AsSpan(0, _count);

    public string GetName(int index) =>
        (uint)index < (uint)_count ? (_names[index] ?? "") : "";

    public int Allocate(
        string name,
        int nationId,
        ushort birthYear,
        ushort portraitSeed,
        ushort cultureId = 0,
        ushort dynastyId = 0,
        byte traitId = 0,
        byte skillLevel = 1,
        short popularityBps = 5000,
        float experience = 0f,
        ushort affinityMask = 0,
        CharacterRole role = CharacterRole.None,
        int appointedDay = 0)
    {
        if (_count == _records.Length)
        {
            var nextCap = _records.Length == 0 ? 64 : _records.Length * 2;
            Array.Resize(ref _records, nextCap);
            Array.Resize(ref _names, nextCap);
        }

        var idx = _count++;
        var assigned = role != CharacterRole.None && (byte)role < RolesPerNation && nationId >= 0;
        _records[idx] = new CharacterRecord
        {
            CharacterId = _nextId++,
            NationId = nationId,
            AppointedDay = appointedDay,
            Experience = experience,
            PopularityBps = popularityBps,
            PortraitSeed = portraitSeed,
            CultureId = cultureId,
            BirthYear = birthYear,
            DynastyId = dynastyId,
            AffinityMask = affinityMask,
            Role = role,
            TraitId = traitId,
            SkillLevel = skillLevel,
            Flags = (byte)(CharacterRecord.FlagAlive | (assigned ? CharacterRecord.FlagAssigned : 0)),
        };
        _names[idx] = name ?? "";

        if (assigned) SetRoleSlot(nationId, role, idx);
        return idx;
    }

    public bool AssignRole(int nationId, CharacterRole role, int recordIndex, int day)
    {
        if (nationId < 0 || (byte)role >= RolesPerNation || (uint)recordIndex >= (uint)_count)
            return false;

        var prevSlotIdx = GetRoleRecordIndex(nationId, role);
        if (prevSlotIdx >= 0 && prevSlotIdx != recordIndex)
        {
            ref var prevRec = ref _records[prevSlotIdx];
            if (prevRec.NationId == nationId && prevRec.Role == role)
            {
                prevRec.Role = CharacterRole.None;
                prevRec.Flags = (byte)(prevRec.Flags & ~CharacterRecord.FlagAssigned);
            }
        }

        ref var rec = ref _records[recordIndex];
        if ((byte)rec.Role < RolesPerNation && rec.NationId >= 0 && (rec.NationId != nationId || rec.Role != role))
            SetRoleSlot(rec.NationId, rec.Role, -1);

        rec.NationId = nationId;
        rec.Role = role;
        rec.AppointedDay = day;
        rec.Flags |= (byte)(CharacterRecord.FlagAlive | CharacterRecord.FlagAssigned);
        SetRoleSlot(nationId, role, recordIndex);
        return true;
    }

    public bool TryGetRoleHolder(int nationId, CharacterRole role, out CharacterRecord record, out string name)
    {
        var idx = GetRoleRecordIndex(nationId, role);
        if ((uint)idx < (uint)_count)
        {
            record = _records[idx];
            if ((record.Flags & CharacterRecord.FlagAlive) != 0)
            {
                name = _names[idx] ?? "";
                return true;
            }
        }
        record = default;
        name = "";
        return false;
    }

    public void GetNationRoleIndices(int nationId, Span<int> outSixSlots)
    {
        if (outSixSlots.Length < RolesPerNation)
            throw new ArgumentException("outSixSlots must have length >= 6", nameof(outSixSlots));
        if ((uint)nationId >= (uint)_nationCapacity)
        {
            outSixSlots[..RolesPerNation].Fill(-1);
            return;
        }
        _nationRoleSlots.AsSpan(nationId * RolesPerNation, RolesPerNation).CopyTo(outSixSlots);
    }

    public void Clear()
    {
        if (_count > 0)
        {
            Array.Clear(_names, 0, _count);
            Array.Clear(_records, 0, _count);
            _count = 0;
        }
        if (_nationCapacity > 0)
            Array.Fill(_nationRoleSlots, -1, 0, _nationCapacity * RolesPerNation);
        _nextId = 1;
    }

    private int GetRoleRecordIndex(int nationId, CharacterRole role)
    {
        if ((uint)nationId >= (uint)_nationCapacity || (byte)role >= RolesPerNation) return -1;
        return _nationRoleSlots[nationId * RolesPerNation + (byte)role];
    }

    private void SetRoleSlot(int nationId, CharacterRole role, int recordIndex)
    {
        if (nationId < 0 || nationId > 65535 || (byte)role >= RolesPerNation) return;
        EnsureNationCapacity(nationId + 1);
        _nationRoleSlots[nationId * RolesPerNation + (byte)role] = recordIndex;
    }

    private void EnsureNationCapacity(int needed)
    {
        if (needed <= _nationCapacity) return;
        var next = Math.Max(needed, _nationCapacity == 0 ? 64 : _nationCapacity * 2);
        var prevLen = _nationCapacity * RolesPerNation;
        var nextLen = next * RolesPerNation;
        Array.Resize(ref _nationRoleSlots, nextLen);
        Array.Fill(_nationRoleSlots, -1, prevLen, nextLen - prevLen);
        _nationCapacity = next;
    }

    public CharacterPoolSaveData ExportForSave()
    {
        if (_count == 0) return null;
        var list = new List<CharacterRecordSaveDto>(_count);
        for (var i = 0; i < _count; i++)
        {
            ref readonly var r = ref _records[i];
            list.Add(new CharacterRecordSaveDto
            {
                CharacterId = r.CharacterId,
                NationId = r.NationId,
                AppointedDay = r.AppointedDay,
                Experience = r.Experience,
                PopularityBps = r.PopularityBps,
                PortraitSeed = r.PortraitSeed,
                CultureId = r.CultureId,
                BirthYear = r.BirthYear,
                DynastyId = r.DynastyId,
                AffinityMask = r.AffinityMask,
                Role = r.Role,
                TraitId = r.TraitId,
                SkillLevel = r.SkillLevel,
                Flags = r.Flags,
                Name = _names[i] ?? "",
            });
        }
        return new CharacterPoolSaveData { NextId = _nextId, Records = list };
    }

    public void RestoreFromSave(CharacterPoolSaveData data)
    {
        Clear();
        if (data?.Records is null || data.Records.Count == 0) return;
        var src = data.Records;
        _records = new CharacterRecord[Math.Max(src.Count, 64)];
        _names = new string[_records.Length];
        _nextId = Math.Max(1, data.NextId);
        for (var i = 0; i < src.Count; i++)
        {
            var d = src[i];
            if (d is null) continue;
            var idx = _count++;
            var rec = new CharacterRecord
            {
                CharacterId = d.CharacterId,
                NationId = d.NationId,
                AppointedDay = d.AppointedDay,
                Experience = d.Experience,
                PopularityBps = d.PopularityBps,
                PortraitSeed = d.PortraitSeed,
                CultureId = d.CultureId,
                BirthYear = d.BirthYear,
                DynastyId = d.DynastyId,
                AffinityMask = d.AffinityMask,
                Role = d.Role,
                TraitId = d.TraitId,
                SkillLevel = d.SkillLevel,
                Flags = d.Flags,
            };
            _records[idx] = rec;
            _names[idx] = d.Name ?? "";
            if ((rec.Flags & CharacterRecord.FlagAssigned) != 0 &&
                rec.NationId >= 0 && (byte)rec.Role < RolesPerNation)
            {
                SetRoleSlot(rec.NationId, rec.Role, idx);
            }
            if (d.CharacterId >= _nextId) _nextId = d.CharacterId + 1;
        }
    }

    public void WriteFingerprint(ref ulong hash)
    {
        if (_count == 0) return;
        MixInt(ref hash, "char_pool".Length);
        MixInt(ref hash, _count);
        MixInt(ref hash, _nextId);
        for (var i = 0; i < _count; i++)
        {
            ref readonly var r = ref _records[i];
            MixInt(ref hash, r.CharacterId);
            MixInt(ref hash, r.NationId);
            MixInt(ref hash, r.AppointedDay);
            MixInt(ref hash, BitConverter.SingleToInt32Bits(r.Experience));
            MixInt(ref hash, r.PopularityBps);
            MixInt(ref hash, r.PortraitSeed);
            MixInt(ref hash, r.CultureId);
            MixInt(ref hash, r.BirthYear);
            MixInt(ref hash, r.DynastyId);
            MixInt(ref hash, r.AffinityMask);
            MixInt(ref hash, (byte)r.Role);
            MixInt(ref hash, r.TraitId);
            MixInt(ref hash, r.SkillLevel);
            MixInt(ref hash, r.Flags);
            var nm = _names[i] ?? "";
            MixInt(ref hash, nm.Length);
            for (var c = 0; c < nm.Length; c++) MixInt(ref hash, nm[c]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MixInt(ref ulong h, int v)
    {
        h ^= unchecked((ulong)(uint)v);
        h *= 1099511628211UL;
    }
}
