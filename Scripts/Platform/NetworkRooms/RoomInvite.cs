// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Net;
using System.Text;

namespace DealOrForce.Rooms;

/// <summary>The code is a temporary bearer invitation. Keep it out of HTTP requests and logs.</summary>
internal static class RoomInvite
{
    internal const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    internal const int Length = 16;

    internal static string Code(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64) return "";
        Span<char> result = stackalloc char[Length];
        var n = 0;
        foreach (var ch in value)
        {
            if (ch is ' ' or '-') continue;
            var upper = char.ToUpperInvariant(ch);
            if (n == Length || !char.IsAscii(ch) || !Alphabet.Contains(upper)) return "";
            result[n++] = upper;
        }
        return n == Length ? new string(result) : "";
    }

    internal static string Display(string code) =>
        $"{code[..4]}-{code[4..8]}-{code[8..12]}-{code[12..]}";

    // A public endpoint must have a valid TLS certificate. Plain ws is for a
    // loopback development server only, with no DNS or redirect exceptions.
    internal static bool TryEndpoint(string address, out Uri endpoint)
    {
        endpoint = null;
        if (string.IsNullOrWhiteSpace(address) || address.Length > 320) return false;
        address = address.Trim();
        if (!address.Contains("://", StringComparison.Ordinal)) address = "wss://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || !ValidOrigin(u)) return false;
        if (u.AbsolutePath is not ("/" or RoomWire.Path) || address.Contains('\\')) return false;
        endpoint = new Uri(u, RoomWire.Path);
        return true;
    }

    private static bool ValidOrigin(Uri value)
    {
        if (value.Host.Length == 0 || value.UserInfo.Length != 0 || value.Port <= 0 ||
            value.Query.Length != 0 || value.Fragment.Length != 0) return false;
        if (value.Scheme == "wss") return true;
        return value.Scheme == "ws" && IPAddress.TryParse(value.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);
    }

    internal static string CopyText(Uri endpoint, string code) =>
        endpoint.GetLeftPart(UriPartial.Authority) + "#" + Display(code);

    // Parsing is local. Show the destination in the lobby; never initiate a
    // connection on paste, on launch, or with a code in a query string.
    internal static bool TrySplit(string text, out Uri endpoint, out string code)
    {
        endpoint = null;
        code = "";
        if (string.IsNullOrWhiteSpace(text) || text.Length > 400) return false;
        int delimiter = text.IndexOf('#');
        if (delimiter <= 0 || !TryEndpoint(text[..delimiter], out endpoint)) return false;
        code = Code(text[(delimiter + 1)..]);
        return code.Length == Length;
    }

    internal static byte[] Greeting(RoomMessage type, string code)
    {
        if (code.Length != Length) throw new ArgumentException("Invalid invitation.");
        var bytes = new byte[RoomWire.MaxGreeting];
        bytes[0] = (byte)type;
        Encoding.ASCII.GetBytes(code, bytes.AsSpan(1));
        return bytes;
    }
}
