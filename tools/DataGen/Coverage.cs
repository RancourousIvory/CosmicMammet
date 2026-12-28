using CosmicMammet.Core;
using Lumina;
using Lumina.Data;
using Lumina.Excel;
using Lumina.Excel.Sheets;

/// <summary>
/// Compares the data file with the raw tables by a different road than the builder: untyped columns and wording
/// instead of the named fields. Everything in the tables has to be in the file, and nothing else.
/// </summary>
internal static class Coverage
{
    public static int Run(GameData gd, CosmicTables d)
    {
        var failures = 0;
        void Check(string name, bool ok, string detail)
        {
            if (!ok)
                failures++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {detail}");
        }
        void Same(string name, IEnumerable<uint> raw, IEnumerable<uint> file)
        {
            var r = raw.ToHashSet();
            var list = file.ToList();
            var f = list.ToHashSet();
            var missing = r.Except(f).ToList();
            var extra = f.Except(r).ToList();
            Check(name, missing.Count == 0 && extra.Count == 0 && f.Count == list.Count,
                $"{r.Count} in the tables, {list.Count} in the file"
                + (missing.Count > 0 ? $", missing {string.Join(",", missing.Take(20))}" : "")
                + (extra.Count > 0 ? $", extra {string.Join(",", extra.Take(20))}" : ""));
        }
        ExcelSheet<RawRow> Raw(string sheet) => gd.Excel.GetSheet<RawRow>(Language.English, sheet);

        // Missions. Raw columns: 0 name, 5 critical flag, 6 Master flag, 10 reward row, 11 silver, 12 gold.
        var rawMissions = Raw("WKSMissionUnit").Where(r => Text(r.ReadColumn(0)) != "").ToArray();
        var byId = d.Missions.ToDictionary(m => m.Id);
        Same("missions", rawMissions.Select(r => r.RowId), d.Missions.Select(m => m.Id));
        Check("star scores", rawMissions.All(r => byId.TryGetValue(r.RowId, out var m) && U(r.ReadColumn(11)) == m.Silver && U(r.ReadColumn(12)) == m.Gold),
            "silver and gold compared on every mission");
        Check("critical and Master flags", rawMissions.All(r => byId.TryGetValue(r.RowId, out var m)
                && (bool)r.ReadColumn(5) == (m.Kind == MissionKind.Critical) && (bool)r.ReadColumn(6) == (m.Kind == MissionKind.Master)),
            $"{d.Missions.Count(m => m.Kind == MissionKind.Critical)} critical, {d.Missions.Count(m => m.Kind == MissionKind.Master)} Master");

        // Research, as (type, amount) column pairs of WKSMissionReward, summed per type.
        var rewards = Raw("WKSMissionReward").ToDictionary(r => r.RowId);
        for (var t = 1; t <= CosmicData.ResearchTypes; t++)
        {
            var raw = rawMissions.Select(r => rewards[U(r.ReadColumn(10))]).Sum(w => new[] { (8, 9), (11, 12), (14, 15) }
                .Where(c => U(w.ReadColumn(c.Item1)) == t).Sum(c => (long)U(w.ReadColumn(c.Item2))));
            var file = d.Missions.SelectMany(m => m.Research).Where(x => x.Type == t).Sum(x => (long)x.Amount);
            Check($"research type {CosmicData.Numerals[t - 1]}", file == raw && file > 0, $"{raw} in the tables, {file} in the file");
        }

        // Planets: the game's own success list says how many different critical missions each planet has...
        var successes = Raw("WKSAchievement").ToArray();
        foreach (var p in d.Planets)
        {
            var name = p.Index == 0 ? "the moon" : p.Name;
            var target = successes.Where(r => Text(r.ReadColumn(0)).Contains("unique critical missions") && Text(r.ReadColumn(0)).Contains(name)).Max(r => U(r.ReadColumn(2)));
            var have = d.Missions.Count(m => m.Planet == p.Index && m.Kind == MissionKind.Critical);
            Check($"{p.Name} critical missions", have == target, $"{have} in the file, the success list asks for {target}");
        }
        // ...and the labels on each planet's map place the gathering missions.
        var labels = d.Planets.Select(p => MapLabels(gd, p.Territory)).ToArray();
        var placed = d.Missions.Where(m => m.Place != "")
            .Select(m => (m.Planet, Seen: Enumerable.Range(0, labels.Length).Where(i => labels[i].Contains(m.Place)).ToArray()))
            .Where(x => x.Seen.Length == 1).ToArray();
        var wrong = placed.Count(x => x.Seen[0] != x.Planet);
        Check("mission planets", wrong == 0 && d.Planets.All(p => placed.Any(x => x.Planet == p.Index)),
            $"{placed.Length} missions placed by a map label, {wrong} on another planet than the file says");

        // Tools: the item columns (20-39) of WKSCosmoToolClass, and all 280 research totals.
        Same("tool items", Raw("WKSCosmoToolClass").Where(r => r.RowId != 0).SelectMany(r => Enumerable.Range(20, 20).Select(c => U(r.ReadColumn(c)))),
            d.Tools.SelectMany(t => t.Stages).Select(s => s.Item));
        var amounts = Raw("WKSCosmoToolDataAmount").Single(r => r.RowId == 1);
        Check("research totals", Enumerable.Range(0, 7).All(t => Enumerable.Range(0, 20).All(s =>
            U(amounts.ReadColumn(t * 40 + s)) == d.Stages[s].Required[t] && U(amounts.ReadColumn(t * 40 + 20 + s)) == d.Stages[s].Max[t])), "280 numbers compared");

        Same("successes", successes.Select(r => r.RowId), d.Successes.Select(s => s.Id));

        // Achievements: by category and wording over the whole sheet, not by the links the builder follows.
        var words = new[] { "cosmic class score", "tool mastery", "cosmic fortune", "stellar mission", "cosmic tool", "mech op", "Sinus Ardorum", "Phaenna", "Oizys", "Auxesia" };
        var questIds = gd.GetExcelSheet<Quest>()!.Where(q => (q.JournalGenre.ValueNullable?.Name.ExtractText() ?? "").StartsWith("Cosmic Exploration")).Select(q => q.RowId).ToHashSet();
        var achievements = gd.GetExcelSheet<Achievement>()!.Where(a => a.Name.ExtractText() != ""
            && (a.AchievementCategory.ValueNullable?.Name.ExtractText() == "Cosmic Tools"
                || words.Any(w => a.Description.ExtractText().Contains(w, StringComparison.OrdinalIgnoreCase))
                || (a.Type == 6 && questIds.Contains(a.Key.RowId))));
        Same("achievements", achievements.Select(a => a.RowId), d.Achievements.Select(a => a.Id));
        Same("quests", questIds, d.Quests.Where(q => q.Cosmic).Select(q => q.Id));

        // Credits: the planet currencies the territory sheet names, plus Cosmocredits, with the game's caps.
        var items = gd.GetExcelSheet<Item>()!;
        var rawCredits = Raw("WKSTerritoryInfo").Select(r => U(r.ReadColumn(3))).Where(x => x != 0)
            .Concat(items.Where(i => i.Name.ExtractText() == "Cosmocredit").Select(i => i.RowId)).ToArray();
        Same("credits", rawCredits, d.Credits.Select(c => c.Item));
        Check("credit caps", d.Credits.All(c => items.GetRow(c.Item).StackSize == c.Cap), string.Join(", ", d.Credits.Select(c => $"{c.Name} {c.Cap:N0}")));

        // Vendors: every shop entry with a credit in any cost slot, and every item sold for one.
        var creditIds = rawCredits.ToHashSet();
        var sold = gd.GetExcelSheet<SpecialShop>()!.SelectMany(s => s.Item)
            .Where(e => e.ItemCosts.Any(c => creditIds.Contains(c.ItemCost.RowId)))
            .SelectMany(e => e.ReceiveItems.Where(r => r.Item.RowId != 0).Select(r => r.Item.RowId)).Distinct();
        Same("credit vendor items", sold, d.Shop.Select(s => s.Item));
        Check("credit prices", d.Shop.All(s => s.Cost > 0 && creditIds.Contains(s.Currency)), $"{d.Shop.Length} items");
        // Things sold that unlock something must have a kind; consumables (cordials, aetheryte tickets) are fine as Other.
        var plainActions = new uint[] { 0, 1055, 9994 };
        var unknown = d.Shop.Where(s => s.Kind == ShopKind.Other && !plainActions.Contains(items.GetRow(s.Item).ItemAction.ValueNullable?.Action.RowId ?? 0)).ToArray();
        Check("credit vendor kinds", unknown.Length == 0, unknown.Length == 0 ? "every unlock has a kind" : $"no kind for {string.Join(", ", unknown.Select(u => u.Name))}");
        var setsUnnamed = d.Shop.Where(s => s.Kind == ShopKind.Gear && s.Set == "").ToArray();
        Check("outfit sets", setsUnnamed.Length == 0, $"{d.Shop.Where(s => s.Kind == ShopKind.Gear).Select(s => s.Set).Distinct().Count()} sets");
        var missingQuests = d.Shop.Where(s => s.Quest != 0 && d.Quests.All(q => q.Id != s.Quest)).ToArray();
        Check("vendor quests", missingQuests.Length == 0, missingQuests.Length == 0 ? "every quest that opens an item is in the file" : $"missing {string.Join(",", missingQuests.Select(m => m.Quest).Distinct())}");
        Console.WriteLine(failures == 0 ? "The data file covers the tables." : $"{failures} checks failed.");
        return failures;
    }

    private static HashSet<string> MapLabels(GameData gd, uint territory)
    {
        var map = gd.GetExcelSheet<TerritoryType>()!.GetRow(territory).Map.Value;
        var names = gd.GetExcelSheet<PlaceName>()!;
        var labels = new HashSet<string>();
        foreach (var marker in gd.GetSubrowExcelSheet<MapMarker>()!.GetRow(map.MapMarkerRange))
            foreach (var p in typeof(MapMarker).GetProperties().Where(p => p.PropertyType == typeof(RowRef<PlaceName>)))
                if (names.TryGetRow(((RowRef<PlaceName>)p.GetValue(marker)!).RowId, out var n))
                    labels.Add(n.Name.ExtractText().Trim());
        labels.Remove("");
        return labels;
    }

    private static string Text(object o) => o is Lumina.Text.ReadOnly.ReadOnlySeString s ? s.ExtractText() : o.ToString() ?? "";
    private static uint U(object o) => Convert.ToUInt32(o);
}
