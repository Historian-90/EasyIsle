using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EasyIsle.Windows;

/// <summary>The Performance page: how the island's weeks went, how good the predictions were, supplies and a chart.</summary>
public sealed partial class MainWindow
{
    private static readonly Vector4 PlanColor = new(0.55f, 0.42f, 0.85f, 1f);
    private static readonly Vector4 ActualColor = new(0.45f, 0.8f, 0.5f, 1f);
    private static readonly Vector4 SetColor = new(0.6f, 0.6f, 0.65f, 1f);

    /// <summary>One cycle of the current season, merging what was recorded with today's plan.</summary>
    private sealed record CycleRow(int Cycle, bool Rest, bool Past, bool Today, int? Plan, int? Set, bool SetMatches, int? Actual, List<SaleRow> Products)
    {
        /// <summary>Today's cycle is still selling, so its report figure is only a partial one.</summary>
        public bool Final => Actual != null && !Today;

        /// <summary>Best guess at what the cycle earns: the real figure, else the set agenda, else the plan.
        /// While today's cycle is still selling, the higher of what's sold so far and the prediction.</summary>
        public int? Expected => Today && Actual is { } sold ? Math.Max(sold, Set ?? Plan ?? 0) : Actual ?? Set ?? Plan;

        public double? Accuracy => Final ? PerformanceLog.Accuracy(Set ?? Plan, Actual) : null;
    }

    private List<CycleRow> SeasonRows(IslandSnapshot s, SeasonRecord record)
    {
        var plan = plugin.Week;
        var rows = new List<CycleRow>();
        for (var c = 0; c < 7; c++)
        {
            var rest = s.RestDays.Contains((byte)c) || record.RestCycles.Contains(c);
            record.Cycles.TryGetValue(c, out var r);
            var day = plan?.Days.FirstOrDefault(d => d.Cycle == c);
            int? planValue = day?.Total ?? r?.Recommended;
            int? setValue = day != null ? (day.SetMatches ? day.Total : day.SetTotal) : r?.SetPredicted;
            var matches = day?.SetMatches ?? r?.SetMatches ?? false;
            rows.Add(new CycleRow(c, rest, c < s.CycleDay, c == s.CycleDay, rest ? null : planValue, rest ? null : setValue, matches, r?.Actual, r?.Products ?? []));
        }

        return rows;
    }

