using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the editor remembers between starts.</summary>
public sealed class Settings
{
    public static readonly string UsualFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "OpenDMap", "settings.json");

    [JsonIgnore]
    public string File { get; private set; } = UsualFile;
    /// <summary>The client folders last opened, newest first.</summary>
    public List<string> Clients { get; set; } = [];
    /// <summary>The .odmap project files last opened or saved, newest first.</summary>
    public List<string> Projects { get; set; } = [];

    // the window
    public double Width { get; set; } = 1400;
    public double Height { get; set; } = 860;
    public bool Maximized { get; set; }
    /// <summary>Its corner in pixels of the screen. Null at the first start.</summary>
    public int? X { get; set; }
    public int? Y { get; set; }
    public MapLayers Layers { get; set; } = MapLayers.Pictures | MapLayers.Exits;
    public bool Moving { get; set; }
    public bool PlaySounds { get; set; }

    // MCP server & live AI bridge
    public bool McpEnabled { get; set; }
    public bool McpAllowEdits { get; set; } = true;
    public bool McpAllowExports { get; set; }

    // the tools
    public CellShape Shape { get; set; }
    public HeightMode Mode { get; set; }
    public int BrushSize { get; set; } = 1;
    public int HeightValue { get; set; } = 10;
    public int HeightStep { get; set; } = 10;
    public int GroundType { get; set; } = 1;
    // painting; sizes in cells, the rest in percent
    public PaintShape PaintShape { get; set; }
    public int PaintSize { get; set; } = 5;
    public int PaintSoft { get; set; } = 50;
    public int StampSoft { get; set; }
    public int PaintStrength { get; set; } = 100;
    public int PaintTolerance { get; set; } = 20;
    public bool PaintFine { get; set; }
    public bool PaintSquares { get; set; }
    public bool PaintStochastic { get; set; }
    public int PaintEdgeSize { get; set; } = 2;
    public bool PaintEdgeHard { get; set; } = true;
    public bool PaintEdgeOrganic { get; set; } = true;
    public CliffStyle PaintCliffStyle { get; set; } = CliffStyle.Rocky;
    public bool PaintSplineProps { get; set; }
    public int PaintSplineSpacing { get; set; } = 4;
    public bool WaterBlocks { get; set; } = true;
    public bool StampGround { get; set; } = true;
    public bool StampCells { get; set; } = true;
    public bool StampThings { get; set; } = true;
    public KitShape KitShape { get; set; }
    /// <summary>How wide the pictures of textures and things are.</summary>
    public double TileSize { get; set; } = TileGrid.UsualSide;
    /// <summary>What was painted with last, newest first, as <see cref="TexturePanel.KeyOf"/> gives it.</summary>
    public List<string> RecentTextures { get; set; } = [];
    /// <summary>What was placed last, newest first, as <see cref="LibraryPanel"/> gives it.</summary>
    public List<string> Recent { get; set; } = [];

    public static Settings Load(string file)
    {
        Settings? found = null;
        try
        {
            found = JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllBytes(file));
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is JsonException)
        {
            // the first start, or nothing worth keeping
        }
        found ??= new();
        found.Repair();
        found.File = file;
        return found;
    }

    /// <summary>Null may stand in the file, and numbers that no tool has.</summary>
    private void Repair()
    {
        (Clients, Projects, RecentTextures, Recent) = (Sound(Clients), Sound(Projects), Sound(RecentTextures), Sound(Recent));
        Shape = Known(Shape);
        Mode = Known(Mode);
        PaintShape = Known(PaintShape);
        PaintCliffStyle = Known(PaintCliffStyle);
        KitShape = Known(KitShape);
        Layers |= MapLayers.Water; // older files don't have it, and at the start all water is shown

        static List<string> Sound(List<string>? list) => [.. (list ?? []).Where(text => text is not null)];
        static T Known<T>(T value) where T : struct, Enum => Enum.IsDefined(value) ? value : default;
    }

    public void Opened(string folder)
    {
        PutFirst(Clients, folder, 8);
        Save();
    }

    public void OpenedProject(string file)
    {
        PutFirst(Projects, file, 8);
        Save();
    }

    /// <summary>For the lists of what was used last: moves this to the front, and drops the oldest if there are too many.</summary>
    public static void PutFirst(List<string> list, string used, int most)
    {
        list.RemoveAll(other => other.Equals(used, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, used);
        if (list.Count > most)
            list.RemoveRange(most, list.Count - most);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // only a convenience: the editor works without it
        }
    }
}
