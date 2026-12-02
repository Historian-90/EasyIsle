using System;
using System.Collections.Generic;
using System.Linq;

namespace EasyIsle;

/// <summary>What EasyIsle remembers about past cycles: its own predictions and the game's earnings.</summary>
[Serializable]
public class SeasonRecord
{
    public Dictionary<int, CycleRecord> Cycles { get; set; } = [];

    /// <summary>The Earnings Report's three figures, as last seen this season.</summary>
    public int? ReportCurrent { get; set; }

    public int? ReportPrevious { get; set; }

    public int? ReportHighest { get; set; }

    public List<int> RestCycles { get; set; } = [];
}

[Serializable]
public class CycleRecord
{
    /// <summary>The Plan page's estimate for its recommendation, as it stood when the cycle started.</summary>
    public int? Recommended { get; set; }

    /// <summary>The estimate for the agenda actually set, as it stood when the cycle started.</summary>
    public int? SetPredicted { get; set; }

    public bool SetMatches { get; set; }

    /// <summary>Cowries the Earnings Report shows for the cycle.</summary>
    public int? Actual { get; set; }

    public List<SaleRow> Products { get; set; } = [];
}

[Serializable]
public class SaleRow
{
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public int ValueChange { get; set; }
    public int Value { get; set; }
}

/// <summary>A raw look at a game window (values and texts), for learning its layout.</summary>
[Serializable]
public class AddonDump
{
    public string Name { get; set; } = string.Empty;
    public List<string> Values { get; set; } = [];
    public List<string> Texts { get; set; } = [];
}

/// <summary>Bookkeeping for the Performance page (no Dalamud dependencies).</summary>
public static class PerformanceLog
{
    public const int SeasonsKept = 26;

    public static SeasonRecord Season(Dictionary<string, SeasonRecord> seasons, string key)
    {
        if (!seasons.TryGetValue(key, out var r)) seasons[key] = r = new SeasonRecord();
        while (seasons.Count > SeasonsKept) seasons.Remove(seasons.Keys.Min()!);
        return r;
    }

    /// <summary>
    /// Writes the plan's figures for every cycle it still covers. Each cycle stops being written once
    /// it starts (it leaves the plan), so what stays is the estimate as it stood when it began.
    /// Returns true if anything changed.
    /// </summary>
    public static bool RecordPlan(SeasonRecord season, WeekPlan plan)
    {
        var changed = false;
        foreach (var d in plan.Days)
        {
            if (!season.Cycles.TryGetValue(d.Cycle, out var c)) season.Cycles[d.Cycle] = c = new CycleRecord();
            var set = d.SetMatches ? d.Total : d.SetTotal;
            if (c.Recommended != d.Total || c.SetPredicted != set || c.SetMatches != d.SetMatches)
            {
                c.Recommended = d.Total;
                c.SetPredicted = set;
                c.SetMatches = d.SetMatches;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>How close a prediction came: 100% = spot on.</summary>
    public static double? Accuracy(int? predicted, int? actual)
    {
        if (predicted is not { } p || actual is not { } a || a <= 0) return null;
        return Math.Max(0, 100.0 - Math.Abs(p - a) * 100.0 / a);
    }
}
