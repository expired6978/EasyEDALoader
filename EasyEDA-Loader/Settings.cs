using System;
using System.IO;
using Newtonsoft.Json;

namespace EasyEDA_Loader {
  /// <summary>
  /// User settings, stored as JSON next to the libraries
  /// (Documents\AltiumEEPlus\settings.json by default). Missing or invalid files fall back to
  /// defaults, and a default file is written the first time so it is easy to find and edit.
  /// </summary>
  public sealed class Settings {
    private const string FileName = "settings.json";

    /// <summary>Folder that holds the schematic and PCB libraries.</summary>
    public string LibraryFolder { get; set; }

    /// <summary>Schematic library file name.</summary>
    public string SchLibName { get; set; } = "EasyEDAPlus.SchLib";

    /// <summary>PCB library file name.</summary>
    public string PcbLibName { get; set; } = "EasyEDAPlus.PcbLib";

    /// <summary>Use the _TEMPLATE_ symbols for passives, diodes and LEDs.</summary>
    public bool UseSymbolTemplates { get; set; } = true;

    /// <summary>Remembered dialog option: close the libraries after adding parts.</summary>
    public bool CloseDocumentsAfterAdding { get; set; }

    /// <summary>Remembered dialog option: place the last added part in the open schematic.</summary>
    public bool PlaceInSchematic { get; set; } = true;

    /// <summary>
    /// How parts are placed: "Cursor" attaches the part to the cursor using Altium's own place
    /// command (like the Place button in the SCH Library panel); "Click" asks for a location.
    /// </summary>
    public string PlacementMode { get; set; } = "Cursor";

    /// <summary>Whether the search window was maximized when last closed.</summary>
    public bool WindowMaximized { get; set; }

    [JsonIgnore]
    public string SchLibPath => Path.Combine(LibraryFolder, SchLibName);

    [JsonIgnore]
    public string PcbLibPath => Path.Combine(LibraryFolder, PcbLibName);

    [JsonIgnore]
    public string LogPath => Path.Combine(LibraryFolder, "import-errors.log");

    private static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                     PluginInfo.DefaultFolderName);

    private static string SettingsPath => Path.Combine(DefaultFolder, FileName);

    private static Settings _current;

    /// <summary>The current settings, loaded on first use.</summary>
    public static Settings Current => _current ??= Load();

    /// <summary>Re-reads the settings file so edits apply without restarting Altium.</summary>
    public static Settings Reload() => _current = Load();

    /// <summary>Loads the settings file, creating it with defaults when it does not exist.</summary>
    public static Settings Load() {
      Settings settings = null;
      try {
        if (File.Exists(SettingsPath)) {
          settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(SettingsPath));
        }
      } catch (Exception ex) {
        Log.Warn($"Could not read {SettingsPath}, using defaults: {ex.Message}");
      }

      settings ??= new Settings();
      if (string.IsNullOrWhiteSpace(settings.LibraryFolder)) {
        settings.LibraryFolder = DefaultFolder;
      }
      Directory.CreateDirectory(settings.LibraryFolder);
      if (!File.Exists(SettingsPath)) {
        settings.Save();
      }
      return settings;
    }

    /// <summary>Writes the settings file. Failures are logged, never thrown.</summary>
    public void Save() {
      try {
        Directory.CreateDirectory(DefaultFolder);
        File.WriteAllText(SettingsPath, JsonConvert.SerializeObject(this, Formatting.Indented));
      } catch (Exception ex) {
        Log.Warn($"Could not save {SettingsPath}: {ex.Message}");
      }
    }
  }
}
