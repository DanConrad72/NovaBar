using System.Text.Json;
using System.Text.Json.Serialization;

namespace NovaBar;

public sealed class PinnedApp
{
    public string Path { get; set; } = "";
    public string? Args { get; set; }
    public string? Name { get; set; }
}

public sealed class EventItem
{
    public string Title { get; set; } = "";
    /// <summary>"15:10" or "3:10 PM".</summary>
    public string Time { get; set; } = "";
    /// <summary>e.g. ["Mon","Wed"], "weekdays", "weekends". Empty/null = every day. Ignored when Date is set.</summary>
    public List<string>? Days { get; set; }
    /// <summary>Optional one-off date, "2026-12-24".</summary>
    public string? Date { get; set; }
}

public sealed class WidgetEntry
{
    public string Id { get; set; } = "";
    public bool Visible { get; set; } = true;
}

public sealed class Config
{
    public static readonly (string Id, string Label)[] AllWidgets =
    {
        ("launcher", "Start button"),
        ("desktops", "Virtual desktops"),
        ("ai", "Claude usage"),
        ("system", "System monitor"),
        ("network", "Network speed"),
        ("apps", "Apps"),
        ("media", "Now playing"),
        ("schedule", "Schedule"),
        ("battery", "Battery"),
        ("quick", "Wi-Fi · Bluetooth · Volume"),
        ("tray", "Tray button"),
        ("clock", "Clock"),
    };

    public static readonly string[] AccentPresets = { "#7FB2FF", "#B48CFF", "#FF7AB6", "#FFA94D", "#5BE49B", "#F4F5F6" };

    // layout & content
    public List<WidgetEntry> Widgets { get; set; } = new();
    public List<PinnedApp> Pinned { get; set; } = new();
    public List<EventItem> Events { get; set; } = new();

    // appearance
    /// <summary>Dock background opacity, 0.15 (very see-through) … 1 (solid).</summary>
    public double BackgroundOpacity { get; set; } = 0.55;
    public bool Blur { get; set; } = true;
    public double Scale { get; set; } = 1.0;
    public double CornerRadius { get; set; } = 22;
    public string AccentColor { get; set; } = "#7FB2FF";
    /// <summary>App icons grow under the mouse (their neighbours a little), and the dock widens with them.</summary>
    public bool MagnifyApps { get; set; } = true;
    /// <summary>How big the app icon under the mouse gets: 1.1 … 1.8 times its size.</summary>
    public double MagnifySize { get; set; } = 1.5;

    // behavior
    public bool HideWindowsTaskbar { get; set; } = true;
    public bool ReserveScreenSpace { get; set; } = true;
    public bool SmartAlerts { get; set; } = true;
    public bool Use24HourClock { get; set; } = false;
    /// <summary>Windows Efficiency mode + low priority, so NovaBar never competes with games/apps.</summary>
    public bool EfficiencyMode { get; set; } = true;

    // desktop icons
    /// <summary>Tidy desktop lines the groups up from the right edge instead of the left.</summary>
    public bool DesktopRightSide { get; set; }
    /// <summary>Re-tidy automatically when icons are added to / removed from the desktop.</summary>
    public bool DesktopAutoTidy { get; set; }

    // desktop drawer (side tray with the desktop icons)
    public bool DrawerEnabled { get; set; } = true;
    /// <summary>A tiny pixel wizard that walks along the top of the dock.</summary>
    public bool PetEnabled { get; set; } = true;
    /// <summary>The wizard's owl, perched on his hat.</summary>
    public bool PetOwl { get; set; } = true;
    /// <summary>The wizard is locked in his cage (bottom-left corner). Older versions only; see <see cref="PetCagedWho"/>.</summary>
    public bool PetCaged { get; set; }
    /// <summary>Which pet is locked in the cage: "wizard", "girl", "boy", or empty.</summary>
    public string PetCagedWho { get; set; } = "";
    /// <summary>The sister: one of two kids who walk the dock together (and with the wizard).</summary>
    public bool PetGirl { get; set; } = true;
    /// <summary>The brother: the other kid.</summary>
    public bool PetBoy { get; set; } = true;
    /// <summary>Claude, a little terracotta critter: double-click it to open the Claude app.</summary>
    public bool PetClaude { get; set; } = true;
    /// <summary>The pets' cage in the bottom-left corner. Off: no cage (and nobody locked in).</summary>
    public bool PetCage { get; set; } = true;
    /// <summary>Older versions: one switch for both kids. Turned off there, both stay off.</summary>
    public bool PetKids { get; set; } = true;

