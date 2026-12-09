using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace EasyEdaLoaderPlusSetup {
  /// <summary>One Altium Designer installation that extensions can be installed into.</summary>
  public sealed class AltiumInstallation {
    public const string PluginFolderName = "EasyEDA-Loader-Plus";
    public const string PluginHrid = "EasyEDA-Loader-Plus";
    public const string PluginGuid = "3F6C2A57-8E1B-4C55-9F0B-6D2E8B1E4A21";
    public const string PluginVersionGuid = "A9D47E30-2B6F-4F7A-8C0E-51C6F2D9B7E4";

    private const string ProgramDataRoot = @"C:\ProgramData\Altium";

    /// <summary>Folder such as C:\ProgramData\Altium\Altium Designer {GUID}.</summary>
    public string DataFolder { get; private set; }

    /// <summary>Friendly name, e.g. "Altium Designer 26.1.1".</summary>
    public string DisplayName { get; private set; }

    public string ExtensionsFolder => Path.Combine(DataFolder, "Extensions");
    public string PluginFolder => Path.Combine(ExtensionsFolder, PluginFolderName);
    public string RegistryFile => Path.Combine(ExtensionsFolder, "ExtensionsRegistry.xml");
    public bool IsInstalled => File.Exists(Path.Combine(PluginFolder, PluginHrid + ".dll"));

    public override string ToString() =>
        IsInstalled ? DisplayName + "   (installed)" : DisplayName;

    /// <summary>Finds every Altium Designer installation that has an Extensions folder.</summary>
    public static List<AltiumInstallation> FindAll() {
      var result = new List<AltiumInstallation>();
      string root = Environment.ExpandEnvironmentVariables(@"%ProgramData%\Altium");
      if (!Directory.Exists(root)) {
        root = ProgramDataRoot;
      }
      if (!Directory.Exists(root)) {
        return result;
      }
      foreach (string dir in Directory.GetDirectories(root, "Altium Designer {*}")) {
        if (dir.EndsWith("_Security", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(Path.Combine(dir, "Extensions"))) {
          continue;
        }
        result.Add(new AltiumInstallation {
          DataFolder = dir,
          DisplayName = FriendlyName(Path.GetFileName(dir)),
        });
      }
      return result.OrderByDescending(i => i.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the version Altium records in the registry for this installation.</summary>
    private static string FriendlyName(string folderName) {
      foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
        try {
          using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
          using (var key = hklm.OpenSubKey(@"SOFTWARE\Altium\Builds\" + folderName)) {
            if (key == null) {
              continue;
            }
            string version = key.GetValue("Version") as string ?? key.GetValue("ProductVersion") as string;
            string path = key.GetValue("ProgramsInstallPath") as string;
            if (!string.IsNullOrEmpty(version)) {
              return "Altium Designer " + version;
            }
            if (!string.IsNullOrEmpty(path)) {
              return "Altium Designer (" + path.TrimEnd('\\') + ")";
            }
          }
        } catch (Exception) {
          // Registry access is best effort; fall back to the folder name.
        }
      }
      return folderName;
    }

    /// <summary>True when Altium Designer (X2.exe) is running.</summary>
    public static bool AltiumIsRunning() {
      try {
        return Process.GetProcessesByName("X2").Length > 0;
      } catch (Exception) {
        return false;
      }
    }

    /// <summary>Copies the plugin files and registers the extension.</summary>
    public void Install(IReadOnlyDictionary<string, byte[]> files, string version) {
      Directory.CreateDirectory(PluginFolder);
      foreach (var file in files) {
        string target = Path.Combine(PluginFolder, file.Key);
        string temp = target + ".new";
        File.WriteAllBytes(temp, file.Value);
        if (File.Exists(target)) {
          File.Delete(target);
        }
        File.Move(temp, target);
      }
      UpdateRegistry(add: true, version: version);
    }

    /// <summary>Unregisters the extension and removes its files.</summary>
    public void Uninstall() {
      UpdateRegistry(add: false, version: null);
      if (Directory.Exists(PluginFolder)) {
        Directory.Delete(PluginFolder, recursive: true);
      }
    }

    private void UpdateRegistry(bool add, string version) {
      if (!File.Exists(RegistryFile)) {
        if (!add) {
          return;
        }
        File.WriteAllText(RegistryFile, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Extensions />\r\n",
                          new UTF8Encoding(false));
      }
      File.Copy(RegistryFile, RegistryFile + ".bak", overwrite: true);

      var xml = new XmlDocument { PreserveWhitespace = false };
      xml.Load(RegistryFile);
      var rootElement = xml.DocumentElement;
      foreach (XmlElement existing in rootElement.SelectNodes("Item[@HRID='" + PluginHrid + "']")) {
        rootElement.RemoveChild(existing);
      }

      if (add) {
        string oleDate = (DateTime.Today - new DateTime(1899, 12, 30)).TotalDays
            .ToString("F7", System.Globalization.CultureInfo.InvariantCulture);
        var item = xml.CreateElement("Item");
        item.SetAttribute("HRID", PluginHrid);
        item.SetAttribute("Guid", PluginGuid);
        void Add(string name, string value) {
          var element = xml.CreateElement(name);
          element.InnerText = value;
          item.AppendChild(element);
        }
        Add("Path", PluginFolder);
        Add("Status", "0");
        Add("VaultGuid", "");
        Add("CreatedBy", "EasyEDA Loader+");
        Add("CategoryGuid", "793A1F67-0B22-4E01-A5DE-3176A1E8C60D");
        Add("CategoryName", "");
        Add("ReadMe", "");
        Add("Help", "");
        Add("Requirements", "");
        Add("Title", "EasyEDA Loader+");
        Add("ShortDescription", "Load JLCPCB/LCSC parts from EasyEDA");
        Add("LongDescription",
            "Search JLCPCB/LCSC parts (including a resistor/capacitor parametric search) and add the " +
            "symbol, footprint and 3D model to an Altium library.");
        Add("SmallImage", "");
        Add("LargeImage", "");
        Add("Version", version);
        Add("VersionGuid", PluginVersionGuid);
        Add("ReleasedDate", oleDate);
        Add("ReleaseNotes", "");
        Add("DateInstalled", oleDate);
        var platforms = xml.CreateElement("PlatformVersions");
        foreach (string name in new[] { "DXP", "EDP", "MaxDXP", "MaxEDP" }) {
          var element = xml.CreateElement(name);
          element.SetAttribute("BuildNumber", name.StartsWith("Max") ? "0.0.0.0" : "1.0.16.41");
          platforms.AppendChild(element);
        }
        item.AppendChild(platforms);
        rootElement.AppendChild(item);
      }

      var settings = new XmlWriterSettings {
        Indent = true,
        IndentChars = "  ",
        Encoding = new UTF8Encoding(false),
      };
      string temp = RegistryFile + ".new";
      using (var writer = XmlWriter.Create(temp, settings)) {
        xml.Save(writer);
      }
      File.Copy(temp, RegistryFile, overwrite: true);
      File.Delete(temp);
    }
  }
}
