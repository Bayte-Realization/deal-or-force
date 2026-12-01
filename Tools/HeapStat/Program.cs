// HeapStat <trace.nettrace> [top types] [large object bytes] [root type] [table.tsv] [type]: the managed heap by type, and every
// large object with who points at it, from the heap-walk events of one induced collection. With a root type
// (DealOrForce.Simulation.Campaign) also what is reached through each thing it holds; with a table, the same
// numbers as tab-separated bytes, so that two walks can be subtracted. With a type, who points at every object of it
// ("-" leaves the root type or the table out), and the shortest way from every object of it back to a root;
// 0x and an address instead of a type ask about one object. No tool to install beyond dotnet-trace:
//
//   dotnet-trace collect -p <PID> --providers Microsoft-Windows-DotNETRuntime:0x1980001:5 --duration 00:00:15 -o heap.nettrace
//   dotnet run --project Tools/HeapStat -c Release -- heap.nettrace 40 1000000
//
// The provider's keywords ask the runtime for one full collection and a walk of what survived it. Megabytes are
// 1,000 kB, as in docs/PHONE_MEMORY_2026_12_RU.md.
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
var top = args.Length > 1 ? int.Parse(args[1]) : 60;
var names = new Dictionary<ulong, string>();
var parameters = new Dictionary<ulong, ulong[]>();
var held = new Dictionary<ulong, (long Count, long Bytes)>();
int first = -1; var done = false; long nodes = 0, collections = 0;

using var source = new EventPipeEventSource(args[0]);
source.Clr.TypeBulkType += data =>
{
    for (var i = 0; i < data.Count; i++)
    {
        var type = data.Values(i);
        var name = type.TypeName ?? "";
        if ((type.Flags & TypeFlags.Array) != 0 && !name.EndsWith("]")) name += "[]";
        names[type.TypeID] = name;
        if (type.TypeParameterCount > 0 && (type.Flags & TypeFlags.Array) == 0)
        {
            var list = new ulong[type.TypeParameterCount];
            for (var p = 0; p < list.Length; p++) list[p] = type.TypeParameterID(p);
            parameters[type.TypeID] = list;
        }
    }
};
source.Clr.GCStart += data => { collections++; if (first < 0 && data.Depth == 2) first = data.Count; };
source.Clr.GCStop += data => { if (first >= 0 && data.Count == first) done = true; };
var all = new List<(ulong Address, ulong Type, long Size, int Edges)>();
var edges = new List<ulong>();
var statics = new Dictionary<ulong, string>();
source.Clr.GCBulkNode += data =>
{
    if (done) return;
    for (var i = 0; i < data.Count; i++)
    {
        var node = data.Values(i);
        held.TryGetValue(node.TypeID, out var sum);
        held[node.TypeID] = (sum.Count + 1, sum.Bytes + (long)node.Size);
        all.Add((node.Address, node.TypeID, (long)node.Size, (int)node.EdgeCount));
        nodes++;
    }
};
source.Clr.GCBulkEdge += data => { if (done) return; for (var i = 0; i < data.Count; i++) edges.Add(data.Values(i).Target); };
source.Clr.GCBulkRootStaticVar += data =>
{
    if (done) return;
    for (var i = 0; i < data.Count; i++) { var root = data.Values(i); statics[root.ObjectID] = root.TypeID + "|" + root.FieldName; }
};
var rootEdges = new Dictionary<ulong, string>();
source.Clr.GCBulkRootEdge += data =>
{
    if (done) return;
    for (var i = 0; i < data.Count; i++) { var root = data.Values(i); rootEdges.TryAdd(root.RootedNodeAddress, root.GCRootKind.ToString()); }
};
var weakEdges = new List<(ulong Key, ulong Value)>();
source.Clr.GCBulkRootConditionalWeakTableElementEdge += data =>
{
    if (done) return;
    for (var i = 0; i < data.Count; i++) { var edge = data.Values(i); weakEdges.Add((edge.GCKeyNodeID, edge.GCValueNodeID)); }
};
source.Process();

