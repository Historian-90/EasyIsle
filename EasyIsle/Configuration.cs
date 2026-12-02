using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace EasyIsle;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Last isleventory counts seen (MJIItemPouch row -> count), used when the game isn't showing them.</summary>
    public Dictionary<uint, int> LastIsleventory { get; set; } = [];

    public DateTime LastIsleventoryUtc { get; set; }

    /// <summary>Season start (yyyy-MM-dd, Tuesday reset) -> cycle (0-6) -> craft id -> supply/demand byte.</summary>
    public Dictionary<string, Dictionary<int, Dictionary<uint, int>>> SupplyHistory { get; set; } = [];

    /// <summary>Expedition areas as last seen in the granary window (unlocked ones only).</summary>
    public List<Destination> KnownDestinations { get; set; } = [];

    /// <summary>Seed item -> produce item, as the Cropland Management window shows them.</summary>
    public Dictionary<uint, uint> CropYields { get; set; } = [];

    /// <summary>Feed the pasture uses (isleventory row of the feed); 0 = let EasyIsle pick.</summary>
    public uint FeedPouchId { get; set; }

    /// <summary>Feed the caretakers were last seen using (from the Pasture Management window).</summary>
    public uint FeedInUse { get; set; }

    /// <summary>The island's TerritoryType row, seen while on the island (for map flags and weather).</summary>
    public uint IslandTerritory { get; set; }

    /// <summary>The island's Cave System map row, learned from the game's map window.</summary>
    public uint IslandCaveMap { get; set; }

    /// <summary>Keep reading the island every few seconds while the window is open.</summary>
    public bool AutoRefresh { get; set; } = true;

    /// <summary>The groove as the Isleworks agenda last showed it (the manager's own field reads wrong).</summary>
    public GrooveReading? LastGroove { get; set; }

    /// <summary>Agendas seen in the game this season: season start -> cycle -> chains per workshop.</summary>
    public string SetAgendaSeason { get; set; } = string.Empty;

    public Dictionary<int, List<List<uint>>> SetAgendas { get; set; } = [];

    /// <summary>Per season (start date): predictions and earnings, for the Performance page.</summary>
    public Dictionary<string, SeasonRecord> Seasons { get; set; } = [];

    /// <summary>The last raw look at the Earnings Report window.</summary>
    public AddonDump? LastEarningsWindow { get; set; }

    /// <summary>The last look at the report while it listed products (to learn the row layout).</summary>
    public AddonDump? LastEarningsWithRows { get; set; }

    /// <summary>Names of island windows seen open (to find the Earnings Report's name if it differs).</summary>
    public List<string> SeenIslandWindows { get; set; } = [];

    /// <summary>Today's week plan, kept so it doesn't change under you.</summary>
    public WeekLock? WeekLock { get; set; }

    /// <summary>Planting list (plot -> crop's isleventory row), kept until those plots are planted.</summary>
    public Dictionary<int, uint> CropLock { get; set; } = [];

    /// <summary>Target pasture (leavings pair -> count), kept until the captures and releases are done.</summary>
    public Dictionary<string, int> PastureLock { get; set; } = [];

    public bool AllowGathering { get; set; } = true;

    public bool PrioritizeFavors { get; set; }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

[Serializable]
public class GrooveReading
{
    public string Season { get; set; } = string.Empty;
    public int CycleDay { get; set; }
    public uint Groove { get; set; }

    /// <summary>Efficient crafts on that cycle's agenda that hadn't started yet.</summary>
    public int PendingToday { get; set; }
}
