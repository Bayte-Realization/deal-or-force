// HeapStat <trace.nettrace> [top types] [large object bytes]: the managed heap by type, and every large object with
// who points at it, from the heap-walk events of one induced collection. No tool to install beyond dotnet-trace:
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
var holder =new Dictionary<ulong, int>();
var big = new HashSet<ulong>(all.Where(n => n.Size >= limit).Select(n => n.Address));
var wanted = new HashSet<ulong>(big);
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