string Name(ulong id, int depth = 0)
{
    if (!names.TryGetValue(id, out var name)) return "?";
    if (depth < 3 && parameters.TryGetValue(id, out var list))
    {
        var array = name.EndsWith("[]");
        var bare = array ? name[..^2] : name;
        name = bare + "<" + string.Join(",", list.Select(p => Short(Name(p, depth + 1)))) + ">" + (array ? "[]" : "");
    }
    return name;
}
static string Short(string name) { var at = name.LastIndexOf('.', name.IndexOf('<') is var lt and >= 0 ? lt : name.Length - 1); return at >= 0 ? name[(at + 1)..] : name; }
static string Group(string name)
{
    var bare = name.TrimEnd(']', '[');
    if (bare.StartsWith("DealOrForce.Simulation")) return "DealOrForce.Simulation.*";
    if (bare.StartsWith("DealOrForce")) return "DealOrForce.* (other)";
    if (bare.StartsWith("Godot")) return "Godot.*";
    if (bare.StartsWith("System.String")) return "System.String";
    if (bare.StartsWith("System.Reflection") || bare.StartsWith("System.RuntimeType") || bare.StartsWith("System.RuntimeMethod") ||
        bare.StartsWith("System.Signature") || bare.StartsWith("System.Text.Json") || bare.StartsWith("System.Linq.Expressions"))
        return "reflection, generated methods, JSON metadata";
    // A dictionary's table is named by its nested type alone: Entry[K,V][], Node[K,V], Bucket[].
    if (bare.StartsWith("System.Collections") || bare.StartsWith("Entry[") || bare.StartsWith("Node[") || bare.StartsWith("VolatileNode[") ||
        bare.StartsWith("Tables[") || bare.StartsWith("Slot[") || bare.StartsWith("Bucket"))
        return "collections and their tables";
    if (bare.StartsWith("System.")) return name.EndsWith("]") ? "System.* arrays" : "System.* (other)";
    return bare.Split('[', '<', '`')[0].Contains('.') ? "other namespaces" : "classes without a namespace (the game's scenes and screens)";
}

// Large objects are a group of their own: by type alone, four rasters hide inside "arrays" beside 60,000 small ones.
var limit = args.Length > 2 ? long.Parse(args[2]) : 1_000_000;
var total = held.Values.Sum(v => v.Bytes);
Console.WriteLine($"collections seen {collections}, objects {nodes:N0}, bytes {total:N0} ({total / 1024000.0:0.0} MB of 1,000 kB), types {held.Count}");
Console.WriteLine("-- by group");
foreach (var group in all.GroupBy(node => node.Size >= limit ? $"objects of {limit:N0} bytes and more" : Group(Name(node.Type)))
             .Select(g => (g.Key, Count: g.LongCount(), Bytes: g.Sum(n => n.Size))).OrderByDescending(g => g.Bytes))
    Console.WriteLine($"{group.Bytes / 1024000.0,8:0.0} MB {group.Count,10:N0}  {group.Key}");
Console.WriteLine("-- by type");
foreach (var pair in held.OrderByDescending(pair => pair.Value.Bytes).Take(top))
    Console.WriteLine($"{pair.Value.Bytes / 1024000.0,8:0.0} MB {pair.Value.Count,10:N0}  {Name(pair.Key)}");


// Every large object with the chain of who points at it: the edges of a node follow in the order the nodes came.
var holder = new Dictionary<ulong, int>();
var big = new HashSet<ulong>(all.Where(n => n.Size >= limit).Select(n => n.Address));
var asked = new HashSet<ulong>(args.Length > 5 ? all.Where(n => args[5].StartsWith("0x") ? n.Address == Convert.ToUInt64(args[5], 16) : Name(n.Type) == args[5]).Select(n => n.Address) : Array.Empty<ulong>());
var wanted = new HashSet<ulong>(big.Concat(asked));
for (var pass = 0; pass < 4; pass++)
{
    var at = 0;
    var found = new List<ulong>();
    for (var index = 0; index < all.Count; index++)
    {
        var node = all[index];
        for (var e = 0; e < node.Edges && at < edges.Count; e++, at++)
            if (wanted.Contains(edges[at]) && !holder.ContainsKey(edges[at]) && edges[at] != node.Address) { holder[edges[at]] = index; found.Add(node.Address); }
    }
    wanted = new HashSet<ulong>(found.Where(address => !holder.ContainsKey(address)));
    if (wanted.Count == 0) break;
}
string Chain(ulong address)
{
    var parts = new List<string>();
    for (var depth = 0; depth < 4; depth++)
    {
        if (statics.TryGetValue(address, out var root)) { var cut = root.Split('|'); parts.Add("static field " + cut[1]); break; }
        if (!holder.TryGetValue(address, out var index)) break;
        parts.Add(Short(Name(all[index].Type)));
        address = all[index].Address;
    }
    return parts.Count == 0 ? "(root or stack)" : string.Join(" <- ", parts);
}
Console.WriteLine($"-- objects of {limit:N0} bytes and more: {big.Count}, {all.Where(n => big.Contains(n.Address)).Sum(n => n.Size) / 1024000.0:0.0} MB; edges {edges.Count:N0}");
foreach (var group in all.Where(n => big.Contains(n.Address)).GroupBy(n => (Type: Name(n.Type), Chain: Chain(n.Address)))
             .Select(g => (g.Key, Count: g.Count(), Bytes: g.Sum(n => n.Size), Each: g.Max(n => n.Size))).OrderByDescending(g => g.Bytes).Take(60))
    Console.WriteLine($"{group.Bytes / 1024000.0,7:0.0} MB x{group.Count,-3} max {group.Each / 1024000.0,5:0.0}  {Short(group.Key.Type)}  <- {group.Key.Chain}");
