using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Interop;
using DXP;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>The Altium server module: registers the commands and runs them.</summary>
  [ClassInterface(ClassInterfaceType.AutoDispatch)]
  public class EasyEDALoaderModule : ServerModule {
    private readonly bool _noGuiMode;

    public EasyEDALoaderModule(IClient client) : base(client, PluginInfo.ServerName) {
      _noGuiMode = client.ProductInfo().SupportsUIFeature("NoGUI", false);
    }

    protected override IServerDocument NewDocumentInstance(string kind, string fileName) => null;

    protected override void InitializeCommands() {
      RegisterCommand(PluginInfo.RunCommand, Run);
      RegisterCommand(PluginInfo.ApplyTemplatesCommand, ApplyTemplates);
    }

    private void RegisterCommand(string commandId, CommandProc command) {
      ((DXP.CommandLauncher)CommandLauncher).RegisterCommand(commandId,
          (IServerDocumentView view, ref string parameters) => {
            try {
              command(view, ref parameters);
            } catch (Exception ex) {
              ImportLog.Error($"Command {commandId}", ex);
              if (_noGuiMode) {
                throw;
              }
              ShowMessage(ex.Message, MessageBoxIcon.Error);
            }
          });
    }

    private void Run(IServerDocumentView context, ref string parameters) {
      var client = AltiumApi.GlobalVars.Client;
      var startView = client.GetCurrentView();
      var startDocument = startView?.GetOwnerDocument();

      var settings = Settings.Reload();
      var window = new LoaderWindow();
      new WindowInteropHelper(window) { Owner = Process.GetCurrentProcess().MainWindowHandle };
      if (window.ShowDialog() != true || window.SelectedComponents.Count == 0) {
        return;
      }

      var summary = new ComponentImporter(settings).Import(window.SelectedComponents);

      if (window.CloseDocuments) {
        // Closing happens before placement so the schematic is the active document.
        CloseLibraries(settings);
      }
      if (startDocument != null) {
        client.ShowDocument(startDocument);
      }
      ReportProblems(summary);

      if (window.PlaceInSchematic && summary.LastLibReference != null &&
          AltiumApi.GlobalVars.SCHServer.GetCurrentSchDocument() is ISch_Document sheet &&
          sheet.GetState_ObjectId() == TObjectId.eSheet) {
        PlaceComponent(settings, summary.LastLibReference);
      }
    }

    private void ApplyTemplates(IServerDocumentView context, ref string parameters) {
      int updated = new ComponentImporter(Settings.Current).ReapplyTemplates();
      ShowMessage(updated == 0
          ? "No parts use a symbol template yet. Edit the _TEMPLATE_ symbols in the library, then " +
            "parts you import afterwards will use them."
          : $"Updated {updated} part{(updated == 1 ? "" : "s")} from the _TEMPLATE_ symbols.",
          MessageBoxIcon.Information);
    }

    /// <summary>
    /// Places the part. "Cursor" mode posts Altium's own place command so the part follows the
    /// cursor exactly as when placed from the SCH Library panel; "Click" mode asks for a location
    /// and drops the part there.
    /// </summary>
    private static void PlaceComponent(Settings settings, string libReference) {
      string library = settings.SchLibPath;
      if (!string.Equals(settings.PlacementMode, "Click", StringComparison.OrdinalIgnoreCase)) {
        try {
          // Posted rather than run, so it starts after this command has finished.
          string parameters = $"LibReference={libReference}|Library={library}|Orientation=0";
          DXP.Utils.MessageRouterPostCommandToModule(
              "IntegratedLibrary:PlaceLibraryComponent", ref parameters,
              AltiumApi.GlobalVars.Client.GetCurrentView());
          return;
        } catch (Exception ex) {
          Log.Warn($"Cursor placement failed, asking for a location instead: {ex.Message}");
        }
      }

      var sheet = AltiumApi.GlobalVars.SCHServer.GetCurrentSchDocument();
      var component = AltiumApi.GlobalVars.SCHServer.LoadComponentFromLibrary(libReference, library);
      if (sheet == null || component == null) {
        return;
      }
      var location = new DXP.Point();
      if (!sheet.ChooseLocationInteractively(ref location, $"Click to place {libReference}")) {
        return;
      }
      sheet.AddSchObject(component);
      component.MoveToXY(location.X, location.Y);
      component.SetState_Orientation(TRotationBy90.eRotate0);
      sheet.GraphicallyInvalidate();
    }

    private static void CloseLibraries(Settings settings) {
      var client = AltiumApi.GlobalVars.Client;
      foreach (var (kind, path) in new[] { ("PcbLib", settings.PcbLibPath), ("SchLib", settings.SchLibPath) }) {
        var document = client.OpenDocument(kind, path);
        if (document != null) {
          client.CloseDocument(document);
        }
      }
    }

    private static void ReportProblems(ImportSummary summary) {
      var text = new StringBuilder();
      if (summary.Failed.Count > 0) {
        text.AppendLine("These parts could not be added:");
        summary.Failed.ForEach(f => text.AppendLine("  • " + f));
        text.AppendLine();
      }
      if (summary.AlreadyInLibrary.Count > 0) {
        text.AppendLine("Already in the library (not added again):");
        summary.AlreadyInLibrary.ForEach(f => text.AppendLine("  • " + f));
        text.AppendLine();
      }
      if (summary.TemplateSkipped.Count > 0) {
        text.AppendLine("Kept the EasyEDA symbol instead of your template, because the pins could not be " +
                        "matched safely:");
        summary.TemplateSkipped.ForEach(f => text.AppendLine("  • " + f));
        text.AppendLine();
      }
      if (summary.Notes.Count > 0) {
        text.AppendLine("Notes:");
        summary.Notes.ForEach(f => text.AppendLine("  • " + f));
        text.AppendLine();
      }
      if (ImportLog.ErrorCount > 0) {
        text.AppendLine($"{ImportLog.ErrorCount} footprint/3D primitive(s) failed to import. Details: " +
                        ImportLog.LogPath);
      }
      if (text.Length > 0) {
        ShowMessage(text.ToString().TrimEnd(),
                    summary.Failed.Count > 0 || ImportLog.ErrorCount > 0 ? MessageBoxIcon.Warning
                                                                        : MessageBoxIcon.Information);
      }
    }

    private static void ShowMessage(string text, MessageBoxIcon icon) =>
        MessageBox.Show(text, PluginInfo.DisplayName, MessageBoxButtons.OK, icon);
  }
}
