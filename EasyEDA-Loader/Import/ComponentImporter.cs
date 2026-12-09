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
    /// <summary>The LCSC number the user picked; every piece of downloaded data must agree with it.</summary>
    public string RequestedLcsc { get; set; }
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
          // The facts (name, BOM fields) and the symbol/footprint come from different requests:
          // they must describe the same part, or the library would list one part with another's pins.
          string mismatch = IdentityProblem(selection, facts);
          if (mismatch != null) {
            throw new InvalidOperationException(mismatch);
          }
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
            footprintName = CreateFootprintIfMissing(pcbLib, eeFootprint, footprintName, root.PackageDetail.Title,
                                                     selection.Include3dModel, facts.LcscCode, summary,
                                                     cancel.Token, out bool made);
            pcbChanged |= made;
          }

          client.ShowDocument(schDocument);
          string libRef = UniqueLibReference(schLib, naming.DesignItemId, facts.LcscCode);
          CreateSymbol(schLib, selection, facts, naming, libRef, footprintName, summary, allowTemplate: true);
          schChanged = true;
          if (facts.LcscCode != null) {
            byLcsc[facts.LcscCode] = libRef;
          }
          summary.Added.Add($"{facts.LcscCode} → {libRef}");
          summary.LastLibReference = libRef;
        } catch (Exception ex) {
          ImportLog.Write($"Import of {label}", ex);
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

    /// <summary>
    /// Makes sure the library has the footprint, exactly as EasyEDA's: every pad present, with its
    /// number, in its place. Returns the name of the footprint to use. A footprint already in the
    /// library under the same name is reused only if its pads match; otherwise a new one named
    /// after the part is made. Throws when the footprint cannot be made exactly.
    /// </summary>
    private string CreateFootprintIfMissing(IPCB_Library pcbLib, FootprintData eeFootprint, string name,
                                            string description, bool include3d, string lcsc,
                                            ImportSummary summary, CancellationToken token, out bool changed) {
      changed = false;
      string unsupported = FootprintCheck.UnsupportedPad(eeFootprint);
      if (unsupported != null) {
        throw new InvalidOperationException($"Footprint {name}: {unsupported}. The part was not imported.");
      }
      var reference = new EeFootprintContext { Box = eeFootprint.BoundingBox, Layers = eeFootprint.Layers };
      reference.UseFootprintOrigin(eeFootprint);
      var expected = FootprintCheck.Expected(eeFootprint, reference);

      var existing = pcbLib.GetComponentByName(name);
      if (existing != null) {
        string difference = FootprintCheck.Compare(expected, FootprintCheck.Actual(existing), sizes: true);
        if (difference == null) {
          return name;
        }
        // Same name, different pads: never reuse it for this part.
        string own = $"{name}_{lcsc}";
        Log.Warn($"Footprint {name} in the library differs from {lcsc}'s ({difference}); using {own}");
        summary.Notes.Add($"{lcsc}: the library's footprint {name} differs from this part's, so it gets its own footprint {own}");
        name = own;
        existing = pcbLib.GetComponentByName(name);
        if (existing != null) {
          if (FootprintCheck.Compare(expected, FootprintCheck.Actual(existing), sizes: true) == null) {
            return name;
          }
          throw new InvalidOperationException(
              $"Footprint {name} in the library differs from EasyEDA's. The part was not imported.");
        }
      }

      var libComp = EEPCB.CreateFootprintInLib(name, description);
      if (libComp == null) {
        throw new InvalidOperationException($"Altium could not create footprint {name}.");
      }
      name = libComp.GetState_Pattern();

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
      changed = true;

      // Read the pads back: a pad that failed to be created must not leave a footprint behind.
      string problem = FootprintCheck.Compare(expected, FootprintCheck.Actual(libComp), sizes: false);
      if (problem != null) {
        pcbLib.RemoveComponent(ref libComp);
        throw new InvalidOperationException(
            $"Footprint {name} did not come out like EasyEDA's ({problem}). The part was not imported.");
      }
      return name;
    }

    // ---------------------------------------------------------------------------------------------
    // Symbols
    // ---------------------------------------------------------------------------------------------

    private void CreateSymbol(ISch_Lib schLib, ComponentSelection selection, PartFacts facts,
                              PartNaming naming, string libRef, string footprintName,
                              ImportSummary summary, bool allowTemplate) {
      var eeSymbol = selection.Root.Component.Symbol;
      // Throws (and the part is not imported) when the EasyEDA symbol has no pins.
      var parts = SymbolParts.Of(selection.Root.Component);
      string designator = naming.Designator ?? eeSymbol?.Head?.Parameters?.Pre ?? "U?";
      string description = PartClassifier.FullDescription(facts, selection.PartInfo?.Description);

      var component = EESCH.CreateComponent(libRef, description, designator);
      if (component == null) {
        throw new InvalidOperationException("Altium could not create the schematic component.");
      }

      // Graphics: the user's template when one applies, otherwise the EasyEDA symbol.
      PinAssignment assignment = null;
      int graphicsCount = 0;
      if (allowTemplate && _settings.UseSymbolTemplates && naming.TemplateName != null) {
        assignment = TryApplyTemplate(schLib, component, naming, selection, facts.LcscCode, summary,
                                      out graphicsCount, out bool failedMidway);
        if (failedMidway) {
          // Never mix a half-applied template with the EasyEDA symbol: start again.
          CreateSymbol(schLib, selection, facts, naming, libRef, footprintName, summary, allowTemplate: false);
          return;
        }
      }
      if (assignment == null) {
        if (parts.Count > 1) {
          component.SetState_PartCountNoPart0(parts.Count);
        }
        for (int i = 0; i < parts.Count; ++i) {
          SymbolDrawing.DrawSymbol(schLib, component, parts[i], i + 1);
        }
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

      bool stacked = false;
      if (footprintName != null) {
        EESCH.AssignFootprint(component, _settings.PcbLibPath, footprintName, "");
        if (assignment != null && PadMapping.Apply(component, assignment) == PadMapping.Method.StackedPins) {
          stacked = true;
          summary.Notes.Add($"{facts.LcscCode}: pins with several pads use stacked pins");
        }
      }

      // Read the part back and check every pin against the pads it must connect. A templated part
      // that differs is rebuilt from the EasyEDA symbol; an EasyEDA symbol that differs is refused.
      if (assignment == null) {
        string problem = TemplateVerifier.CheckDrawn(component, parts, footprintName != null);
        if (problem != null) {
          throw new InvalidOperationException($"The symbol did not come out as EasyEDA's ({problem}); not imported.");
        }
        string padNote = TemplateVerifier.FootprintNote(parts, selection.Root.Component.PackageDetail?.Footprint);
        if (padNote != null) {
          summary.Notes.Add($"{facts.LcscCode}: {padNote}");
        }
      } else {
        string problem = footprintName == null ? "the part has no footprint"
                                               : TemplateVerifier.Check(component, assignment, graphicsCount, stacked);
        if (problem != null) {
          Log.Warn($"{facts.LcscCode}: template self-check failed: {problem}");
          summary.TemplateSkipped.Add($"{facts.LcscCode}: self-check failed ({problem})");
          CreateSymbol(schLib, selection, facts, naming, libRef, footprintName, summary, allowTemplate: false);
          return;
        }
        Log.Info($"{facts.LcscCode}: template {naming.TemplateName} verified, pin map {assignment.Format()}");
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
                                                  ImportSummary summary, out int graphicsCount,
                                                  out bool failedMidway) {
      graphicsCount = 0;
      failedMidway = false;
      var template = schLib.GetState_SchComponentByLibRef(naming.TemplateName);
      if (template == null) {
        return null;
      }
      var root = selection.Root.Component;
      var result = PinAssigner.Build(naming, SymbolParts.Of(root), root.PackageDetail?.Footprint);
      if (result.Assignment == null) {
        summary.TemplateSkipped.Add($"{lcsc}: {result.Problem}");
        return null;
      }
      if (result.Problem != null) {
        summary.Notes.Add($"{lcsc}: {result.Problem}");
      }
      try {
        graphicsCount = SymbolTemplates.Apply(template, component, result.Assignment);
      } catch (Exception ex) {
        // The caller starts again from a fresh component with the EasyEDA symbol.
        if (ex is not InvalidOperationException) {
          ImportLog.Write($"Template {naming.TemplateName} for {lcsc}", ex);
        }
        summary.TemplateSkipped.Add($"{lcsc}: {ex.Message}");
        failedMidway = true;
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
          // The SDK's wrappers accept any interface cast, so the object type is checked instead.
          if (obj.GetState_ObjectId() == SCH.TObjectId.eSchComponent && obj is ISch_Component component) {
            list.Add(component);
          }
        }
      } finally {
        lib.SchIterator_Destroy(ref iterator);
      }
      return list;
    }

    /// <summary>
    /// The LCSC numbers of the requested part, its facts and its EasyEDA symbol must all agree.
    /// Returns a message for the user when they do not.
    /// </summary>
    internal static string IdentityProblem(ComponentSelection selection, PartFacts facts) {
      var root = selection.Root?.Component;
      var sources = new (string what, string code)[] {
        ("requested", selection.RequestedLcsc),
        ("part details", facts?.LcscCode),
        ("EasyEDA part", root?.Lcsc?.Number),
        ("EasyEDA symbol", root?.Symbol?.Head?.Parameters?.SupplierPart),
      }.Where(s => !string.IsNullOrWhiteSpace(s.code)).Select(s => (s.what, code: s.code.Trim())).ToList();
      if (sources.Count == 0) {
        return "The part has no LCSC number, so it cannot be checked; not imported.";
      }
      if (sources.Select(s => s.code.ToUpperInvariant()).Distinct().Count() > 1) {
        return "The downloaded data is for different parts (" +
               string.Join(", ", sources.Select(s => $"{s.what} {s.code}")) + "); not imported.";
      }
      if (facts != null && string.IsNullOrWhiteSpace(facts.LcscCode)) {
        facts.LcscCode = sources[0].code;
      }
      return null;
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
    /// <summary>What "Apply Symbol Templates" did.</summary>
    public sealed class ReapplyResult {
      public int Updated { get; set; }
      public List<string> Skipped { get; } = new List<string>();
      public List<string> Failed { get; } = new List<string>();
    }

    /// <summary>
    /// Re-applies every part's template. Each part is verified afterwards; if any part fails the
    /// check the library is not saved, so the copy on disk stays as it was.
    /// </summary>
    public ReapplyResult ReapplyTemplates() {
      var result = new ReapplyResult();
      var client = AltiumApi.GlobalVars.Client;
      var schDocument = client.OpenDocument("SchLib", _settings.SchLibPath);
      client.ShowDocument(schDocument);
      var schLib = EESCH.GetCurrentSchLibrary();
      if (schLib == null) {
        return result;
      }
      SymbolTemplates.EnsureTemplates(schLib);

      // Altium does not let the component shown in the library editor lose its primitives, so a
      // template (which is only read) is shown while the parts are rebuilt.
      var all = LibraryComponents(schLib);
      var shown = all.FirstOrDefault(c => (c.GetState_LibReference() ?? "").StartsWith("_TEMPLATE_", StringComparison.Ordinal));
      if (shown != null) {
        schLib.SetState_Current_SchComponent(shown);
      }

      var templates = new Dictionary<string, ISch_Component>(StringComparer.OrdinalIgnoreCase);
      foreach (var component in all) {
        string name = component.GetState_LibReference();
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
          result.Skipped.Add($"{name}: template {templateName} is missing");
          continue;
        }
        var assignment = PinAssignment.Parse(pinMapText);
        string conflict = assignment.Conflict();
        if (conflict != null) {
          result.Skipped.Add($"{name}: stored pin map is unsafe ({conflict})");
          continue;
        }
        int graphicsCount;
        try {
          graphicsCount = SymbolTemplates.Apply(template, component, assignment);
        } catch (InvalidOperationException ex) {
          // A template whose pins do not match is refused before anything changes; any other
          // failure leaves the part half-changed, so the library must not be saved.
          if (ex.Message.StartsWith("template ", StringComparison.Ordinal)) {
            result.Skipped.Add($"{name}: {ex.Message}");
          } else {
            result.Failed.Add($"{name}: {ex.Message}");
          }
          continue;
        }
        bool stacked = PadMapping.Apply(component, assignment) == PadMapping.Method.StackedPins;
        string problem = TemplateVerifier.Check(component, assignment, graphicsCount, stacked);
        if (problem != null) {
          Log.Warn($"{name}: template self-check failed after re-applying: {problem}");
          result.Failed.Add($"{name}: {problem}");
          continue;
        }
        result.Updated++;
      }
      schLib.GraphicallyInvalidate();
      if (result.Updated > 0 && result.Failed.Count == 0) {
        schDocument.DoFileSave("SchLib");
      }
      return result;
    }
  }
}