if (asked.Count > 0)
{
    // Shortest way from each back to a static field or a root (stack, handle), through every pointer there is.
    var place = new Dictionary<ulong, int>(all.Count);
    for (var i = 0; i < all.Count; i++) place[all[i].Address] = i;
    var count = new int[all.Count + 1];
    for (var e = 0; e < edges.Count; e++) if (place.TryGetValue(edges[e], out var to)) count[to + 1]++;
    for (var i = 0; i < all.Count; i++) count[i + 1] += count[i];
    var from = new int[count[all.Count]];
    var fill = (int[])count.Clone();
    for (int i = 0, e = 0; i < all.Count; i++)
        for (var k = 0; k < all[i].Edges && e < edges.Count; k++, e++)
            if (place.TryGetValue(edges[e], out var to)) from[fill[to]++] = i;
    // A ConditionalWeakTable holds its value for as long as its key lives: an edge the object graph does not show.
    var dependent = new Dictionary<int, List<int>>();
    foreach (var (key, value) in weakEdges)
        if (place.TryGetValue(key, out var keyAt) && place.TryGetValue(value, out var valueAt)) { if (!dependent.TryGetValue(valueAt, out var keys)) dependent[valueAt] = keys = new List<int>(); keys.Add(keyAt); }
    Console.WriteLine($"-- shortest way to a root for every {args[5]}");
    foreach (var address in asked)
    {
        var came = new Dictionary<int, int> { [place[address]] = -1 };
        var open = new Queue<int>(); open.Enqueue(place[address]);
        var end = -1;
        while (open.Count > 0)
        {
            var at = open.Dequeue();
            if ((statics.ContainsKey(all[at].Address) || rootEdges.ContainsKey(all[at].Address))) { end = at; break; }
            for (var k = count[at]; k < count[at + 1]; k++) if (came.TryAdd(from[k], at)) open.Enqueue(from[k]);
            if (dependent.TryGetValue(at, out var keysOf)) foreach (var keyAt in keysOf) if (came.TryAdd(keyAt, at)) open.Enqueue(keyAt);
        }
        var path = new List<string>();
        for (var at = end; at >= 0; at = came[at]) path.Add(Short(Name(all[at].Type)));
        var root = end < 0 ? "(no root found)" : statics.TryGetValue(all[end].Address, out var field) ? "static " + field.Split('|')[1] : rootEdges[all[end].Address];
        Console.WriteLine($"  {address:x}: {root} -> {string.Join(" -> ", path.Take(14))}");
    }
    // What would go if none of them existed: everything the roots reach only through them.
    var begin = new int[all.Count + 1];
    for (var i = 0; i < all.Count; i++) begin[i + 1] = begin[i] + all[i].Edges;
    var ephemerons = new Dictionary<int, List<int>>();
    foreach (var (key, value) in weakEdges)
        if (place.TryGetValue(key, out var keyAt) && place.TryGetValue(value, out var valueAt)) { if (!ephemerons.TryGetValue(keyAt, out var values)) ephemerons[keyAt] = values = new List<int>(); values.Add(valueAt); }
    var seen = new bool[all.Count];
    var walk = new Queue<int>();
    void Reach(int at) { if (!seen[at] && !asked.Contains(all[at].Address)) { seen[at] = true; walk.Enqueue(at); } }
    foreach (var address in statics.Keys.Concat(rootEdges.Keys)) if (place.TryGetValue(address, out var at)) Reach(at);
    while (walk.Count > 0)
    {
        var at = walk.Dequeue();
        for (var e = begin[at]; e < begin[at + 1] && e < edges.Count; e++) if (place.TryGetValue(edges[e], out var to)) Reach(to);
        if (ephemerons.TryGetValue(at, out var values)) foreach (var to in values) Reach(to);
    }
    long lostBytes = 0, lostCount = 0; var lostByType = new Dictionary<ulong, (long Count, long Bytes)>();
    for (var i = 0; i < all.Count; i++)
        if (!seen[i]) { lostBytes += all[i].Size; lostCount++; lostByType.TryGetValue(all[i].Type, out var sum); lostByType[all[i].Type] = (sum.Count + 1, sum.Bytes + all[i].Size); }
    Console.WriteLine($"-- reached only through {args[5]} ({asked.Count} objects), or reached by nothing the trace names: {lostBytes / 1024000.0:0.0} MB in {lostCount:N0} objects");
    foreach (var pair in lostByType.OrderByDescending(pair => pair.Value.Bytes).Take(8)) Console.WriteLine($"{pair.Value.Bytes / 1024000.0,8:0.0} MB {pair.Value.Count,10:N0}  {Name(pair.Key)}");
    Console.WriteLine($"-- who points at {args[5]}");
    foreach (var group in all.Where(n => asked.Contains(n.Address)).GroupBy(n => Chain(n.Address))
                 .Select(g => (g.Key, Count: g.LongCount(), Bytes: g.Sum(n => n.Size))).OrderByDescending(g => g.Bytes).Take(12))
        Console.WriteLine($"{group.Bytes / 1024000.0,8:0.0} MB {group.Count,10:N0}  <- {group.Key}");
}