    /// <summary>A big clock on the desktop, over the wallpaper and under your windows.</summary>
    public bool DesktopClock { get; set; } = true;
    /// <summary>"top" (top centre), "center", "topleft" or "topright".</summary>
    public string DesktopClockPosition { get; set; } = "top";
    /// <summary>Height of the digits, in DIPs.</summary>
    public double DesktopClockSize { get; set; } = 240;
    public bool DesktopClockSeconds { get; set; }
    /// <summary>"weekday" (SATURDAY / 28 MARCH, 2020. / - 10:23 PM -) or "time" (big digits with the date under them).</summary>
    public string DesktopClockStyle { get; set; } = "weekday";
    /// <summary>A font installed on this PC; empty means a thin font that comes with Windows.</summary>
    public string DesktopClockFont { get; set; } = "";
    public bool DrawerRightSide { get; set; }
    /// <summary>Where the tab sits along the screen edge: 0 = top, 1 = bottom.</summary>
    public double DrawerTabY { get; set; } = 0.3;
    /// <summary>Turns off Explorer's normal desktop icons while the drawer holds them (restored when NovaBar exits).</summary>
    public bool DrawerHideDesktopIcons { get; set; } = true;
    /// <summary>Pinned to the top of the drawer: desktop items or any file/folder.</summary>
    public List<string> DrawerFavorites { get; set; } = new();
    /// <summary>Groups you made, shown before the automatic ones.</summary>
    public List<string> DrawerCustomGroups { get; set; } = new();
    /// <summary>Icons you moved to another group: path → group.</summary>
    public Dictionary<string, string> DrawerGroupOf { get; set; } = new();
    /// <summary>Your names for the automatic groups: built-in name → your name.</summary>
    public Dictionary<string, string> DrawerRenames { get; set; } = new();
    /// <summary>Folded drawer sections.</summary>
    public List<string> DrawerCollapsed { get; set; } = new();
    public bool DrawerNotesOpen { get; set; } = true;

    // screen mirroring (watch this PC's screen on a phone; off until you press Start)
    /// <summary>"smooth" (more frames, smaller picture), "balanced" or "sharp" (full size, fewer frames).</summary>
    public string MirrorQuality { get; set; } = "balanced";
    /// <summary>"toPhone" (this PC's screen on a phone, by QR code) or "toPc" (an Android phone's screen on this PC,
    /// through Windows' Wireless Display app).</summary>
    public string MirrorDirection { get; set; } = "toPhone";
    /// <summary>Mirroring stops by itself after this many minutes: 15, 30, 60 or 120.</summary>
    public int MirrorMinutes { get; set; } = 30;

    /// <summary>Double-click a file with the mouse wheel (Explorer, desktop or drawer) to convert it to another type.</summary>
    public bool FileConverter { get; set; } = true;

    // Claude usage
    /// <summary>Background refresh; NovaBar also refreshes right away while Claude Code is being used.</summary>
    public int AiRefreshMinutes { get; set; } = 1;
    /// <summary>Settings format version, for one-time upgrades of old defaults.</summary>
    public int Version { get; set; }
    /// <summary>Optional: folder holding Claude Code's .credentials.json (default %USERPROFILE%\.claude).</summary>
    public string? ClaudeConfigDir { get; set; }
    /// <summary>Usage alerts already shown: "Session"/"Weekly" → reset time of the limit window they were shown for.</summary>
    public Dictionary<string, DateTime> AiAlerted { get; set; } = new();

    // weather (free open-meteo.com API, only used when both are set)
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string TemperatureUnit { get; set; } = "celsius";

