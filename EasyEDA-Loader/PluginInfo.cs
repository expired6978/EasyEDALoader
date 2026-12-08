namespace EasyEDA_Loader {
  /// <summary>
  /// Identity of this plugin. These values differ from the original EasyEDA Loader so that both
  /// plugins can be installed in Altium Designer at the same time.
  /// </summary>
  public static class PluginInfo {
    /// <summary>Server name; must match EditorName in the .Ins file.</summary>
    public const string ServerName = "EasyEDA-Loader-Plus";

    /// <summary>Name shown in menus and dialog titles.</summary>
    public const string DisplayName = "EasyEDA Loader+";

    /// <summary>Command that opens the part search dialog.</summary>
    public const string RunCommand = "EasyEDAPlusRun";

    /// <summary>Command that re-applies the symbol templates to every templated part.</summary>
    public const string ApplyTemplatesCommand = "EasyEDAPlusApplyTemplates";

    /// <summary>Default folder (under Documents) holding the libraries and settings.</summary>
    public const string DefaultFolderName = "AltiumEEPlus";
  }
}