// What each thing the root holds leads to. An object counts once, under the branch that reaches it by the fewest steps:
// shared objects (a nation is reached from everywhere) go to the nearest branch, so read it as "where", not "whose fault".
var table = args.Length > 4 && args[4] != "-" ? new List<string>() : null;
foreach (var pair in held) table?.Add($"type	{Name(pair.Key)}	{pair.Value.Count}	{pair.Value.Bytes}");
if (args.Length > 3 && args[3].Length > 1)
{
    var indexOf = new Dictionary<ulong, int>(all.Count);
    for (var i = 0; i < all.Count; i++) indexOf[all[i].Address] = i;
    var start = new int[all.Count + 1];
    for (var i = 0; i < all.Count; i++) start[i + 1] = start[i] + all[i].Edges;
    var branch = new int[all.Count];
    Array.Fill(branch, -1);
    var labels = new List<string>();
    var labelOf = new Dictionary<string, int>();
    int Label(string text) { if (!labelOf.TryGetValue(text, out var at)) { labelOf[text] = at = labels.Count; labels.Add(text); } return at; }
    var queue = new Queue<int>();
    var roots = Enumerable.Range(0, all.Count).Where(i => Name(all[i].Type) == args[3]).ToList();
    foreach (var root in roots) branch[root] = Label("(the root itself)");
    foreach (var root in roots)
        for (var e = start[root]; e < start[root + 1] && e < edges.Count; e++)
            if (indexOf.TryGetValue(edges[e], out var child) && branch[child] < 0) { branch[child] = Label(Name(all[child].Type)); queue.Enqueue(child); }
    void Spread()
    {
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            for (var e = start[at]; e < start[at + 1] && e < edges.Count; e++)
                if (indexOf.TryGetValue(edges[e], out var child) && branch[child] < 0) { branch[child] = branch[at]; queue.Enqueue(child); }
        }
    }
    Spread();
    // What the root does not lead to hangs on static fields (catalogues, caches): the same walk from those.
    foreach (var root in statics)
        if (indexOf.TryGetValue(root.Key, out var at) && branch[at] < 0)
        {
            var field = root.Value.Split('|')[1];
            branch[at] = Label("static " + field + " : " + Short(Name(all[at].Type)));
            queue.Enqueue(at);
        }
    Spread();
    Console.WriteLine($"-- reached from {args[3]} ({roots.Count})");
    foreach (var group in Enumerable.Range(0, all.Count).GroupBy(i => branch[i] < 0 ? "(not reached)" : labels[branch[i]])
                 .Select(g => (g.Key, Count: g.LongCount(), Bytes: g.Sum(i => all[i].Size))).OrderByDescending(g => g.Bytes))
    {
        table?.Add($"branch	{group.Key}	{group.Count}	{group.Bytes}");
        if (group.Bytes >= 200_000) Console.WriteLine($"{group.Bytes / 1024000.0,8:0.0} MB {group.Count,10:N0}  {group.Key}");
    }
    // Inside a branch, by type: what a branch that grew is made of.
    foreach (var group in Enumerable.Range(0, all.Count).GroupBy(i => ((branch[i] < 0 ? "(not reached)" : labels[branch[i]]), all[i].Type)))
        table?.Add($"inside	{group.Key.Item1} :: {Name(group.Key.Type)}	{group.LongCount()}	{group.Sum(i => all[i].Size)}");
}
if (table != null) System.IO.File.WriteAllLines(args[4], table);
