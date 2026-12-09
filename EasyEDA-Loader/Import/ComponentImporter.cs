using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DXP;
using PCB;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>A part chosen in the dialog, with everything needed to import it.</summary>
  public class ComponentSelection {
    public EasyedaApi.PartInfo PartInfo { get; set; }
    public Root Root { get; set; }
    public bool Include3dModel { get; set; }
    public bool IncludeFootprint { get; set; }
  }

  /// <summary>Outcome of an import run, reported to the user.</summary>
  public class ImportSummary {
    public List<string> Added { get; } = new List<string>();
    public List<string> AlreadyInLibrary { get; } = new List<string>();
    public List<string> Failed { get; } = new List<string>();
    public List<string> TemplateSkipped { get; } = new List<string>();
    public List<string> Notes { get; } = new List<string>();
    public string LastLibReference { get; set; }
  }

  /// <summary>
  /// Creates footprints and schematic symbols in the plugin's libraries. The libraries are opened
  /// once, every selected part is added, and each library is saved once at the end.
  /// </summary>
  public sealed class ComponentImporter {
    private const string LcscParameter = "LCSC Part #";

    private readonly Settings _settings;
    private readonly EasyedaApi _api = new EasyedaApi();

    public ComponentImporter(Settings settings) {
      _settings = settings;
    }

    public ImportSummary Import(IReadOnlyList<ComponentSelection> selections) {
      var summary = new ImportSummary();
      var client = AltiumApi.GlobalVars.Client;
      ImportLog.Reset();

      var pcbDocument = client.OpenDocument("PcbLib", _settings.PcbLibPath);
      client.ShowDocument(pcbDocument);
      var pcbLib = AltiumApi.GlobalVars.PCBServer.GetCurrentPCBLibrary();

      var schDocument = client.OpenDocument("SchLib", _settings.SchLibPath);
      client.ShowDocument(schDocument);
      var schLib = EESCH.GetCurrentSchLibrary();
      if (schLib == null || pcbLib == null) {
        throw new InvalidOperationException("Could not open the EasyEDA Loader+ libraries.");
      }

      bool schChanged = RemoveEmptyPlaceholder(schLib);
      bool pcbChanged = false;
      if (_settings.UseSymbolTemplates) {
        schChanged |= SymbolTemplates.EnsureTemplates(schLib) > 0;
      }
      var byLcsc = IndexByLcsc(schLib);
      using var cancel = new CancellationTokenSource();

      foreach (var selection in selections) {
        string label = selection.PartInfo?.Part ?? "?";
        try {
          var facts = selection.PartInfo?.Facts ?? FactsFromSymbol(selection.Root);
          var naming = PartClassifier.Name(facts);

          // Reuse a part that was imported before instead of creating a duplicate.
          if (facts.LcscCode != null && byLcsc.TryGetValue(facts.LcscCode, out string existing)) {
            summary.AlreadyInLibrary.Add($"{facts.LcscCode} ({existing})");
            summary.LastLibReference = existing;
            continue;
          }

          var root = selection.Root.Component;
          var eeFootprint = root.PackageDetail?.Footprint;
          string footprintName = eeFootprint?.Head?.Parameters?.Package;

          if (selection.IncludeFootprint && eeFootprint != null && footprintName != null) {
            client.ShowDocument(pcbDocument);
            pcbChanged |= CreateFootprintIfMissing(pcbLib, eeFootprint, footprintName, root.PackageDetail.Title,
                                                   selection.Include3dModel, cancel.Token);
          }

          client.ShowDocument(schDocument);
          string libRef = UniqueLibReference(schLib, naming.DesignItemId, facts.LcscCode);
          CreateSymbol(schLib, selection, facts, naming, libRef, footprintName, summary);
          schChanged = true;
          if (facts.LcscCode != null) {
            byLcsc[facts.LcscCode] = libRef;
          }
          summary.Added.Add($"{facts.LcscCode} → {libRef}");
          summary.LastLibReference = libRef;
        } catch (Exception ex) {
          ImportLog.Error($"Import of {label}", ex);
          summary.Failed.Add($"{label}: {ex.Message}");
        }
      }

      if (pcbChanged | RemoveEmptyPlaceholder(pcbLib)) {
        pcbDocument.DoFileSave("PcbLib");
      }
      if (schChanged) {
        schLib.GraphicallyInvalidate();
        schDocument.DoFileSave("SchLib");
      }
      return summary;
    }

    /// <summary>
    /// A new library starts with an empty "Component_1" / "PCBCOMPONENT_1". Removes it once real
    /// parts exist so the library only lists imported parts.
    /// </summary>
    private static bool RemoveEmptyPlaceholder(ISch_Lib lib) {
      var placeholder = lib.GetState_SchComponentByLibRef("Component_1");
      if (placeholder == null || SymbolTemplates.Children(placeholder).Any(
              c => c.GetState_ObjectId() == SCH.TObjectId.ePin)) {
        return false;
      }
      lib.RemoveSchComponent(placeholder);
      return true;
    }

    private static bool RemoveEmptyPlaceholder(IPCB_Library lib) {
      // The plugin never names a footprint PCBCOMPONENT_1, so once the library holds other
      // footprints the default one is the untouched placeholder.
      var placeholder = lib.GetComponentByName("PCBCOMPONENT_1");
      if (placeholder == null || lib.ComponentCount() < 2) {
        return false;
      }
      lib.RemoveComponent(ref placeholder);
      return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Footprints
    // ---------------------------------------------------------------------------------------------

    private bool CreateFootprintIfMissing(IPCB_Library pcbLib, FootprintData eeFootprint, string name,
                                          string description, bool include3d, CancellationToken token) {
      if (pcbLib.GetComponentByName(name) != null) {
        return false;
      }
      var libComp = EEPCB.CreateFootprintInLib(name, description);
      if (libComp == null) {
        return false;
      }

      var model = include3d ? eeFootprint.GetModel() : null;
      var server = AltiumApi.GlobalVars.PCBServer;
      server.PreProcess();
      try {
        var context = new EeFootprintContext {
          Box = eeFootprint.BoundingBox,
          Layers = eeFootprint.Layers,
          CancelToken = token,
          Exception = ex => {
            ImportLog.Error($"footprint '{name}'", ex);
            return true;
          },
          ModelTask = model != null ? Task.Run(() => _api.LoadModelAsync(model.Uuid, token)) : null,
          RawModelTask = model != null ? Task.Run(() => _api.LoadRawModelAsync(model.Uuid, token)) : null,
          Include3dModel = include3d,
        };
        context.UseFootprintOrigin(eeFootprint);
        eeFootprint.AddToComponent(libComp, context);
      } finally {
        server.PostProcess();
      }
      return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Symbols
    // ---------------------------------------------------------------------------------------------

    private void CreateSymbol(ISch_Lib schLib, ComponentSelection selection, PartFacts facts,
                              PartNaming naming, string libRef, string footprintName,
                              ImportSummary summary) {
      var eeSymbol = selection.Root.Component.Symbol;
      string designator = naming.Designator ?? eeSymbol?.Head?.Parameters?.Pre ?? "U?";
      string description = PartClassifier.FullDescription(facts, selection.PartInfo?.Description);

      var component = EESCH.CreateComponent(libRef, description, designator);
      if (component == null) {
        throw new InvalidOperationException("Altium could not create the schematic component.");
      }

      // Graphics: the user's template when one applies, otherwise the EasyEDA symbol.
      PinAssignment assignment = null;
      if (_settings.UseSymbolTemplates && naming.TemplateName != null) {
        assignment = TryApplyTemplate(schLib, component, naming, selection, facts.LcscCode, summary);
      }
      if (assignment == null && eeSymbol != null) {
        SymbolDrawing.DrawSymbol(schLib, component, eeSymbol);
      }

      // Comment shows the value for passives and the MPN for everything else.
      var comment = component.GetState_SchComment();
      if (comment != null) {
        comment.SetState_Text(naming.Comment ?? facts.Mpn ?? libRef);
        comment.SetState_IsHidden(false);
      }

      // BOM parameters first, then every EasyEDA attribute that is not already present.
      var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        SymbolTemplates.TemplateParameter, SymbolTemplates.PinMapParameter,
      };
      foreach (var kvp in PartClassifier.BomParameters(facts, naming)) {
        if (names.Add(kvp.Key)) {
          EESCH.AddParameter(component, kvp.Key, kvp.Value);
        }
      }
      var extra = selection.PartInfo?.Info?.Parameters ?? new Dictionary<string, string>();
      foreach (var kvp in extra) {
        if (names.Add(kvp.Key)) {
          EESCH.AddParameter(component, kvp.Key, kvp.Value);
        }
      }

      if (footprintName != null) {
        EESCH.AssignFootprint(component, _settings.PcbLibPath, footprintName, "");
        if (assignment != null && PadMapping.Apply(component, assignment) == PadMapping.Method.StackedPins) {
          summary.Notes.Add($"{facts.LcscCode}: pins with several pads use stacked pins");
        }
      }
      schLib.AddSchComponent(component);
      schLib.SetState_Current_SchComponent(component);
    }

    /// <summary>
    /// Draws the part with its template. Returns the pin assignment, or null (and records why)
    /// when the template cannot be used safely, so the EasyEDA symbol is drawn instead.
    /// </summary>
    private static PinAssignment TryApplyTemplate(ISch_Lib schLib, ISch_Component component, PartNaming naming,
                                                  ComponentSelection selection, string lcsc,
                                                  ImportSummary summary) {
      var template = schLib.GetState_SchComponentByLibRef(naming.TemplateName);
      if (template == null) {
        return null;
      }
      var root = selection.Root.Component;
      var result = PinAssigner.Build(naming, root.Symbol, root.PackageDetail?.Footprint);
      if (result.Assignment == null) {
        summary.TemplateSkipped.Add($"{lcsc}: {result.Problem}");
        return null;
      }
      if (result.Problem != null) {
        summary.Notes.Add($"{lcsc}: {result.Problem}");
      }
      try {
        SymbolTemplates.Apply(template, component, result.Assignment);
      } catch (Exception ex) {
        // Fall back to the EasyEDA symbol rather than losing the part.
        if (ex is not InvalidOperationException) {
          ImportLog.Error($"Template {naming.TemplateName} for {lcsc}", ex);
        }
        summary.TemplateSkipped.Add($"{lcsc}: {ex.Message}");
        SymbolTemplates.ClearGraphics(component);
        return null;
      }
      EESCH.AddParameter(component, SymbolTemplates.TemplateParameter, naming.TemplateName);
      EESCH.AddParameter(component, SymbolTemplates.PinMapParameter, result.Assignment.Format());
      return result.Assignment;
    }

    private static string UniqueLibReference(ISch_Lib lib, string wanted, string lcsc) {
      if (lib.GetState_SchComponentByLibRef(wanted) == null) {
        return wanted;
      }
      string candidate = $"{wanted}_{lcsc}";
      for (int i = 2; lib.GetState_SchComponentByLibRef(candidate) != null; ++i) {
        candidate = $"{wanted}_{lcsc}_{i}";
      }
      return candidate;
    }

    /// <summary>Maps LCSC part numbers to library references for parts already in the library.</summary>
    private static Dictionary<string, string> IndexByLcsc(ISch_Lib lib) {
      var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (var component in LibraryComponents(lib)) {
        var parameter = component.GetState_SchParameterByName(LcscParameter) ??
                        component.GetState_SchParameterByName("Supplier Part");
        string code = parameter?.GetState_Text();
        if (!string.IsNullOrEmpty(code) && !map.ContainsKey(code)) {
          map[code] = component.GetState_LibReference();
        }
      }
      return map;
    }

    /// <summary>All components in a schematic library.</summary>
    public static List<ISch_Component> LibraryComponents(ISch_Lib lib) {
      var list = new List<ISch_Component>();
      ISch_Iterator iterator = lib.SchLibIterator_Create();
      try {
        for (var obj = iterator.FirstSchObject(); obj != null; obj = iterator.NextSchObject()) {
          if (obj is ISch_Component component) {
            list.Add(component);
          }
        }
      } finally {
        lib.SchIterator_Destroy(ref iterator);
      }
      return list;
    }

    /// <summary>Fallback facts when only the symbol JSON is available.</summary>
    private static PartFacts FactsFromSymbol(Root root) {
      var p = root?.Component?.Symbol?.Head?.Parameters;
      return new PartFacts {
        LcscCode = p?.SupplierPart ?? root?.Component?.Lcsc?.Number,
        Mpn = p?.ManufacturerPart ?? p?.Name,
        Manufacturer = p?.Manufacturer,
        PartClass = p?.JLCPCBPartClass,
        Description = root?.Component?.Description,
      };
    }

    // ---------------------------------------------------------------------------------------------
    // Re-applying templates
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Re-applies the current templates to every part that was created from one. Returns the
    /// number of parts updated.
    /// </summary>
    public int ReapplyTemplates() {
      var client = AltiumApi.GlobalVars.Client;
      var schDocument = client.OpenDocument("SchLib", _settings.SchLibPath);
      client.ShowDocument(schDocument);
      var schLib = EESCH.GetCurrentSchLibrary();
      if (schLib == null) {
        return 0;
      }
      SymbolTemplates.EnsureTemplates(schLib);

      var templates = new Dictionary<string, ISch_Component>(StringComparer.OrdinalIgnoreCase);
      int updated = 0;
      foreach (var component in LibraryComponents(schLib)) {
        string templateName = component.GetState_SchParameterByName(SymbolTemplates.TemplateParameter)?.GetState_Text();
        string pinMapText = component.GetState_SchParameterByName(SymbolTemplates.PinMapParameter)?.GetState_Text();
        if (string.IsNullOrEmpty(templateName) || string.IsNullOrEmpty(pinMapText)) {
          continue;
        }
        if (!templates.TryGetValue(templateName, out var template)) {
          template = schLib.GetState_SchComponentByLibRef(templateName);
          templates[templateName] = template;
        }
        if (template == null) {
          continue;
        }
        var assignment = PinAssignment.Parse(pinMapText);
        try {
          SymbolTemplates.Apply(template, component, assignment);
        } catch (InvalidOperationException ex) {
          Log.Warn($"{component.GetState_LibReference()}: {ex.Message}");
          continue;
        }
        PadMapping.Apply(component, assignment);
        updated++;
      }
      if (updated > 0) {
        schLib.GraphicallyInvalidate();
        schDocument.DoFileSave("SchLib");
      }
      return updated;
    }
  }
}
