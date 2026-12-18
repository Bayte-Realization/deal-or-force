using DealOrForce.Presentation;
using DealOrForce.Simulation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

internal static class CityDistrictTests
{
    [TestSuite("--city-districts-only", Order = 3479, IncludeInDefaultRun = false,
        Description = "Dated town and capital meshes, compact triangle budgets and malformed models.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var warnings = new List<string>();
        var loaded = CityDistricts.Load(true, warnings.Add);
        var small = CityDistricts.Load(false, warnings.Add);
        Check(warnings.Count == 0, "valid files " + string.Join(", ", warnings));
        Check(loaded.Count == 12 && small.Count == 6, "six separate models with a near mesh for each");
        var seen = new HashSet<string>();
        foreach (var (key, mesh) in loaded)
        {
            Check(mesh.Positions.Length == mesh.TriangleCount * 9 &&
                mesh.Normals.Length == mesh.Positions.Length && mesh.ColorsRgba.Length == mesh.TriangleCount * 12 &&
                mesh.Normals.All(float.IsFinite) && mesh.ColorsRgba.All(x => x >= 0f && x <= 1f),
                $"{mesh.Name}: valid triangle stream ({mesh.TriangleCount})");
            Check(seen.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(mesh.Positions.AsSpan())))), "distinct geometry");
            if (key.Detail)
                Check(!small.ContainsKey(key) && mesh.TriangleCount > small[key with {Detail = false}].TriangleCount,
                    "detail is optional and contains additional geometry");
            else
                Check(small[key].Positions.SequenceEqual(mesh.Positions), "repeatable distant silhouette");
        }
        foreach (var triangle in new[] { "[0,1,1,0]", "[0,1,2,7]", "[0,1,2,0]", "[0,1,22,0]" })
        {
            using var doc = JsonDocument.Parse("{\"palette\":[\"#ff0000\"],\"mesh\":{\"points\":[[0,0,0],[0.2,0,0],[0,0.2,0]],\"faces\":[" + triangle + "]}}");
            bool accepted = false;
            try
            {
                var m = CityDistricts.Compile(doc.RootElement, new CityDistricts.Key(HarborPeriod.Sail, CityMiniatureKind.CityCluster, false));
                accepted = m.Normals[2] == 1f && m.Positions[4] > 0;
            }
            catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException) { }
            Check(accepted == (triangle == "[0,1,2,0]"), "triangle validation and winding " + triangle);
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("District: " + label);
        Console.WriteLine("PASS district " + label);
    }
}
