using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EasyEDA_Loader {
  /// <summary>
  /// The parts of an EasyEDA symbol. Most symbols are a single drawing, but some (dual MOSFETs,
  /// for example) are split into sub-parts, and then the main drawing is an empty shell with no
  /// pins. Importing only the main drawing would give a symbol with no pins, so every caller goes
  /// through here.
  /// </summary>
  public static class SymbolParts {
    /// <summary>
    /// The symbol drawings to import, in part order (part 1 first). Throws with a message for the
    /// user when the symbol has no pins at all or is ambiguous, so such a part is never imported.
    /// </summary>
    public static List<SymbolData> Of(ComponentInfo component) {
      var main = component?.Symbol;
      var subParts = (component?.SubParts ?? new List<SubPart>())
          .Select((s, index) => (symbol: s?.Symbol, index))
          .Where(s => Pins(s.symbol).Count > 0)
          .ToList();

      if (subParts.Count == 0) {
        if (Pins(main).Count == 0) {
          throw new InvalidOperationException(
              "The EasyEDA symbol has no pins, so the part was not imported.");
        }
        return CheckNumbers(new List<SymbolData> { main });
      }
      if (Pins(main).Count > 0) {
        throw new InvalidOperationException(
            "The EasyEDA symbol has both a main drawing and sub-parts with pins, so it is not clear " +
            "which to use. The part was not imported.");
      }

      // Order by the sub-part number EasyEDA stores, when every part has a distinct one.
      var numbers = subParts.Select(s => int.TryParse(s.symbol.Head?.Parameters?.SubpartNo,
                                                     NumberStyles.Integer, CultureInfo.InvariantCulture,
                                                     out int n) ? n : (int?)null).ToList();
      bool useNumbers = numbers.All(n => n.HasValue) && numbers.Distinct().Count() == numbers.Count;
      return CheckNumbers(subParts
          .Select((s, i) => (s.symbol, order: useNumbers ? numbers[i].Value : s.index))
          .OrderBy(s => s.order)
          .Select(s => s.symbol)
          .ToList());
    }

    /// <summary>
    /// The pin number is the footprint pad the pin connects to. EasyEDA stores it twice (the pin's
    /// number and the number drawn next to it); when they disagree, or a pin has no number, it is
    /// not certain which pad is meant, so the part is refused.
    /// </summary>
    private static List<SymbolData> CheckNumbers(List<SymbolData> parts) {
      foreach (var pin in parts.SelectMany(Pins)) {
        string number = pin.Settings?.SpicePinNumber?.Trim() ?? "";
        string shown = pin.Designator?.Text?.Trim() ?? "";
        if (number.Length == 0) {
          throw new InvalidOperationException(
              $"A pin of the EasyEDA symbol ('{pin.Name?.Text}') has no number, so the part was not imported.");
        }
        if (shown.Length > 0 && !string.Equals(shown, number, StringComparison.OrdinalIgnoreCase)) {
          throw new InvalidOperationException(
              $"EasyEDA symbol pin '{pin.Name?.Text}' is numbered {number} but labelled {shown}, so it is " +
              "not certain which pad it connects to. The part was not imported.");
        }
      }
      return parts;
    }

    /// <summary>The pins of one drawing.</summary>
    public static List<EeSymbolPin> Pins(SymbolData symbol) =>
        symbol?.Shapes?.OfType<EeSymbolPin>().ToList() ?? new List<EeSymbolPin>();

    /// <summary>Every pin of every part: (part number from 1, pin number, pin name).</summary>
    public static List<(int part, string number, string name)> AllPins(IReadOnlyList<SymbolData> parts) {
      var list = new List<(int, string, string)>();
      for (int i = 0; i < parts.Count; ++i) {
        foreach (var pin in Pins(parts[i])) {
          list.Add((i + 1, pin.Settings.SpicePinNumber?.Trim() ?? "", pin.Name?.Text?.Trim() ?? ""));
        }
      }
      return list;
    }
  }
}
