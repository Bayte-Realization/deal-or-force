using System;
using DealOrForce.Simulation;

static class CharacterPoolRoleTests
{
    [TestSuite("--character-pool-roles-only", Order = 2712, IncludeInDefaultRun = true,
        Description = "A national office has one living holder after allocation, transfer and legacy import.")]
    public static void Run()
    {
        var pool = new CharacterPool();
        var first = pool.Allocate("A", 0, 1960, 11, role: CharacterRole.Envoy);
        var second = pool.Allocate("B", 0, 1961, 12, role: CharacterRole.Envoy, appointedDay: 19);
        var third = pool.Allocate("C", 2, 1962, 13, role: CharacterRole.Commander);
        bool Free(int i) => pool.Records[i].Role == CharacterRole.None &&
            (pool.Records[i].Flags & CharacterRecord.FlagAssigned) == 0;
        bool Holds(int n, CharacterRole role, int i) =>
            pool.TryGetRoleHolder(n, role, out var r, out var name) &&
            r.CharacterId == pool.Records[i].CharacterId && name == pool.GetName(i);
        if (!Free(first) || !Holds(0, CharacterRole.Envoy, second))
            throw new Exception("Allocating a replacement did not remove the previous appointment.");

        var legacy = pool.ExportForSave();
        legacy.Records[first].Role = CharacterRole.Envoy;
        legacy.Records[first].Flags |= CharacterRecord.FlagAssigned;
        pool.RestoreFromSave(legacy);
        if (!Free(first) || !Holds(0, CharacterRole.Envoy, second) || pool.Records[second].AppointedDay != 19)
            throw new Exception("The last live holder stored in the save must win a duplicate slot.");
        if (!pool.AssignRole(2, CharacterRole.Commander, first, 20) || !Free(third) ||
            !Holds(0, CharacterRole.Envoy, second) || !Holds(2, CharacterRole.Commander, first))
            throw new Exception("Reappointing the displaced record removed someone else's office.");
        if (!pool.AssignRole(0, CharacterRole.Envoy, first, 21) || !Free(second) ||
            pool.TryGetRoleHolder(2, CharacterRole.Commander, out _, out _) || !Holds(0, CharacterRole.Envoy, first))
            throw new Exception("Transfer between countries left a stale slot.");
        if (pool.AssignRole(65536, CharacterRole.Envoy, first, 22) || !Holds(0, CharacterRole.Envoy, first))
            throw new Exception("An invalid transfer displaced a valid appointee.");
        ulong before = 1, after = 1;
        pool.WriteFingerprint(ref before);
        pool.RestoreFromSave(pool.ExportForSave());
        pool.WriteFingerprint(ref after);
        if (before != after || !Holds(0, CharacterRole.Envoy, first))
            throw new Exception("A clean registry did not round-trip.");
        legacy.Records[second].Flags = CharacterRecord.FlagAssigned;
        pool.RestoreFromSave(legacy);
        if (!Holds(0, CharacterRole.Envoy, first) || !Free(second) || pool.AssignRole(0, CharacterRole.Envoy, second, 30))
            throw new Exception("An inactive record took over a living holder's slot.");
        pool.RestoreFromSave(null);
        if (pool.Count != 0 || pool.ExportForSave() is not null || pool.TryGetRoleHolder(0, CharacterRole.Envoy, out _, out _))
            throw new Exception("A save without characters acquired a registry.");
        Console.WriteLine("PASS character roles: occupied slots, transfers, legacy duplicates, null saves, stable fingerprint.");
    }
}
