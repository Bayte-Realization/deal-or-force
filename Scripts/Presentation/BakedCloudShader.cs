using System;

namespace DealOrForce;

/// <summary>
/// The phone's sky: the same clouds, their noise worked out once into a small picture of the world
/// instead of for every pixel of two shells on every frame.
///
/// The clouds turn with the wind and change shape slowly. The turning is where the picture is read;
/// the changing is the picture drawn again every few seconds, a step too small to see. Measured on a
/// Galaxy S22 the two shells were 22 of the frame's 58 million GPU cycles for a layer that is at most
/// 4.5 % opaque.
///
/// Cut from the desktop shader's own text, so there is one sky and not two.
/// </summary>
public static class BakedCloudShader
{
    private const string Drift = "wind * 0.0016";

    private readonly record struct Parts(string Head, string Noise, string Sphere, string Field, string Fragment, string Cover);

    /// <summary>The shells: reads the picture (R the deck, G its shadow, B where a cloud begins).</summary>
    public static string Sky(string full)
    {
        var parts = Cut(full);
        var fragment = Swap(parts.Fragment, parts.Cover,
            "float d = shade_pass > 0.5 ? baked.g : baked.r;\n    float threshold = baked.b < 0.1 ? 10.0 : baked.b;");
        fragment = Swap(fragment, "vec3 n = sphere_at(uv);",
            "vec3 baked = texture(cloud_field, vec2(uv.x + fract(" + Drift + " / TAU), clamp(uv.y, 0.0, 1.0))).rgb;");
        return parts.Head + "uniform sampler2D cloud_field : filter_linear, repeat_enable;\n" + parts.Sphere + fragment;
    }

    /// <summary>The picture itself, for a canvas of any size: longitude across, north at the top.</summary>
    public static string Bake(string full)
    {
        var parts = Cut(full);
        var still = Swap(parts.Field, Drift, "0.0");
        return "shader_type canvas_item;\nrender_mode unshaded, blend_disabled;\n" +
            "uniform float wind = 0.0;\nuniform float quality_tier = 1.0;\nuniform float detail_strength = 0.08;\n" +
            parts.Noise + parts.Sphere +
            Swap(still, "float field(", "float deck_field(").Replace("shade_pass > 0.5", "false", StringComparison.Ordinal) +
            Swap(still, "float field(", "float shade_field(").Replace("shade_pass > 0.5", "true", StringComparison.Ordinal) +
            "void fragment() {\n    vec2 uv = UV;\n    vec3 n = sphere_at(uv);\n    " +
            Swap(parts.Cover, "float d = field(n);", "") +
            "\n    COLOR = vec4(deck_field(n), shade_field(n), threshold, 1.0);\n}\n";
    }

    private static Parts Cut(string full)
    {
        int noise = At(full, "uvec3 scramble("), sphere = At(full, "vec3 sphere_at("), field = At(full, "float field("),
            fragment = At(full, "void fragment()");
        var body = full[fragment..];
        const string last = "float threshold = mix(0.71, 0.52, cover);";
        int first = At(body, "float lat = "), end = At(body, last) + last.Length;
        return new(full[..noise], full[noise..sphere], full[sphere..field], full[field..fragment], body, body[first..end]);
    }

    // Our own shader, taken apart once: refuse what is not recognised instead of drawing half a sky.
    private static int At(string text, string what)
    {
        var at = text.IndexOf(what, StringComparison.Ordinal);
        return at >= 0 ? at : throw new InvalidOperationException("Missing in the cloud shader: " + what);
    }

    private static string Swap(string text, string from, string to)
    {
        var at = At(text, from);
        return text[..at] + to + text[(at + from.Length)..];
    }
}
