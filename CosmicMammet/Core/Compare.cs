using System;
using System.Collections.Generic;
using System.Linq;

namespace CosmicMammet.Core;

public enum CheckResult { NotSeen, Match, Mismatch }

/// <summary>One line of the Checks tab: what Cosmic Mammet has, what the game shows, and whether they agree.</summary>
public sealed record CheckLine(string Name, CheckResult Result, string Detail);

/// <summary>Compares the plugin's numbers with the text of an open game window. Pure, so it can be tested.</summary>
public static class Compare
{
    /// <summary>Every whole number in the texts, with thousands separators removed.</summary>
    public static HashSet<int> Numbers(IEnumerable<string> texts)
    {
        var found = new HashSet<int>();
        foreach (var t in texts)
        {
            long n = -1;
            for (var i = 0; i <= t.Length; i++)
            {
                var ch = i < t.Length ? t[i] : ' ';
                if (char.IsAsciiDigit(ch))
                    n = Math.Min(int.MaxValue, Math.Max(0, n) * 10 + (ch - '0'));
                else if (ch == ',' && n >= 0 && i + 3 < t.Length && char.IsAsciiDigit(t[i + 1]) && char.IsAsciiDigit(t[i + 2]) && char.IsAsciiDigit(t[i + 3]))
                    continue;
                else if (n >= 0)
                {
                    found.Add((int)n);
                    n = -1;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// The class scores against an open window. A window counts as the Cosmic Class Tracker once it shows at least
    /// half of the scores (two or more); from then on a score it doesn't show is a mismatch.
    /// </summary>
    public static CheckLine Scores(IReadOnlyList<(string Job, int Score)> scores, IEnumerable<IReadOnlyCollection<string>> windows)
    {
        const string name = "Class scores";
        // Small numbers turn up in any window, so they prove nothing.
        var usable = scores.Where(s => s.Score >= 100).ToArray();
        if (usable.Length < 2)
            return new CheckLine(name, CheckResult.NotSeen, "Needs two classes with a score of 100 or more.");
        var best = windows.Select(Numbers).Select(n => usable.Where(s => !n.Contains(s.Score)).ToArray()).OrderBy(m => m.Length).FirstOrDefault();
        if (best == null || usable.Length - best.Length < Math.Max(2, (usable.Length + 1) / 2))
            return new CheckLine(name, CheckResult.NotSeen, "Open the Cosmic Class Tracker.");
        return best.Length == 0
            ? new CheckLine(name, CheckResult.Match, $"All {usable.Length} scores are in the window.")
            : new CheckLine(name, CheckResult.Mismatch, "Not in the window: " + string.Join(", ", best.Select(s => $"{s.Job} {s.Score:N0}")));
    }

    /// <summary>Two sets of ids that should be the same.</summary>
    public static CheckLine Sets(string name, IReadOnlyCollection<uint> ours, IReadOnlyCollection<uint> game, Func<uint, string> label)
    {
        var missing = game.Except(ours).ToArray();
        var extra = ours.Except(game).ToArray();
        if (missing.Length == 0 && extra.Length == 0)
            return new CheckLine(name, CheckResult.Match, $"{ours.Count} agree.");
        string List(uint[] ids) => string.Join(", ", ids.Take(5).Select(label)) + (ids.Length > 5 ? $" and {ids.Length - 5} more" : "");
        return new CheckLine(name, CheckResult.Mismatch,
            string.Join(" ", new[] { missing.Length > 0 ? $"Only the game has: {List(missing)}." : "", extra.Length > 0 ? $"Only Cosmic Mammet has: {List(extra)}." : "" }.Where(s => s != "")));
    }
}
