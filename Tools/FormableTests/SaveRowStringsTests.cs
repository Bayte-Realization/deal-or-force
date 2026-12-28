// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using DealOrForce.Simulation;

internal static class SaveRowStringsTests
{
    private static readonly JsonSerializerOptions Options =
        (JsonSerializerOptions)typeof(SaveSystem).GetField("JsonOptions", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
    private const string Row = """["Мир-β",1]""";

    [TestSuite("--save-row-sharing-only", Order = 3445, IncludeInDefaultRun = false,
        Description = "Independent disk reads, bounded ordinal string sharing and legacy reason rows.")]
    public static void Run()
    {
        string prior;
        using (var read = new SaveRowStrings())
        {
            var id = Reason(Row);
            prior = id;
            var image = JsonSerializer.Deserialize<PublicImage>("""[0,0,0,0,0,0,0,0,"Мир-β"]""", Options);
            var old = JsonSerializer.Deserialize<PublicImage>("""{"LastReason":"\u041Cир-β"}""", Options);
            Check(id == "Мир-β" && ReferenceEquals(id, image.LastReason) && ReferenceEquals(id, old.LastReason) &&
                  ReferenceEquals(id, Reason("""{"Id":"Мир-\u03b2"}""")), "rows, escaped text and legacy objects agree");
            Check(Reason("""["мир-β"]""") == "мир-β" &&
                  Reason("""["é"]""") != Reason("""["e\u0301"]"""), "case and code points remain exact");
            Check(Reason("""[null]""") == "" && Reason("""[""]""") == "", "null and empty reason keep their defaults");
            using (var inner = new SaveRowStrings())
                Check(!ReferenceEquals(id, Reason(Row)), "a nested read owns a separate table");
            Check(ReferenceEquals(id, Reason(Row)), "the outer read resumes after nesting");
            CheckThread(id);
            CheckKeys();
        }
        using (var next = new SaveRowStrings())
            Check(!ReferenceEquals(prior, Reason(Row)), "a later read on the same thread starts fresh");
        CheckBounds();
        var gone = FailedRead();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!gone.IsAlive, "an exception leaves no reason table on the reading thread");
    }

    private static void CheckKeys()
    {
        const string input = """{"Б":"first","Б":"last","б":"second","nil":null,"\u0411":"final"}""";
        var values = JsonSerializer.Deserialize<Dictionary<string, string>>(input, Options);
        var pairs = JsonSerializer.Deserialize<Dictionary<string, string>>("""{"Alpha":"Alpha","alpha":"Alpha"}""", Options);
        Check(ReferenceEquals(pairs.Keys.First(), pairs["alpha"]) && pairs.Count == 2,
            "short property names and values share only exact text");
        for (int i = 0; i < 4200; i++) _ = JsonSerializer.Deserialize<string>("\"val_" + i + "\"", Options);
        const string beyond = """{"outside":"outside"}""";
        var extra = JsonSerializer.Deserialize<Dictionary<string, string>>(beyond, Options);
        Check(!ReferenceEquals(extra.Keys.First(), extra.Values.First()), "ordinary text also stops entering the table at its limit");
        Check(values.Count == 3 && values["Б"] == "final" && values["б"] == "second" && values["nil"] is null,
            "duplicate keys still select the last exact spelling");
        Check(JsonSerializer.SerializeToUtf8Bytes(values, Options).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(values)),
            "the ordinary string writer keeps dictionary bytes");
    }

    private static void CheckThread(string expected)
    {
        string other = null;
        Exception error = null;
        using var active = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var worker = new Thread(() =>
        {
            try
            {
                using var read = new SaveRowStrings();
                other = Reason(Row);
                active.Set();
                if (!done.Wait(TimeSpan.FromSeconds(15)) || !ReferenceEquals(other, Reason(Row)))
                    throw new Exception("worker failed to share an id");
            }
            catch (Exception ex) { error = ex; }
            finally { active.Set(); }
        });
        worker.Start();
        bool isolated;
        try
        {
            // Read while the other table is active. Sequential scopes alone would
            // also pass with an incorrect process-wide stack.
            isolated = active.Wait(TimeSpan.FromSeconds(15)) && ReferenceEquals(expected, Reason(Row));
        }
        finally { done.Set(); worker.Join(); }
        if (error is not null) throw error;
        Check(isolated && other == expected && !ReferenceEquals(other, expected),
            "overlapping threads share only within their own read");
    }

    private static void CheckBounds()
    {
        using var read = new SaveRowStrings();
        var large = "[\"" + new string('q', 129) + "\"]";
        Check(!ReferenceEquals(Reason(large), Reason(large)), "long mod labels use the regular reader");
        var first = Reason(Row);
        for (int i = 0; i < 1100; i++) _ = Reason("[\"id_" + i + "\"]");
        const string overflow = """["after-limit"]""";
        Check(ReferenceEquals(first, Reason(Row)) && Reason(overflow) == "after-limit" &&
              !ReferenceEquals(Reason(overflow), Reason(overflow)), "the bounded table keeps established ids and reads overflow literally");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FailedRead()
    {
        WeakReference reference = null;
        try
        {
            using var read = new SaveRowStrings();
            reference = new WeakReference(Reason(Row));
            _ = Reason("[");
        }
        catch (JsonException) { return reference; }
        throw new Exception("a malformed row must fail");
    }

    private static string Reason(string text) => JsonSerializer.Deserialize<OpinionReason>(text, Options).Id;

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception("save row sharing " + message);
        Console.WriteLine("PASS save row sharing " + message);
    }
}