    private void DrawPerformance(IslandSnapshot s)
    {
        var seasonKey = IslandReader.SeasonStartUtc(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var record = PerformanceLog.Season(plugin.Configuration.Seasons, seasonKey);
        var rows = SeasonRows(s, record);

        DrawEarnings(s, record, rows);
        DrawPredictions(record, rows);
        DrawSupplies(s);
        DrawChart(rows, record);
    }

    // ---- Earnings ------------------------------------------------------------------------------

    private void DrawEarnings(IslandSnapshot s, SeasonRecord record, List<CycleRow> rows)
    {
        Section("Earnings", "The Tactful Taskmaster's Earnings Report, with EasyIsle's own figures alongside.\nCycles still to come count what the agenda set for them should earn (or the plan, if nothing is set).");
        var earned = rows.Where(r => r.Actual != null).Sum(r => r.Actual!.Value);
        var projected = rows.Where(r => !r.Rest).Sum(r => r.Expected ?? 0);
        var haveReport = record.ReportCurrent != null;

        if (ImGui.BeginTable("##earnsum", 3, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            Stat("This season so far", haveReport ? $"{Math.Max(record.ReportCurrent!.Value, earned):N0}" : earned > 0 ? $"{earned:N0}" : "-", haveReport ? "from the Earnings Report" : "open the Earnings Report to fill this in");
            Stat("Projected this season", projected > 0 ? $"about {projected:N0}" : "-", "earned so far + what the set (or planned) agendas should bring");
            Stat("Previous / highest", record.ReportPrevious != null || record.ReportHighest != null ? $"{record.ReportPrevious?.ToString("N0") ?? "-"} / {record.ReportHighest?.ToString("N0") ?? "-"}" : "-", "from the Earnings Report");
            ImGui.EndTable();
        }

        if (record.ReportHighest is { } best && projected > 0)
        {
            var gap = projected - best;
            Colored(gap >= 0 ? Good : Muted, gap >= 0
                ? $"On course for a new best week: about {gap:N0} above your record."
                : $"About {-gap:N0} short of your best week ({best:N0}).");
        }

        if (!haveReport)
            Note("Open the Earnings Report at the Tactful Taskmaster once (with this window open) to fill in the season figures.");
        var missing = rows.Where(r => !r.Rest && r.Actual == null && (r.Past || r.Today)).Select(r => r.Cycle + 1).ToList();
        if (missing.Count > 0)
            Note($"To record what a cycle earned, show it in the Earnings Report (click its number at the top): cycle {string.Join(", ", missing)}.");

        var withProducts = rows.Where(r => r.Products.Count > 0).ToList();
        if (withProducts.Count > 0 && Group("What each cycle sold", false))
        {
            foreach (var r in withProducts)
            {
                Plain($"Cycle {r.Cycle + 1} ({DayName(r.Cycle)}): {r.Actual:N0} cowries");
                if (!ImGui.BeginTable($"##sold{r.Cycle}", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders)) continue;
                ImGui.TableSetupColumn("Product");
                ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 45);
                ImGui.TableSetupColumn("Value change", ImGuiTableColumnFlags.WidthFixed, 95);
                ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableHeadersRow();
                foreach (var p in r.Products)
                {
                    ImGui.TableNextRow();
                    Cell(p.Name);
                    Cell(p.Quantity.ToString());
                    Cell($"{p.ValueChange:+#,0;-#,0;0}");
                    Cell(p.Value.ToString("N0"));
                }

                ImGui.EndTable();
            }
        }
    }

    private static void Stat(string label, string value, string tip)
    {
        ImGui.TableNextColumn();
        ImGui.TextColored(Muted, label);
        ImGui.SetWindowFontScale(1.35f);
        ImGui.TextUnformatted(value);
        ImGui.SetWindowFontScale(1f);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
    }

    // ---- Predictions vs actual ---------------------------------------------------------------------

    private void DrawPredictions(SeasonRecord record, List<CycleRow> rows)
    {
        Section("Predictions vs actual",
            "Plan: what the Plan page expected from its recommendation when the cycle started.\nSet: what it expected from the agenda you actually set.\nActual: the Earnings Report.\nAccuracy compares Set with Actual: 100% is spot on.");
        if (ImGui.BeginTable("##pred", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn("Cycle");
            ImGui.TableSetupColumn("Plan", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Set", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Actual", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Accuracy", ImGuiTableColumnFlags.WidthFixed, 75);
            ImGui.TableSetupColumn("Note", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var r in rows)
            {
                ImGui.TableNextRow();
                Cell($"{r.Cycle + 1} ({DayName(r.Cycle)})" + (r.Today ? "  today" : string.Empty));
                if (r.Rest)
                {
                    Cell("-");
                    Cell("-");
                    Cell("-");
                    Cell("-");
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Muted, "rest");
                    continue;
                }

                Cell(r.Plan?.ToString("N0") ?? "-");
                ImGui.TableNextColumn();
                if (r.SetMatches && r.Set != null) ImGui.TextColored(Good, r.Set.Value.ToString("N0"));
                else ImGui.TextUnformatted(r.Set?.ToString("N0") ?? "-");
                Cell(r.Actual?.ToString("N0") ?? "-");
                ImGui.TableNextColumn();
                var acc = r.Accuracy;
                if (acc is { } a) ImGui.TextColored(a >= 95 ? Good : a >= 85 ? new Vector4(1, 1, 1, 1) : Warn, $"{a:0}%");
                else ImGui.TextColored(Muted, "-");
                ImGui.TableNextColumn();
                string note;
                if (r.Today && r.Actual is { } sofar)
                    note = $"still selling: {sofar:N0} so far";
                else if (r.Actual is { } act && (r.Set ?? r.Plan) is { } exp)
                    note = act >= exp ? $"{act - exp:N0} more than expected" : $"{exp - act:N0} less than expected";
                else if (r.Past || r.Today)
                    note = r.Set == null && r.Plan == null ? "no prediction recorded" : "waiting for the Earnings Report";
                else if (r.Set == null)
                    note = "agenda not set (or not seen) yet";
                else
                    note = r.SetMatches ? "set as recommended" : $"set agenda: {(r.Plan ?? 0) - r.Set:N0} below the plan";
                ImGui.TextColored(Muted, note);
            }

            ImGui.EndTable();
        }

        var scored = rows.Select(r => r.Accuracy).Where(a => a != null).Select(a => a!.Value).ToList();
        if (scored.Count > 0) Note($"Average accuracy this season: {scored.Average():0}% over {scored.Count} cycle(s).");

        // Earlier seasons, newest first.
        var seasons = plugin.Configuration.Seasons
            .Where(kv => kv.Value != record)
            .OrderByDescending(kv => kv.Key)
            .Select(kv => (kv.Key, Expected: kv.Value.Cycles.Values.Sum(c => c.SetPredicted ?? c.Recommended ?? 0), Actual: kv.Value.Cycles.Values.Sum(c => c.Actual ?? 0), kv.Value.ReportCurrent))
            .Where(x => x.Expected > 0 || x.Actual > 0 || x.ReportCurrent != null)
            .ToList();
        if (seasons.Count > 0 && Group("Earlier seasons", false))
        {
            if (ImGui.BeginTable("##seasons", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders))
            {
                ImGui.TableSetupColumn("Season starting");
                ImGui.TableSetupColumn("Predicted", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableSetupColumn("Earned", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableHeadersRow();
                foreach (var x in seasons)
                {
                    ImGui.TableNextRow();
                    Cell(x.Key);
                    Cell(x.Expected > 0 ? x.Expected.ToString("N0") : "-");
                    Cell(x.ReportCurrent?.ToString("N0") ?? (x.Actual > 0 ? x.Actual.ToString("N0") : "-"));
                }

                ImGui.EndTable();
            }
        }
    }

    // ---- Supplies ------------------------------------------------------------------------------

    private void DrawSupplies(IslandSnapshot s)
    {
        Section("Supplies", "Gatherable materials, from used up to plenty, measured in weeks of what your workshops' plan uses.\nUnder a week: go gathering now. Under two: soon. Six or more: plenty.");
        var use = WeeklyUse();
        var gatherable = s.GatherSpots.Select(g => g.PouchId).ToHashSet();
        var items = s.Isleventory
            .Where(p => gatherable.Contains(p.PouchId) && p.CropRow == 0 && use.GetValueOrDefault(p.PouchId) >= 0.5)
            .Select(p => (Item: p, Weeks: p.Count / use[p.PouchId], PerWeek: use[p.PouchId]))
            .OrderBy(x => x.Weeks)
            .ToList();
        if (items.Count == 0)
        {
            Note(plugin.Week == null ? "Waiting for the week plan." : "This week's plan doesn't use any gatherable materials.");
            return;
        }

        var low = items.Where(x => x.Weeks < 1).ToList();
        var soon = items.Where(x => x.Weeks is >= 1 and < 2).ToList();
        if (low.Count > 0)
            Colored(Bad, $"Time to fly around: {low.Count} material(s) won't last the week ({string.Join(", ", low.Take(4).Select(x => x.Item.Name))}{(low.Count > 4 ? ", ..." : string.Empty)}).");
        else if (soon.Count > 0)
            Colored(Warn, $"Fine for now, but plan a gathering run soon: {string.Join(", ", soon.Take(4).Select(x => x.Item.Name))}{(soon.Count > 4 ? ", ..." : string.Empty)} last under two weeks.");
        else
            Colored(Good, $"Well stocked: the lowest, {items[0].Item.Name}, lasts about {items[0].Weeks:0.#} weeks. Take it easy.");

        var shown = items.Take(12).ToList();
        if (!ImGui.BeginTable("##supply", 3, ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthFixed, 190);
        ImGui.TableSetupColumn("bar", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("weeks", ImGuiTableColumnFlags.WidthFixed, 150);
        foreach (var x in shown)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Icon(x.Item.Icon, ImGui.GetTextLineHeight());
            ImGui.SameLine();
            ImGui.TextUnformatted(x.Item.Name);
            ImGui.TableNextColumn();
            var fraction = (float)Math.Clamp(x.Weeks / 6.0, 0, 1);
            var color = x.Weeks < 1 ? Bad : x.Weeks < 2 ? Warn : x.Weeks < 4 ? new Vector4(0.9f, 0.85f, 0.4f, 1f) : Good;
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, color);
            ImGui.ProgressBar(fraction, new Vector2(-1, ImGui.GetTextLineHeight()), string.Empty);
            ImGui.PopStyleColor();
            ImGui.TableNextColumn();
            ImGui.TextColored(Muted, $"{x.Item.Count} ({(x.Weeks >= 99 ? "99+" : x.Weeks.ToString("0.#"))} wk, {x.PerWeek:0}/wk)");
        }

        ImGui.EndTable();
        if (items.Count > shown.Count) Note($"{items.Count - shown.Count} more with plenty in stock. The Find page lists them all, with where to gather.");
    }

    // ---- Chart ---------------------------------------------------------------------------------

    private void DrawChart(List<CycleRow> rows, SeasonRecord record)
    {
        Section("This season at a glance", "Bars: what the plan expected (purple), the agenda you set (grey) and what each cycle really earned (green).\nLine: the season's running total; dashed where it's still a projection. The gold line is your best week.");
        var height = 220f;
        var origin = ImGui.GetCursorScreenPos();
        var width = Math.Max(300f, ImGui.GetContentRegionAvail().X);
        ImGui.Dummy(new Vector2(width, height + 58));
        var draw = ImGui.GetWindowDrawList();

        var left = origin.X + 52;
        var right = origin.X + width - 52;
        var top = origin.Y + 8;
        var bottom = origin.Y + height;
        var maxBar = Math.Max(1000, rows.Max(r => Math.Max(Math.Max(r.Plan ?? 0, r.Set ?? 0), r.Actual ?? 0)));
        maxBar = (int)(Math.Ceiling(maxBar / 2000.0) * 2000);
        var running = 0;
        var totals = new List<(int cycle, int total, bool real)>();
        foreach (var r in rows)
        {
            if (!r.Rest) running += r.Expected ?? 0;
            totals.Add((r.Cycle, running, r.Rest || r.Final));
        }

        var maxTotal = Math.Max(running, record.ReportHighest ?? 0);
        maxTotal = Math.Max(10000, (int)(Math.Ceiling(maxTotal / 10000.0) * 10000));

        var muted = ImGui.GetColorU32(Muted);
        var grid = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.08f));
        for (var i = 0; i <= 4; i++)
        {
            var y = bottom - (bottom - top) * i / 4f;
            draw.AddLine(new Vector2(left, y), new Vector2(right, y), grid);
            var lv = $"{maxBar * i / 4:N0}";
            draw.AddText(new Vector2(left - ImGui.CalcTextSize(lv).X - 6, y - 7), muted, lv);
            var rv = $"{maxTotal * i / 4 / 1000}k";
            draw.AddText(new Vector2(right + 6, y - 7), muted, rv);
        }

        var slot = (right - left) / 7f;
        var barW = Math.Min(16f, slot / 4.5f);
        Vector2? prev = null;
        foreach (var r in rows)
        {
            var cx = left + slot * (r.Cycle + 0.5f);
            var label = $"{r.Cycle + 1}";
            draw.AddText(new Vector2(cx - ImGui.CalcTextSize(label).X / 2, bottom + 4), r.Today ? ImGui.GetColorU32(Accent) : muted, label);
            var day = DayName(r.Cycle)[..3];
            draw.AddText(new Vector2(cx - ImGui.CalcTextSize(day).X / 2, bottom + 18), muted, day);
            if (r.Rest)
            {
                var t = "rest";
                draw.AddText(new Vector2(cx - ImGui.CalcTextSize(t).X / 2, bottom - 20), muted, t);
            }
            else
            {
                Bar(draw, cx - barW * 1.5f - 2, barW, r.Plan, PlanColor, maxBar, top, bottom);
                Bar(draw, cx - barW * 0.5f, barW, r.Set, SetColor, maxBar, top, bottom);
                Bar(draw, cx + barW * 0.5f + 2, barW, r.Actual, ActualColor, maxBar, top, bottom);
            }

            var tot = totals[r.Cycle];
            var p = new Vector2(cx, bottom - (bottom - top) * tot.total / (float)maxTotal);
            if (prev is { } pp)
            {
                var col = ImGui.GetColorU32(new Vector4(1, 1, 1, tot.real ? 0.85f : 0.45f));
                if (tot.real) draw.AddLine(pp, p, col, 2f);
                else DashedLine(draw, pp, p, col);
            }

            draw.AddCircleFilled(p, 3f, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.9f)));
            prev = p;

            if (ImGui.IsMouseHoveringRect(new Vector2(cx - slot / 2, top), new Vector2(cx + slot / 2, bottom + 30)))
            {
                ImGui.SetTooltip(r.Rest
                    ? $"Cycle {r.Cycle + 1}: rest\nSeason so far: {tot.total:N0}"
                    : $"Cycle {r.Cycle + 1} ({DayName(r.Cycle)})\nPlan: {r.Plan?.ToString("N0") ?? "-"}\nSet agenda: {r.Set?.ToString("N0") ?? "-"}\nActual: {r.Actual?.ToString("N0") ?? "-"}{(r.Today && r.Actual != null ? " so far" : string.Empty)}\nSeason total by then: {tot.total:N0}{(tot.real ? string.Empty : " (projected)")}");
            }
        }

        if (record.ReportHighest is { } best)
        {
            var y = bottom - (bottom - top) * best / (float)maxTotal;
            var gold = ImGui.GetColorU32(new Vector4(0.95f, 0.8f, 0.3f, 0.8f));
            DashedLine(draw, new Vector2(left, y), new Vector2(right, y), gold);
            draw.AddText(new Vector2(left + 4, y - 16), gold, $"best week {best:N0}");
        }

        // Legend.
        var lx = left;
        foreach (var (name, col) in new[] { ("Plan", PlanColor), ("Set agenda", SetColor), ("Actual", ActualColor) })
        {
            draw.AddRectFilled(new Vector2(lx, origin.Y + height + 44), new Vector2(lx + 10, origin.Y + height + 54), ImGui.GetColorU32(col));
            draw.AddText(new Vector2(lx + 14, origin.Y + height + 42), muted, name);
            lx += ImGui.CalcTextSize(name).X + 34;
        }

        draw.AddLine(new Vector2(lx, origin.Y + height + 49), new Vector2(lx + 14, origin.Y + height + 49), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.85f)), 2f);
        draw.AddText(new Vector2(lx + 18, origin.Y + height + 42), muted, "Season total (right axis)");
    }

    private static void Bar(ImDrawListPtr draw, float x, float w, int? value, Vector4 color, int max, float top, float bottom)
    {
        if (value is not { } v || v <= 0) return;
        var h = (bottom - top) * Math.Min(1f, v / (float)max);
        draw.AddRectFilled(new Vector2(x, bottom - h), new Vector2(x + w, bottom), ImGui.GetColorU32(color), 2f);
    }

    private static void DashedLine(ImDrawListPtr draw, Vector2 a, Vector2 b, uint color)
    {
        var length = Vector2.Distance(a, b);
        if (length < 1) return;
        var dir = (b - a) / length;
        for (var d = 0f; d < length; d += 10f)
            draw.AddLine(a + dir * d, a + dir * Math.Min(d + 6f, length), color, 1.5f);
    }
}
