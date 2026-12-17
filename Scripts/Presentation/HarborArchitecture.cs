using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Presentation;

/// <summary>Visual periods follow the world's actual progression, including an early or late transition.</summary>
public enum HarborPeriod { Sail, Steam, Container }

public static class HarborArchitecture
{
    public static HarborPeriod Period(string era, int year) => era switch
    {
        "confessional" or "absolutism" or "revolutions" => HarborPeriod.Sail,
        "industrial" or "imperialism" or "total_war" or "cold_war" => HarborPeriod.Steam,
        "late_cold_war" or "globalisation" or "multipolar" => HarborPeriod.Container,
        _ => year < 1820 ? HarborPeriod.Sail : year < 1970 ? HarborPeriod.Steam : HarborPeriod.Container
    };

    // Untagged vehicles retain their original role in modern campaigns. Mods can opt into all periods.
    public static bool Matches(string period, HarborPeriod world) => period switch
    {
        "all" => true,
        "wagon" => world != HarborPeriod.Container,
        "sail" => world == HarborPeriod.Sail,
        "steam" => world == HarborPeriod.Steam,
        _ => world == HarborPeriod.Container
    };

    public static long MinimumPortPopulation(HarborPeriod period) => period switch
    {
        HarborPeriod.Sail => 8_000,
        HarborPeriod.Steam => 35_000,
        _ => CityMiniatureLayout.MinimumUrbanPopulation
    };

    public static Dictionary<HarborPeriod, CityMiniatureLayout.ObjMeshData> Load(Action<string> warn, bool detail = false)
    {
        var result = new Dictionary<HarborPeriod, CityMiniatureLayout.ObjMeshData>();
        foreach (var path in GameDataLoader.DataFiles("gfx", "models", detail ? "harbor_detail" : "harbors"))
        {
            try
            {
                using var doc = JsonDocument.Parse(StructuredData.ReadJson(path), GameDataLoader.ForgivingJson);
                var root = doc.RootElement;
                if (!Enum.TryParse<HarborPeriod>(root.GetProperty("period").GetString(), true, out var period) ||
                    !Enum.IsDefined(period)) throw new FormatException("unknown harbor period");
                if (root.TryGetProperty("enabled", out var enabled) && !enabled.GetBoolean()) result.Remove(period);
                else result[period] = Compile(root, detail);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException or OverflowException)
            {
                warn?.Invoke($"[dof] skipping harbor model {path}: {e.Message}");
            }
        }
        return result;
    }

    /// <summary>Local axes: X along shore, +Y inland, +Z up. Each block carries one cargo threshold.
    /// No Godot resources here. One contiguous triangle stream per period, shared by every harbor.</summary>
    public static CityMiniatureLayout.ObjMeshData Compile(JsonElement root, bool detail = false)
    {
        var positions = new List<float>();
        var normals = new List<float>();
        var colors = new List<float>();
        var palette = root.GetProperty("palette");
        var parts = root.GetProperty("parts");
        if (parts.GetArrayLength() < 1 || parts.GetArrayLength() > (detail ? 410 : 20))
            throw new FormatException("invalid part count");
        foreach (var part in parts.EnumerateArray())
        {
            var kind = part[0].GetString();
            var color = palette.GetProperty(part[1].GetString() ?? "");
            var rgb = Triple(color, 0);
            if (Vector3.Min(rgb, Vector3.Zero) != Vector3.Zero || Vector3.Max(rgb, Vector3.One) != Vector3.One)
                throw new FormatException("color outside 0..1");
            var from = Triple(part, 2);
            var extent = Triple(part, 5);
            var level = part.GetArrayLength() > 8 ? part[8].GetSingle() : 0f;
            if (!(level >= 0f && level <= 1f)) throw new FormatException("cargo level outside 0..1");
            Vector3 x, y, z, center;
            if (kind == "beam")
            {
                var width = part[9].GetSingle();
                if (width <= 0f || width > .25f || Vector3.DistanceSquared(from, extent) < .00001f)
                    throw new FormatException("invalid beam");
                center = (from + extent) / 2;
                z = (extent - from) / 2;
                var axis = Vector3.Normalize(z);
                x = Vector3.Normalize(Vector3.Cross(MathF.Abs(axis.X) < .95f ? Vector3.UnitX : Vector3.UnitY, axis)) * (width / 2);
                y = Vector3.Cross(axis, x);
            }
            else
            {
                if (kind is not ("box" or "roof" or "cylinder")) throw new FormatException("unknown part");
                if (extent.X <= 0 || extent.Y <= 0 || extent.Z <= 0) throw new FormatException("empty part");
                x = Vector3.UnitX * (extent.X / 2);
                y = Vector3.UnitY * (extent.Y / 2);
                z = Vector3.UnitZ * (extent.Z / 2);
                center = from + z;
            }
            var a = center - x - y - z;
            var b = center + x - y - z;
            var c = center + x + y - z;
            var d = center - x + y - z;
            if (kind == "cylinder")
            {
                const int segments = 12;
                Vector3 Rim(int i)
                {
                    float angle = i * MathF.Tau / segments;
                    return x * MathF.Cos(angle) + y * MathF.Sin(angle);
                }
                for (int i = 0; i < segments; ++i)
                {
                    var a0 = Rim(i);
                    var a1 = Rim((i + 1) % segments);
                    Quad(center + a0 - z, center + a1 - z, center + a1 + z, center + a0 + z);
                    Tri(center + z, center + z + a0, center + z + a1);
                    Tri(center - z, center - z + a1, center - z + a0);
                }
            }
            else if (kind == "roof")
            {
                var l = center - x + z;
                var r = center + x + z;
                Quad(a, b, r, l);
                Quad(d, l, r, c);
                Tri(a, l, d);
                Tri(b, c, r);
            }
            else
            {
                var up = z * 2;
                Quad(a + up, b + up, c + up, d + up);
                Quad(a, d, c, b);
                Quad(a, b, b + up, a + up);
                Quad(b, c, c + up, b + up);
                Quad(c, d, d + up, c + up);
                Quad(d, a, a + up, d + up);
            }

            void Quad(Vector3 p, Vector3 q, Vector3 r, Vector3 s) { Tri(p,q,r); Tri(p,r,s); }
            void Tri(Vector3 p, Vector3 q, Vector3 r)
            {
                var n = Vector3.Normalize(Vector3.Cross(q - p, r - p));
                if (!float.IsFinite(n.LengthSquared())) throw new FormatException("degenerate face");
                Vertex(p, n); Vertex(r, n); Vertex(q, n); // clockwise in Godot
            }
            void Vertex(Vector3 v, Vector3 normal)
            {
                if (!(Math.Abs(v.X) <= .8f && Math.Abs(v.Y) <= .95f && v.Z >= -.02f && v.Z <= 1f))
                    throw new FormatException("part outside miniature");
                positions.Add(v.X); positions.Add(v.Y); positions.Add(v.Z);
                normals.Add(normal.X); normals.Add(normal.Y); normals.Add(normal.Z);
                colors.Add(rgb.X); colors.Add(rgb.Y); colors.Add(rgb.Z); colors.Add(level);
            }
        }
        if (positions.Count > (detail ? 5000 : 200) * 9) throw new FormatException("triangle budget exceeded");
        return new("harbor", positions.ToArray(), normals.ToArray(), colors.ToArray(), positions.Count / 9,
            true, false, false);
    }

    private static Vector3 Triple(JsonElement values, int first) =>
        new(values[first].GetSingle(), values[first+1].GetSingle(), values[first+2].GetSingle());
}
