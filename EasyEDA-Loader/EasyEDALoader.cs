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

      var window = new LoaderWindow();
      new WindowInteropHelper(window) { Owner = Process.GetCurrentProcess().MainWindowHandle };
      if (window.ShowDialog() != true || window.SelectedComponents.Count == 0) {
        return;
      }

      var settings = Settings.Current;
      var summary = new ComponentImporter(settings).Import(window.SelectedComponents);

      if (window.CloseDocuments) {
        // Closing happens before placement so the schematic is the active document.
        CloseLibraries(settings);
      }
      if (startDocument != null) {
        client.ShowDocument(startDocument);
      }
      if (window.PlaceInSchematic && summary.LastLibReference != null &&
          AltiumApi.GlobalVars.SCHServer.GetCurrentSchDocument() is ISch_Document sheet &&
          sheet.GetState_ObjectId() == TObjectId.eSheet) {
        PlaceComponent(settings.SchLibPath, summary.LastLibReference);
      }

      ReportProblems(summary);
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
    /// Starts Altium's own Place Part command, so the part follows the cursor exactly as when it
    /// is placed from the SCH Library panel. Falls back to dropping it at the sheet origin.
    /// </summary>
    private static void PlaceComponent(string libraryPath, string libReference) {
      try {
        DXP.Utils.RunCommand("SCH:PlacePart", $"LibReference={libReference}|Library={libraryPath}");
        return;
      } catch (Exception ex) {
        Log.Debug($"SCH:PlacePart failed, placing at origin: {ex.Message}");
      }
      var sheet = AltiumApi.GlobalVars.SCHServer.GetCurrentSchDocument();
      var component = AltiumApi.GlobalVars.SCHServer.LoadComponentFromLibrary(libReference, libraryPath);
      if (sheet == null || component == null) {
        return;
      }
      sheet.AddSchObject(component);
      component.MoveToXY(0, 0);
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
        text.AppendLine("Used the EasyEDA symbol instead of your template (pin polarity could not be " +
                        "worked out safely): " + string.Join(", ", summary.TemplateSkipped));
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