    [JsonIgnore] public static string Dir { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovaBar");
    [JsonIgnore] public static string FilePath => System.IO.Path.Combine(Dir, "config.json");

    public bool IsVisible(string id) => Widgets.FirstOrDefault(w => w.Id == id)?.Visible ?? true;

    /// <summary>Makes sure every widget appears exactly once, in a sensible order.</summary>
    public void Normalize()
    {
        var known = AllWidgets.Select(w => w.Id).ToHashSet();
        var seen = new HashSet<string>();
        Widgets = Widgets.Where(w => known.Contains(w.Id) && seen.Add(w.Id)).ToList();
        for (int i = 0; i < AllWidgets.Length; i++)
        {
            var id = AllWidgets[i].Id;
            if (seen.Contains(id)) continue;
            // a new widget goes right after the one it follows by default (wherever you've moved that one),
            // otherwise near its default position
            int after = i > 0 ? Widgets.FindIndex(w => w.Id == AllWidgets[i - 1].Id) : -1;
            int at = after >= 0 ? after + 1 : Math.Min(i, Widgets.Count);
            Widgets.Insert(at, new WidgetEntry { Id = id, Visible = true });
            seen.Add(id);
        }
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0.15, 1);
        Scale = Math.Clamp(Scale, 0.75, 1.4);
        CornerRadius = Math.Clamp(CornerRadius, 6, 30);
        if (Version < 2)
        {
            if (AiRefreshMinutes == 5) AiRefreshMinutes = 1; // old default → near real time
            Version = 2;
        }
        AiRefreshMinutes = Math.Clamp(AiRefreshMinutes, 1, 60);
        if (MirrorQuality is not ("smooth" or "balanced" or "sharp")) MirrorQuality = "balanced";
        if (MirrorMinutes is not (15 or 30 or 60 or 120)) MirrorMinutes = 30;
        if (MirrorDirection is not ("toPhone" or "toPc")) MirrorDirection = "toPhone";
        DrawerFavorites ??= new();
        DrawerCustomGroups ??= new();
        DrawerGroupOf ??= new();
        DrawerRenames ??= new();
        DrawerCollapsed ??= new();
        AiAlerted ??= new();
    }

    public static Config Load()
    {
        Config? cfg = null;
        try
        {
            if (File.Exists(FilePath))
                cfg = JsonSerializer.Deserialize(File.ReadAllText(FilePath), ConfigJson.Default.Config);
        }
        catch (Exception ex) { App.Log("config load: " + ex.Message); }

        if (cfg == null)
        {
            cfg = CreateDefault();
            cfg.Normalize();
            cfg.Save();
        }
        int version = cfg.Version;
        cfg.Normalize();
        if (cfg.Version != version) cfg.Save(); // remember one-time upgrades
        return cfg;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, ConfigJson.Default.Config));
        }
        catch (Exception ex) { App.Log("config save: " + ex.Message); }
    }

    static Config CreateDefault()
    {
        var c = new Config();
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] candidates =
        {
            System.IO.Path.Combine(win, "explorer.exe"),
            System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
            System.IO.Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
            System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
            System.IO.Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"),
            System.IO.Path.Combine(pf, @"Microsoft VS Code\Code.exe"),
            System.IO.Path.Combine(local, @"Programs\cursor\Cursor.exe"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Telegram Desktop\Telegram.exe"),
            System.IO.Path.Combine(pf86, @"Steam\steam.exe"),
        };
        bool haveBrowser = false;
        foreach (var p in candidates)
        {
            if (!File.Exists(p)) continue;
            bool isBrowser = p.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase) || p.EndsWith("msedge.exe", StringComparison.OrdinalIgnoreCase);
            if (isBrowser && haveBrowser) continue;
            haveBrowser |= isBrowser;
            c.Pinned.Add(new PinnedApp { Path = p });
        }
        c.Events.Add(new EventItem { Title = "Stretch & water break", Time = "15:00" });
        // The Claude usage widget only means something to Claude Code users: start with it hidden elsewhere
        // (only checks that the folder exists; it can be turned on in Customize → Layout).
        string claudeDir = System.IO.Path.GetDirectoryName(ClaudeUsage.CredentialsPath(null))!;
        if (!Directory.Exists(claudeDir)) c.Widgets.Add(new WidgetEntry { Id = "ai", Visible = false });
        return c;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(Config))]
internal partial class ConfigJson : JsonSerializerContext { }
