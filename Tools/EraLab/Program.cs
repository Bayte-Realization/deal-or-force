using DealOrForce.EraLab;
using DealOrForce.Simulation.Eras;
using System.Text.Json;

using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ladder.json")),
    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
var ids = json.RootElement.GetProperty("sets").GetProperty("modern_history").Deserialize<string[]>()!;
var years = new (string Name, int From, int Latest)[] {
    ("confessional", 1619, 1619), ("absolutism", 1650, 1720), ("revolutions", 1770, 1815),
    ("industrial", 1820, 1875), ("imperialism", 1870, 1905), ("total_war", 1905, 1925),
    ("cold_war", 1940, 1960), ("late_cold_war", 1970, 1986), ("globalisation", 1988, 2005),
    ("multipolar", 2005, 2020) };
int count = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidDataException(description);
    Console.WriteLine("PASS " + description);
    count++;
}
Check(ids.SequenceEqual(years.Select(y => y.Name)), "scenario ladder matches all ten windows");
// These are fixtures to exercise transitions, not proposed release balance.
var gates = years.Select(y => new Gate(y.Name, y.From, y.Latest, 728, 2, 0b111)).ToArray();
var opening = new EraClock(7, -1, -1, 0, 0);
var first = opening.Step(gates, 0, 1986, 0b1001, false);
Check(first.Met == 1, "only next-era signals count");
var early = first.Step(gates, 7, 1986, 2, false);
Check(early.Index == 7 && early.Met == 3, "crossings persist but cannot open the era before 1988");
var open = early.Step(gates, 735, 1988, 0, false);
Check(open.Index == 8 && open.Met == 0 && open.Forced == 0, "earlier signals start globalisation with no calendar fallback");
Check(open.Step(gates, 735, 1988, 7, true) == open, "same week idempotent");
Check(open.Blend(735, gates) == 0 && open.Blend(1099, gates) == 0.5 && open.Blend(1463, gates) == 1, "smooth scalar transition");
var frozen = opening.Step(gates, 7000, 2005, 1, false);
Check(frozen.Index == 7 && frozen.Forced == 0, "no forced era in unanchored world");
var forced = opening.Step(gates, 7000, 2005, 1, true);
Check(forced.Index == 8 && forced.Forced == (1UL << 8), "late fallback is marked");
Check(opening.Step(gates, 7000, 2005, 3, true).Forced == 0, "natural transition wins on the last date");
var fast = new int[10]; fast[8] = 60; fast[9] = 59;
Check(EraClock.AdvanceCountry(7, fast) == 8 && EraClock.AdvanceCountry(7, new int[10]) == 7,
    "two countries in the same year, different technology stages");
Check(EraClock.AdvanceCountry(8, new int[10]) == 8, "no technological regression");
var halfway = open.Step(gates, 1099, 1989, 4, false);
var restored = JsonSerializer.Deserialize<EraClock>(JsonSerializer.Serialize(halfway));
var a = halfway; var b = restored;
for (var day = 1106; day <= 1464; day += 7)
{
    a = a.Step(gates, day, 1989, 0, true);
    b = b.Step(gates, day, 1989, 0, true);
    if (a != b || a.Blend(day, gates) != b.Blend(day, gates)) throw new InvalidDataException("resume");
}
Check(a == b && b.Met == 4, "mid-blend JSON roundtrip and 52 weekly steps");
var world = new EraClock(0, -1, -1, 0, 0);
var start = new DateOnly(1619, 1, 1);
for (var day = 0; day < new DateOnly(2024, 1, 1).DayNumber - start.DayNumber; day += 7)
{
    var year = start.AddDays(day).Year;
    var updated = world.Step(gates, day, year, 3, false);
    if (updated.Index != world.Index) Console.WriteLine($"TEST {year} {ids[updated.Index]}");
    world = updated;
}
Check(world.Index == 9 && world.Forced == 0, "all nine transitions with synthetic signals");
Check(world.Step(gates, 154000, 2040, 7, true) == world, "terminal era stable");
Console.WriteLine($"PASS total={count}");
if (args is ["--preview", var path]) Preview.Write(gates, opening, path);
