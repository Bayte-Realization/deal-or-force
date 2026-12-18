using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using DealOrForce.Simulation;
using MeshData = DealOrForce.Presentation.CityMiniatureLayout.ObjMeshData;

namespace DealOrForce.Presentation;

/// <summary>One opaque vertex-colour mesh per role, period and detail level. No rendering API on the loader thread.</summary>
public static class CityDistricts
{
    // Visibility thresholds only. Use the same live epoch ladder as the coasts.
    public static long TownThreshold(HarborPeriod period) => period switch
    {
        HarborPeriod.Sail => 12_000,
        HarborPeriod.Steam => 45_000,
        _ => CityMiniatureLayout.MinimumUrbanPopulation
    };

    public readonly record struct Key(HarborPeriod Period, CityMiniatureKind Kind, bool Detail);
    public static Dictionary<Key, MeshData> Load(bool includeDetail, Action<string> warn)
    {
        var result = new Dictionary<Key, MeshData>();
        foreach (var path in GameDataLoader.DataFiles("gfx", "models", "districts"))
        {
            try
            {
                using var doc = JsonDocument.Parse(StructuredData.ReadJson(path), GameDataLoader.ForgivingJson);
                var root = doc.RootElement;
                if (!Enum.TryParse<HarborPeriod>(root.GetProperty("period").GetString(), true, out var period) ||
                    !Enum.IsDefined(period)) throw new FormatException("unknown architecture period");
                var kind = root.GetProperty("kind").GetString() switch
                {
                    "capital" => CityMiniatureKind.CapitalMonument,
                    "town" => CityMiniatureKind.CityCluster,
                    _ => throw new FormatException("unknown district type")
                };
                var key = new Key(period, kind, false);
                var near = key with { Detail = true };
                if (root.TryGetProperty("enabled", out var enabled) && !enabled.GetBoolean())
                {
                    result.Remove(key);
                    result.Remove(near);
                    continue;
                }

                var standard = Compile(root, key);
                bool detailed = includeDetail && root.TryGetProperty("detail", out _);
                var high = detailed ? Compile(root, near) : default;
                result[key] = standard;
                result.Remove(near);
                if (detailed) result[near] = high;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException or OverflowException)
            {
                warn?.Invoke($"[dof] skipped district {path}: {e.Message}");
            }
        }
        return result;
    }

    public static MeshData Compile(JsonElement root, Key key)
    {
        var data = root.GetProperty(key.Detail ? "detail" : "mesh");
        var points = data.GetProperty("points");
        var faces = data.GetProperty("faces");
        var palette = root.GetProperty("palette");
        var triangles = faces.GetArrayLength();
        var limit = key.Kind == CityMiniatureKind.CapitalMonument ? (key.Detail ? 1900 : 220) : (key.Detail ? 1100 : 145);
        if (triangles < 1 || triangles > limit || points.GetArrayLength() < 3 || points.GetArrayLength() > 3 * limit ||
            palette.GetArrayLength() is < 1 or > 128) throw new FormatException("district model outside mesh budget");
        var xyz = new Vector3[points.GetArrayLength()];
        var rgb = new Vector3[palette.GetArrayLength()];
        int next = 0;
        foreach (var p in points.EnumerateArray())
        {
            if (p.GetArrayLength() != 3) throw new FormatException("expected point");
            var v = new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle());
            if (!(Math.Abs(v.X) <= .5f && Math.Abs(v.Y) <= .5f && v.Z >= 0f && v.Z <= .9f))
                throw new FormatException("outside district footprint");
            xyz[next++] = v;
        }
        next = 0;
        foreach (var value in palette.EnumerateArray())
        {
            var code = value.GetString();
            if (code is not { Length: 7 } || code[0] != '#' ||
                !int.TryParse(code.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var packed))
                throw new FormatException("expected #rrggbb");
            rgb[next++] = new Vector3(packed >> 16, (packed >> 8) & 255, packed & 255) / 255f;
        }
        var vertices = new float[triangles * 9];
        var normals = new float[vertices.Length];
        var colours = new float[triangles * 12];
        int i = 0;
        foreach (var face in faces.EnumerateArray())
        {
            if (face.GetArrayLength() != 4) throw new FormatException("expected indexed triangle and colour");
            var a = xyz[face[0].GetInt32()];
            var b = xyz[face[1].GetInt32()];
            var c = xyz[face[2].GetInt32()];
            var col = rgb[face[3].GetInt32()];
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-18f) throw new FormatException("degenerate face");
            n = Vector3.Normalize(n);
            // The authored file is counterclockwise. Godot front faces are clockwise.
            Write(a, n, col);
            Write(c, n, col);
            Write(b, n, col);
        }
        return new MeshData($"{key.Kind}_{key.Period}_{(key.Detail ? "near" : "map")}",
            vertices, normals, colours, triangles, true, true, false);

        void Write(Vector3 p, Vector3 normal, Vector3 colour)
        {
            vertices[i * 3] = p.X;
            vertices[i * 3 + 1] = p.Y;
            vertices[i * 3 + 2] = p.Z;
            normals[i * 3] = normal.X;
            normals[i * 3 + 1] = normal.Y;
            normals[i * 3 + 2] = normal.Z;
            colours[i * 4] = colour.X;
            colours[i * 4 + 1] = colour.Y;
            colours[i * 4 + 2] = colour.Z;
            colours[i * 4 + 3] = 1f;
            i++;
        }
    }
}
