using System;
using System.Collections.Generic;
using System.Linq;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>
  /// Reads a finished component back from Altium and checks that its pins and footprint pin map
  /// connect exactly the pads the <see cref="PinAssignment"/> says, pin by pin and part by part.
  /// This is independent of how the template was drawn and mapped, so a fault anywhere in that
  /// process is caught before the part reaches the library.
  /// </summary>
  internal static class TemplateVerifier {
    /// <summary>Returns null when the component matches; otherwise the first difference found.</summary>
    /// <param name="graphicsCount">How many pins and primitives the template put in the component.</param>
    /// <param name="stackedPins">Whether extra pins were stacked for multi-pad pins.</param>
    public static string Check(ISch_Component component, PinAssignment expected, int graphicsCount, bool stackedPins) {
      var implementation = PadMapping.FootprintModel(component);
      if (implementation == null) {
        return "the component has no footprint model";
      }
      // Nothing left over from an earlier symbol, and (unless pins were stacked) one pin per name.
      int count = SymbolTemplates.GraphicsCount(component);
      if (!stackedPins && count != graphicsCount) {
        return $"the symbol has {count} pins/primitives, expected {graphicsCount}";
      }

      // What Altium will actually connect: for each (part, pin name) the union of the pads of
      // every pin with that name, through the footprint model's pin map.
      var actual = new Dictionary<(int part, string name), HashSet<string>>();
      var pinsPerName = new Dictionary<(int part, string name), int>();
      foreach (var pin in SymbolTemplates.Children<ISch_Pin>(component, TObjectId.ePin)) {
        var key = (pin.GetState_OwnerPartId(), (pin.GetState_Name() ?? "").Trim().ToUpperInvariant());
        if (!actual.TryGetValue(key, out var pads)) {
          actual[key] = pads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        pads.UnionWith(MappedPads(implementation, pin.GetState_Designator()));
        pinsPerName[key] = pinsPerName.TryGetValue(key, out int n) ? n + 1 : 1;
      }
      if (!stackedPins && pinsPerName.Any(kvp => kvp.Value != 1)) {
        var dup = pinsPerName.First(kvp => kvp.Value != 1).Key;
        return $"pin '{dup.name}' appears {pinsPerName[dup]} times in part {dup.part}";
      }

      var wanted = new Dictionary<(int part, string name), HashSet<string>>();
      for (int part = 1; part <= expected.PartCount; ++part) {
        foreach (string name in expected.PinNames(part)) {
          wanted[(part, name)] = new HashSet<string>(expected.PadsFor(part, name), StringComparer.OrdinalIgnoreCase);
        }
      }

      foreach (var kvp in wanted) {
        if (!actual.TryGetValue(kvp.Key, out var have)) {
          return $"part {kvp.Key.part} has no pin '{kvp.Key.name}'";
        }
        if (!have.SetEquals(kvp.Value)) {
          return $"pin '{kvp.Key.name}' (part {kvp.Key.part}) connects pads [{Join(have)}] instead of [{Join(kvp.Value)}]";
        }
      }
      var extra = actual.Keys.Where(k => !wanted.ContainsKey(k)).ToList();
      if (extra.Count > 0) {
        return $"unexpected pin '{extra[0].name}' in part {extra[0].part}";
      }
      return null;
    }

    /// <summary>
    /// Checks a part drawn from the EasyEDA symbol: it must have exactly the EasyEDA pins (same
    /// numbers, in the same parts), the same number of parts, and, with a footprint, each pin must
    /// connect only to the pad with its own number. Returns null when it matches.
    /// </summary>
    public static string CheckDrawn(ISch_Component component, IReadOnlyList<SymbolData> parts, bool hasFootprint) {
      var expected = SymbolParts.AllPins(parts)
          .Select(p => $"{p.part}:{p.number}")
          .OrderBy(k => k, StringComparer.Ordinal)
          .ToList();
      var pins = SymbolTemplates.Children<ISch_Pin>(component, TObjectId.ePin).ToList();
      var actual = pins
          .Select(p => $"{p.GetState_OwnerPartId()}:{(p.GetState_Designator() ?? "").Trim()}")
          .OrderBy(k => k, StringComparer.Ordinal)
          .ToList();
      if (expected.Count == 0) {
        return "the EasyEDA symbol has no pins";
      }
      if (!expected.SequenceEqual(actual)) {
        var missing = expected.Except(actual).ToList();
        var extra = actual.Except(expected).ToList();
        return $"pins differ (missing [{string.Join(", ", missing)}], unexpected [{string.Join(", ", extra)}])";
      }
      int partCount = Math.Max(1, component.GetState_PartCountNoPart0());
      if (partCount != parts.Count) {
        return $"the symbol has {partCount} parts, EasyEDA's has {parts.Count}";
      }
      if (hasFootprint) {
        var implementation = PadMapping.FootprintModel(component);
        if (implementation == null) {
          return "the component has no footprint model";
        }
        foreach (var pin in pins) {
          string designator = (pin.GetState_Designator() ?? "").Trim();
          var pads = MappedPads(implementation, designator).ToList();
          if (pads.Count != 1 || !string.Equals(pads[0], designator, StringComparison.OrdinalIgnoreCase)) {
            return $"pin {designator} maps to pads [{Join(pads)}]";
          }
        }
      }
      return null;
    }

    /// <summary>
    /// Describes EasyEDA pins without a footprint pad and footprint pads without a pin, or null
    /// when they agree. These come from EasyEDA's own data; the user should know about them.
    /// </summary>
    public static string FootprintNote(IReadOnlyList<SymbolData> parts, FootprintData footprint) {
      var pads = footprint?.Shapes?.OfType<EeFootprintPad>()
          .Select(p => p.Number?.Trim()).Where(n => !string.IsNullOrEmpty(n))
          .ToHashSet(StringComparer.OrdinalIgnoreCase);
      if (pads == null || pads.Count == 0) {
        return null;
      }
      var pinNumbers = SymbolParts.AllPins(parts).Select(p => p.number)
          .ToHashSet(StringComparer.OrdinalIgnoreCase);
      var notes = new List<string>();
      var noPad = pinNumbers.Where(n => !pads.Contains(n)).OrderBy(n => n, PinAssignment.PadOrder.Instance).ToList();
      if (noPad.Count > 0) {
        notes.Add($"symbol pin(s) {string.Join(", ", noPad)} have no footprint pad");
      }
      var noPin = pads.Where(n => !pinNumbers.Contains(n)).OrderBy(n => n, PinAssignment.PadOrder.Instance).ToList();
      if (noPin.Count > 0) {
        notes.Add($"footprint pad(s) {string.Join(", ", noPin)} are not connected to any symbol pin");
      }
      return notes.Count == 0 ? null : string.Join("; ", notes) + " (as in EasyEDA's data — check before use)";
    }

    /// <summary>The pads a pin designator connects to through the model's pin map.</summary>
    private static IEnumerable<string> MappedPads(ISch_Implementation implementation, string designator) {
      var definer = implementation.GetState_SchDefinerByInterfaceDesignator(designator);
      int count = definer?.GetState_Designator_ImplementationCount() ?? 0;
      if (count == 0) {
        return new[] { designator?.Trim() };
      }
      return Enumerable.Range(0, count).Select(i => definer.GetState_Designator_Implementation(i)?.Trim());
    }

    private static string Join(IEnumerable<string> pads) =>
        string.Join(",", pads.OrderBy(p => p, PinAssignment.PadOrder.Instance));
  }
}
