using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DealOrForce;

/// <summary>
/// The atlas normally follows the curve of a country one letter at a time.
/// Keep joined scripts together so the text server can place marks, form
/// conjuncts and reorder vowels. The survey still checks all occupied cells.
/// </summary>
internal sealed class JoinedMapWords
{
    internal readonly record struct Word(string Text, int Centre, float WidthInEm);

    internal string Cells { get; }
    internal Word[] Words { get; }
    internal float Tracking { get; }

    internal static bool NeedsShaping(string name)
    {
        foreach (var ch in name)
        {
            if (ch < '\u0300') continue;
            if (ch is >= '\u0600' and <= '\u0dff' or '\u200c' or '\u200d' || char.IsSurrogate(ch))
                return true;
            if (char.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                return true;
        }
        return false;
    }

    // Leave room for full-width glyphs and their outline even in a short name.
    internal static float Spacing(string name, float tracking) =>
        name.AsSpan().IndexOfAnyInRange('\u2e80', '\u9fff') >= 0 ? MathF.Max(1.12f, tracking) : tracking;

    internal bool DrawAt(int word, int cell) => word < Words.Length && Words[word].Centre == cell;

    internal JoinedMapWords(string name, float tracking, Func<string, float> measureEm)
    {
        Tracking = tracking;
        var cells = new StringBuilder(name.Length);
        var words = new List<Word>();
        foreach (var text in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var width = measureEm(text);
            if (!float.IsFinite(width) || width <= 0f) width = text.Length * tracking;
            if (words.Count != 0) cells.Append(' ');
            // An odd number of cells keeps the native text at an exact point on the chord.
            int slots = (int)MathF.Ceiling(Math.Min(width / tracking, text.Length * 4f)) | 1;
            words.Add(new Word(text, cells.Length + slots / 2, width));
            cells.Append('#', slots);
        }
        Words = words.ToArray();
        Cells = cells.ToString();
    }
}
