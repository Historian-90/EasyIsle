using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using Dalamud.Game;
using Dalamud.Game.Command;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using EasyIsle.Windows;
using Lumina.Excel.Sheets;

namespace EasyIsle;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;

    private const string Command = "/easyisle";
    private const string ShortCommand = "/ei";

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public Configuration Configuration { get; }
    public IslandReader Reader { get; }
    public IslandSnapshot? Snapshot { get; private set; }
    public string? ReadError { get; private set; }

    private HashSet<uint>? gatherable;

    /// <summary>MJIItemPouch rows you can gather yourself (from the MJIGatheringItem sheet).</summary>
    public HashSet<uint> Gatherable
    {
        get
        {
            if (gatherable != null) return gatherable;
            var items = DataManager.GetExcelSheet<MJIGatheringItem>().Select(g => g.Item.RowId).Where(i => i != 0).ToHashSet();
            gatherable = DataManager.GetExcelSheet<MJIItemPouch>().Where(p => items.Contains(p.Item.RowId)).Select(p => p.RowId).ToHashSet();
            return gatherable;
        }
    }

    private const uint DefaultIslandTerritory = 1055;
    private List<WeatherChance>? islandWeather;
    private uint islandMap;

    private uint IslandTerritory => Configuration.IslandTerritory != 0 ? Configuration.IslandTerritory : DefaultIslandTerritory;

    /// <summary>The island's weathers and their chances (from its WeatherRate row).</summary>
    public IReadOnlyList<WeatherChance> IslandWeather
    {
        get
        {
            if (islandWeather != null) return islandWeather;
            var list = new List<WeatherChance>();
            try
            {
                if (DataManager.GetExcelSheet<TerritoryType>().TryGetRow(IslandTerritory, out var t))
                {
                    islandMap = t.Map.RowId;
                    var english = DataManager.GetExcelSheet<Weather>(ClientLanguage.English);
                    var rate = t.WeatherRate.Value;
                    for (var i = 0; i < rate.Weather.Count && i < rate.Rate.Count; i++)
                    {
                        var w = rate.Weather[i];
                        if (w.RowId == 0 || rate.Rate[i] == 0) continue;
                        var en = english.TryGetRow(w.RowId, out var e) ? e.Name.ExtractText() : string.Empty;
                        list.Add(new WeatherChance(w.RowId, w.Value.Name.ExtractText(), en, rate.Rate[i], w.Value.Icon));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Couldn't read the island's weather");
            }

            islandWeather = list;
            return list;
        }
    }

    /// <summary>
    /// Puts the game's map flag on a spot of the island and opens the map. Nothing else.
    /// Cave spots go on the Cave System map once it's been seen (see LearnCaveMap); until then the
    /// surface map, and the returned note says how to fix that.
    /// </summary>
    public string? FlagOnMap(float x, float y, bool cave = false)
    {
        try
        {
            _ = IslandWeather;
            if (islandMap == 0) return "The island map isn't loaded.";
            var map = islandMap;
            string? note = null;
            if (cave)
            {
                if (Configuration.IslandCaveMap != 0) map = Configuration.IslandCaveMap;
                else note = "Flagged on the surface map: open the map and switch it to Cave System once, then press Map again.";
            }

            GameGui.OpenMapWithMapLink(new MapLinkPayload(IslandTerritory, map, x, y));
            return note;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't open the map");
            return "Couldn't open the map: " + ex.Message;
        }
    }

    /// <summary>
    /// The island has two maps in the same zone (Surface Terrain and Cave System). The game's data
    /// doesn't say which row is the cave, so watch the map window: any other island map shown there
    /// (switching floors, or the map following you into the cave) is the cave map.
    /// </summary>
    private unsafe void LearnCaveMap()
    {
        _ = IslandWeather;
        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap.Instance();
        if (agent == null || islandMap == 0) return;
        foreach (var (territory, map) in new[] { (agent->SelectedTerritoryId, agent->SelectedMapId), (agent->CurrentTerritoryId, agent->CurrentMapId) })
        {
            if (territory != IslandTerritory || map == 0 || map == islandMap || map == Configuration.IslandCaveMap) continue;
            Configuration.IslandCaveMap = map;
            Configuration.Save();
            Log.Information($"Island cave map is {map}");
        }
    }

    private readonly WindowSystem windowSystem = new("EasyIsle");
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Reader = new IslandReader(Configuration);

        mainWindow = new MainWindow(this);
        windowSystem.AddWindow(mainWindow);
        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.Toggle;

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open EasyIsle, the Island Sanctuary workshop planner. Short form: /ei",
        });
        CommandManager.AddHandler(ShortCommand, new CommandInfo(OnCommand) { ShowInHelp = false });
    }

    public void Dispose()
    {
        CommandManager.RemoveHandler(Command);
        CommandManager.RemoveHandler(ShortCommand);
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.Toggle;
        windowSystem.RemoveAllWindows();
    }

    private void OnCommand(string command, string args) => mainWindow.Toggle();

    /// <summary>Reads the island now. Called from the UI (game thread).</summary>
    public void Refresh()
    {
        try
        {
            Snapshot = Reader.Read();
            ReadError = null;
            if (Snapshot.OnIsland && ClientState.TerritoryType != 0 && ClientState.TerritoryType != Configuration.IslandTerritory)
            {
                Configuration.IslandTerritory = ClientState.TerritoryType;
                islandWeather = null;
                Configuration.Save();
            }

            if (Snapshot.OnIsland) LearnCaveMap();
            ProbeEarningsWindow(Snapshot);

            Replan();
        }
        catch (Exception ex)
        {
            ReadError = ex.Message;
            Log.Error(ex, "Couldn't read island data");
        }
    }

    /// <summary>
    /// While the Tactful Taskmaster's Earnings Report is open, keep a raw copy of what it shows
    /// (values and texts) so its layout can be learned; the last copy rides along in snapshots.
    /// </summary>
    private unsafe void ProbeEarningsWindow(IslandSnapshot snap)
    {
        try
        {
            var ptr = GameGui.GetAddonByName("MJICraftSales");
            if (!ptr.IsNull && ptr.IsVisible)
            {
                var unit = (FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ptr.Address;
                var dump = new AddonDump { Name = "MJICraftSales" };
                for (var i = 0; i < unit->AtkValuesCount; i++)
                {
                    var v = unit->AtkValues[i];
                    var text = v.Type switch
                    {
                        FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int => v.Int.ToString(),
                        FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.UInt => v.UInt.ToString(),
                        FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Bool => v.Byte != 0 ? "true" : "false",
                        FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String or FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.ManagedString or FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String8
                            => v.String.HasValue ? Dalamud.Game.Text.SeStringHandling.SeString.Parse(v.String.Value).TextValue : string.Empty,
                        _ => string.Empty,
                    };
                    dump.Values.Add($"{i}:{v.Type}:{text}");
                }

                CollectTexts(&unit->UldManager, dump.Texts, 0);
                Configuration.LastEarningsWindow = dump;
                if (dump.Texts.Count > 22) Configuration.LastEarningsWithRows = dump;
                ReadEarnings(unit, snap);
            }

            // Also note which island windows are open, in case the report goes by another name.
            var stage = FFXIVClientStructs.FFXIV.Component.GUI.AtkStage.Instance();
            if (stage != null && stage->RaptureAtkUnitManager != null)
            {
                var list = stage->RaptureAtkUnitManager->AtkUnitManager.AllLoadedUnitsList;
                for (var i = 0; i < list.Count; i++)
                {
                    var u = list.Entries[i].Value;
                    if (u == null || !u->IsVisible) continue;
                    var name = u->NameString;
                    if (name.StartsWith("MJI", StringComparison.Ordinal) && !Configuration.SeenIslandWindows.Contains(name))
                    {
                        Configuration.SeenIslandWindows.Add(name);
                        Configuration.Save();
                    }
                }
            }

            snap.EarningsWindow = Configuration.LastEarningsWindow;
            snap.EarningsWithRows = Configuration.LastEarningsWithRows;
            snap.SeenIslandWindows = Configuration.SeenIslandWindows.ToList();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't read the Earnings Report window");
        }
    }

    /// <summary>
    /// The Earnings Report (MJICraftSales), as learned from CJ's 12/2 dump:
    /// AtkValues[1] current season, [2] previous season, [3] highest recorded (UInt);
    /// the shown cycle's total and product rows follow (see below).
    /// </summary>
    private unsafe void ReadEarnings(FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase* unit, IslandSnapshot snap)
    {
        if (unit->AtkValuesCount < 4) return;
        var seasonStart = IslandReader.SeasonStartUtc(DateTime.UtcNow);
        var record = PerformanceLog.Season(Configuration.Seasons, seasonStart.ToString("yyyy-MM-dd"));
        var changed = false;

        int? Value(int i) => unit->AtkValues[i].Type is FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.UInt or FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int
            ? (int)unit->AtkValues[i].UInt : null;
        var current = Value(1);
        var previous = Value(2);
        var highest = Value(3);
        if (current != null && record.ReportCurrent != current) { record.ReportCurrent = current; changed = true; }
        if (previous != null && record.ReportPrevious != previous) { record.ReportPrevious = previous; changed = true; }
        if (highest != null && record.ReportHighest != highest) { record.ReportHighest = highest; changed = true; }

        // Last season's final figure belongs to last season's record too.
        if (previous is { } prev && prev > 0)
        {
            var last = PerformanceLog.Season(Configuration.Seasons, seasonStart.AddDays(-7).ToString("yyyy-MM-dd"));
            if (last.ReportCurrent != prev) { last.ReportCurrent = prev; changed = true; }
            if (highest != null && last.ReportHighest == null) { last.ReportHighest = highest; changed = true; }
        }

        // The cycle the report is showing. The "Cycle N Total:" label (node 36) and its number
        // (node 37) are what the player sees, so they win. AtkValues back them up: [4] cycle total,
        // [5] cycle index (0-based: "Cycle 4" is 3), [6] product rows; then per row i: [7+i] craft id,
        // [107+i] icon, [207+i] name, [307+i] quantity, [407+i] value, [507+i] value change (Int).
        int? cycleNo = null;
        int? cycleTotal = null;
        var label = unit->GetTextNodeById(36);
        var totalNode = unit->GetTextNodeById(37);
        if (label != null && totalNode != null
            && int.TryParse(new string(label->NodeText.ToString().Where(char.IsDigit).ToArray()), out var n)
            && int.TryParse(new string(totalNode->NodeText.ToString().Where(char.IsDigit).ToArray()), out var t))
        {
            cycleNo = n;
            cycleTotal = t;
        }

        if (cycleNo is not (>= 1 and <= 7) && Value(5) is { } index and >= 0 and <= 6)
        {
            cycleNo = index + 1;
            cycleTotal = Value(4);
        }

        // The rows must belong to the cycle on show: if the values disagree with the label, keep the total only.
        var rowsMatch = Value(5) is { } shown && shown + 1 == cycleNo && Value(4) == cycleTotal;

        if (cycleNo is >= 1 and <= 7 && cycleTotal is { } amount)
        {
            var c = cycleNo.Value - 1;
            var rest = snap.RestDays.Contains(c);
            if (c <= snap.CycleDay && !rest)
            {
                if (!record.Cycles.TryGetValue(c, out var cr)) record.Cycles[c] = cr = new CycleRecord();
                if (cr.Actual != amount) { cr.Actual = amount; changed = true; }

                var rows = rowsMatch ? Value(6) ?? 0 : 0;
                if (rows is > 0 and <= 100 && unit->AtkValuesCount > 507 + rows)
                {
                    var products = new List<SaleRow>();
                    for (var i = 0; i < rows; i++)
                    {
                        var craftId = Value(7 + i) ?? 0;
                        var name = snap.Crafts.FirstOrDefault(x => x.Id == craftId)?.Name;
                        if (name == null)
                        {
                            var sv = unit->AtkValues[207 + i];
                            name = sv.String.HasValue ? Dalamud.Game.Text.SeStringHandling.SeString.Parse(sv.String.Value).TextValue : $"#{craftId}";
                        }

                        products.Add(new SaleRow
                        {
                            Name = name,
                            Quantity = Value(307 + i) ?? 0,
                            Value = Value(407 + i) ?? 0,
                            ValueChange = unit->AtkValues[507 + i].Int,
                        });
                    }

                    var same = products.Count == cr.Products.Count
                               && products.Zip(cr.Products).All(p => p.First.Name == p.Second.Name && p.First.Quantity == p.Second.Quantity && p.First.Value == p.Second.Value);
                    if (!same) { cr.Products = products; changed = true; }
                }
            }
        }

        if (changed) Configuration.Save();
    }

    private static unsafe void CollectTexts(FFXIVClientStructs.FFXIV.Component.GUI.AtkUldManager* uld, List<string> texts, int depth)
    {
        if (uld == null || depth > 4) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null) continue;
            if (node->Type == FFXIVClientStructs.FFXIV.Component.GUI.NodeType.Text)
            {
                var t = (FFXIVClientStructs.FFXIV.Component.GUI.AtkTextNode*)node;
                var s = t->NodeText.ToString();
                if (s.Length > 0) texts.Add($"{depth}/{i}/{node->NodeId}{(node->IsVisible() ? string.Empty : " (hidden)")}: {s}");
            }
            else if ((int)node->Type >= 1000)
            {
                var comp = ((FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentNode*)node)->Component;
                if (comp != null) CollectTexts(&comp->UldManager, texts, depth + 1);
            }
        }
    }

    public WeekPlan? Week { get; private set; }
    public (List<GranaryAdvice> advice, List<RareStock> rares)? Granary { get; private set; }
    public CropPlan? Crops { get; private set; }
    public PastureAdvice? Pasture { get; private set; }
    public Dictionary<uint, Forecast> Forecasts { get; private set; } = [];
    public bool Planning { get; private set; }

    private string planSignature = string.Empty;
    private bool replanQueued;

    /// <summary>Re-plans the week in the background when anything that matters has changed.</summary>
    public void Replan(bool force = false)
    {
        var snap = Snapshot;
        if (snap == null) return;
        var signature = Signature(snap);
        if (!force && signature == planSignature) return;
        if (Planning)
        {
            replanQueued = true;
            return;
        }

        planSignature = signature;
        Planning = true;
        replanQueued = false;

        // Work on a private copy: the live snapshot shares dictionaries with the configuration.
        var copy = JsonSerializer.Deserialize<IslandSnapshot>(JsonSerializer.Serialize(snap))!;
        var options = new PlanOptions
        {
            AllowGathering = Configuration.AllowGathering,
            PrioritizeFavors = Configuration.PrioritizeFavors,
        };
        var gather = Gatherable;
        var feedChoice = Configuration.FeedPouchId != 0 ? Configuration.FeedPouchId : Configuration.FeedInUse;
        var savedWeek = Configuration.WeekLock;
        var savedCrops = new Dictionary<int, uint>(Configuration.CropLock);
        var savedPasture = new Dictionary<string, int>(Configuration.PastureLock);
        var season = IslandReader.SeasonStartUtc(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var optionKey = $"{Configuration.AllowGathering}|{Configuration.PrioritizeFavors}";
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var forecasts = WeekPlanner.Forecasts(copy);
                var savedOk = savedWeek != null && savedWeek.Season == season && savedWeek.CycleDay == copy.CycleDay && savedWeek.Options == optionKey;
                var week = new WeekPlanner(copy, options, gather, forecasts) { Saved = savedOk ? savedWeek : null }.Make();
                if (options.PrioritizeFavors && week.Days.Count > 0)
                {
                    var plain = new PlanOptions { AllowGathering = options.AllowGathering, PrioritizeFavors = false };
                    week.CowriesWithoutFavors = new WeekPlanner(copy, plain, gather, forecasts).Make().Total;
                }
                if (Planner.LastAnomaly is { } odd)
                {
                    Log.Warning($"Impossible craft value, counted as 0: {odd}");
                    week.Notes.Add("A craft's value came out impossible and was counted as 0 (details in /xllog). Please send a snapshot from Settings > Troubleshooting.");
                    Planner.LastAnomaly = null;
                }
                var crops = CropAdvisor.Advise(copy, week, feedChoice);
                var cropLock = CropAdvisor.ApplyLock(crops, savedCrops);
                var pasture = AnimalAdvisor.Advise(copy, week, savedPasture);
                Forecasts = forecasts;
                Week = week;
                Granary = GranaryAdvisor.Advise(copy, week);
                Crops = crops;
                Pasture = pasture;

                // Keep what was decided so the advice sits still.
                Framework.RunOnFrameworkThread(() =>
                {
                    if (!week.Kept && week.Days.Count > 0)
                        Configuration.WeekLock = new WeekLock { Season = season, CycleDay = copy.CycleDay, Options = optionKey, Cycles = week.Days.Select(d => d.Cycle).ToList(), Chains = week.Chains, RestAdvice = week.RestAdvice };
                    var record = PerformanceLog.Season(Configuration.Seasons, season);
                    PerformanceLog.RecordPlan(record, week);
                    record.RestCycles = copy.RestDays.Where(d => d < 7).Select(d => (int)d).ToList();
                    Configuration.CropLock = cropLock;
                    Configuration.PastureLock = pasture.Capture.Count + pasture.Release.Count > 0 ? pasture.Target : [];
                    Configuration.Save();
                });
            }
            catch (Exception ex)
            {
                Week = null;
                Log.Error(ex, "Week planner failed");
            }
            finally
            {
                Planning = false;
            }
        }).ContinueWith(_ =>
        {
            if (replanQueued) Framework.RunOnFrameworkThread(() => Replan());
        });
    }

    /// <summary>Drops the kept week plan and plans again from scratch.</summary>
    public void NewWeekPlan()
    {
        Configuration.WeekLock = null;
        Configuration.Save();
        Replan(true);
    }

    /// <summary>Drops the kept pasture advice and works out new advice.</summary>
    public void NewPasturePlan()
    {
        Configuration.PastureLock = [];
        Configuration.Save();
        Replan(true);
    }

    /// <summary>Drops the kept planting list and works out a new one.</summary>
    public void NewCropPlan()
    {
        Configuration.CropLock = [];
        Configuration.Save();
        Replan(true);
    }

    private string Signature(IslandSnapshot s)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(s.DemandValid).Append('|').Append(s.CycleDay).Append('|').Append(s.Groove).Append('|').Append(s.GrooveNextCycle).Append('|').Append(string.Join(';', s.SetAgendas.OrderBy(k => k.Key).Select(k => k.Key + ':' + string.Join('/', k.Value.Select(c => string.Join(',', c)))))).Append('|').Append(s.Rank).Append('|');
        sb.Append(string.Join(",", s.RestDays)).Append('|').Append(Configuration.AllowGathering).Append(Configuration.PrioritizeFavors).Append('|');
        foreach (var w in s.Workshops) sb.Append(w.Level).Append(w.UnderConstruction ? 'u' : 'b');
        foreach (var c in s.Crafts) sb.Append(c.SupplyLevel).Append(c.PopularityPercent);
        foreach (var p in s.Isleventory) sb.Append(p.Count).Append(',');
        foreach (var f in s.Favors) sb.Append(f.Delivered).Append(f.Scheduled);
        foreach (var e in s.Expeditions) sb.Append(e.ExpeditionId).Append(e.DaysRemaining);
        foreach (var d in s.Destinations) sb.Append(d.Unlocked ? 'y' : 'n');
        foreach (var f in s.FarmPlots) sb.Append(f.SeedRow).Append(':').Append(f.Yield).Append(f.CareHalted ? 'h' : '-').Append(f.UnderCare ? 'c' : '-');
        foreach (var a in s.Animals) sb.Append(a.Row).Append(',');
        sb.Append('|').Append(s.Animals.Count).Append('|').Append(Configuration.FeedPouchId).Append(Configuration.FeedInUse);
        foreach (var season in s.SupplyHistory) sb.Append(season.Key).Append(season.Value.Count);
        return sb.ToString();
    }

    public string SnapshotFolder => Path.Combine(PluginInterface.GetPluginConfigDirectory(), "snapshots");

    public string SnapshotJson() => Snapshot == null ? "{}" : JsonSerializer.Serialize(Snapshot, JsonOptions);

    /// <summary>Saves the current snapshot as a JSON file and returns its path.</summary>
    public string SaveSnapshot()
    {
        Directory.CreateDirectory(SnapshotFolder);
        var path = Path.Combine(SnapshotFolder, $"island-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, SnapshotJson());
        return path;
    }
}
