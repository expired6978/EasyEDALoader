using System;
using System.Collections.Generic;
using System.Linq;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>
  /// Connects one schematic pin to several footprint pads.
  ///
  /// Altium Designer 21 and later store this in the footprint model's pin map: the pin keeps one
  /// designator (the first pad) and the model maps it to every pad, the same as typing "5,6,7,8"
  /// in the Pin Mapping dialog. The map is written through the API's map definers and then read
  /// back; if Altium does not accept it, extra pins are stacked on top of the visible pin instead,
  /// one per extra pad, which Altium connects to the same wire.
  /// </summary>
  internal static class PadMapping {
    /// <summary>How the multi-pad pins of a component were connected.</summary>
    public enum Method {
      None,
      ModelPinMap,
      StackedPins,
    }

    /// <summary>
    /// Writes the multi-pad groups of <paramref name="assignment"/> to the component's footprint
    /// model. Returns <see cref="Method.None"/> when no pin has more than one pad.
    /// </summary>
    public static Method Apply(ISch_Component component, PinAssignment assignment) {
      var groups = assignment.MultiPadGroups.ToList();
      if (groups.Count == 0) {
        return Method.None;
      }
      var implementation = FootprintModel(component);
      if (implementation != null) {
        try {
          if (groups.All(g => WriteDefiner(implementation, g)) && groups.All(g => Verify(implementation, g))) {
            Log.Info($"Pin map for {component.GetState_LibReference()}: '{implementation.GetState_MapAsString()}'");
            return Method.ModelPinMap;
          }
          Log.Warn($"Altium did not keep the pin map for {component.GetState_LibReference()}; " +
                   "using stacked pins");
        } catch (Exception ex) {
          Log.Warn($"Pin map failed for {component.GetState_LibReference()}: {ex.Message}; using stacked pins");
        }
        ClearDefiners(implementation, groups);
      }
      AddStackedPins(component, groups);
      return Method.StackedPins;
    }

    /// <summary>The component's current PCB footprint model, or null.</summary>
    public static ISch_Implementation FootprintModel(ISch_Component component) {
      ISch_Implementation first = null;
      var iterator = component.SchIterator_Create();
      try {
        iterator.AddFilter_ObjectSet(new TObjectSet(new[] { TObjectId.eImplementation }));
        for (var obj = iterator.FirstSchObject(); obj != null; obj = iterator.NextSchObject()) {
          if (obj.GetState_ObjectId() == TObjectId.eImplementation && obj is ISch_Implementation impl &&
              string.Equals(impl.GetState_ModelType(), "PCBLIB", StringComparison.OrdinalIgnoreCase)) {
            if (impl.GetState_IsCurrent()) {
              return impl;
            }
            first ??= impl;
          }
        }
      } finally {
        component.SchIterator_Destroy(ref iterator);
      }
      return first;
    }

    private static bool WriteDefiner(ISch_Implementation implementation, IReadOnlyList<string> pads) {
      var definer = implementation.GetState_SchDefinerByInterfaceDesignator(pads[0]);
      if (definer == null) {
        definer = AltiumApi.GlobalVars.SCHServer.SchObjectFactory(
            TObjectId.eMapDefiner, TObjectCreationMode.eCreate_Default) as ISch_MapDefiner;
        if (definer == null) {
          return false;
        }
        definer.SetState_Designator_Interface(pads[0]);
        MapContainer(implementation).AddSchObject(definer);
      }
      definer.SetState_Designator_ImplementationClear();
      foreach (string pad in pads) {
        definer.SetState_Designator_ImplementationAdd(pad);
      }
      return true;
    }

    private static bool Verify(ISch_Implementation implementation, IReadOnlyList<string> pads) {
      var definer = implementation.GetState_SchDefinerByInterfaceDesignator(pads[0]);
      if (definer == null || definer.GetState_Designator_ImplementationCount() != pads.Count) {
        return false;
      }
      var stored = Enumerable.Range(0, pads.Count).Select(definer.GetState_Designator_Implementation);
      return stored.OrderBy(p => p).SequenceEqual(pads.OrderBy(p => p));
    }

    /// <summary>Definers live in the implementation's map container when it has one.</summary>
    private static ISch_BasicContainer MapContainer(ISch_Implementation implementation) {
      var iterator = implementation.SchIterator_Create();
      try {
        iterator.AddFilter_ObjectSet(new TObjectSet(new[] { TObjectId.eImplementationMap }));
        for (var obj = iterator.FirstSchObject(); obj != null; obj = iterator.NextSchObject()) {
          if (obj.GetState_ObjectId() == TObjectId.eImplementationMap) {
            return obj;
          }
        }
      } finally {
        implementation.SchIterator_Destroy(ref iterator);
      }
      return implementation;
    }

    private static void ClearDefiners(ISch_Implementation implementation, List<IReadOnlyList<string>> groups) {
      foreach (var pads in groups) {
        try {
          var definer = implementation.GetState_SchDefinerByInterfaceDesignator(pads[0]);
          definer?.SetState_Designator_ImplementationClear();
          definer?.SetState_Designator_ImplementationAdd(pads[0]);
        } catch (Exception ex) {
          Log.Debug($"Could not reset pin map for {pads[0]}: {ex.Message}");
        }
      }
    }

    /// <summary>
    /// Fallback: for each extra pad, a hidden-text pin exactly on top of the visible pin. Wires
    /// connect to every pin at their end point, so all the pads join the same net.
    /// </summary>
    private static void AddStackedPins(ISch_Component component, List<IReadOnlyList<string>> groups) {
      var pins = SymbolTemplates.Children<ISch_Pin>(component, TObjectId.ePin);
      foreach (var pads in groups) {
        foreach (var visible in pins.Where(p => p.GetState_Designator() == pads[0])) {
          foreach (string pad in pads.Skip(1)) {
            var pin = SymbolTemplates.ClonePin(visible, pad);
            pin.SetState_ShowName(false);
            pin.SetState_ShowDesignator(false);
            component.AddSchObject(pin);
          }
        }
      }
    }
  }
}
