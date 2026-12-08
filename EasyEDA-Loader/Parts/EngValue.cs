using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace EasyEDA_Loader {
  /// <summary>
  /// Parses and formats engineering values such as "10kΩ", "4k7", "100nF", "0.1uF", "62.5mW", "50V".
  /// Pure logic (no Altium dependencies) so it can be unit tested outside Altium.
  /// </summary>
  public static class EngValue {
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static double PrefixMultiplier(string p) {
      switch (p) {
        case "p":
          return 1e-12;
        case "n":
          return 1e-9;
        case "u":
        case "µ":
        case "μ":
          return 1e-6;
        case "m":
          return 1e-3;
        case "":
          return 1;
        case "k":
        case "K":
          return 1e3;
        case "M":
          return 1e6;
        case "G":
          return 1e9;
        default:
          return double.NaN;
      }
    }

    /// <summary>
    /// Parse a value with an optional SI prefix and unit. Supports the "4k7" / "4R7" / "4n7" notation.
    /// Returns null when the text is not a value.
    /// </summary>
    public static double? Parse(string text) {
      if (string.IsNullOrWhiteSpace(text)) {
        return null;
      }

      string s = text.Trim()
          .Replace("Ω", "").Replace("ohms", "").Replace("ohm", "").Replace("Ohm", "")
          .Replace("µ", "u").Replace("μ", "u")
          .Replace(" ", "");

      // Drop a trailing unit letter (F, H, V, W, A, Hz). 'R' is handled separately below.
      s = Regex.Replace(s, "(Hz|F|H|V|W|A)$", "");

      // "4k7", "4R7", "4n7", "2M2"
      var inline = Regex.Match(s, @"^(\d+)([pnumkKMGR])(\d+)$");
      if (inline.Success) {
        string pfx = inline.Groups[2].Value == "R" ? "" : inline.Groups[2].Value;
        double mul = PrefixMultiplier(pfx);
        if (double.IsNaN(mul)) {
          return null;
        }

        return double.Parse(inline.Groups[1].Value + "." + inline.Groups[3].Value, Inv) * mul;
      }

      // "10k", "100n", "0.1u", "100R", "100"
      var m = Regex.Match(s, @"^([0-9]*\.?[0-9]+(?:[eE][-+]?\d+)?)([pnumkKMG]?)R?$");
      if (m.Success) {
        double mul = PrefixMultiplier(m.Groups[2].Value);
        if (double.IsNaN(mul)) {
          return null;
        }

        return double.Parse(m.Groups[1].Value, Inv) * mul;
      }
      return null;
    }

    private static string Trim(double v) {
      // Up to 3 significant decimals, no trailing zeros
      return Math.Round(v, 3).ToString("0.###", Inv);
    }

    private static (double mant, string pfx) Scale(double v, string[] prefixes, double[] mults) {
      double a = Math.Abs(v);
      for (int i = prefixes.Length - 1; i >= 0; --i) {
        if (a >= mults[i] * 0.9995) {
          return (v / mults[i], prefixes[i]);
        }
      }
      return (v / mults[0], prefixes[0]);
    }

    /// <summary>Resistance in engineering style: 0R, 4.7R, 100R, 10k, 4.7k, 1M, 10mR.</summary>
    public static string FormatResistance(double ohms) {
      if (ohms == 0) {
        return "0R";
      }

      var (mant, pfx) = Scale(ohms, new[] { "m", "", "k", "M", "G" }, new[] { 1e-3, 1, 1e3, 1e6, 1e9 });
      string n = Trim(mant);
      if (pfx == "") {
        return n + "R";
      }

      if (pfx == "m") {
        return n + "mR";
      }

      return n + pfx;
    }

    /// <summary>Capacitance: 10pF, 100nF, 4.7uF, 1mF.</summary>
    public static string FormatCapacitance(double farads) {
      if (farads == 0) {
        return "0F";
      }

      var (mant, pfx) = Scale(farads, new[] { "p", "n", "u", "m", "" }, new[] { 1e-12, 1e-9, 1e-6, 1e-3, 1 });
      return Trim(mant) + pfx + "F";
    }

    /// <summary>Inductance: 100nH, 4.7uH, 10mH.</summary>
    public static string FormatInductance(double henries) {
      if (henries == 0) {
        return "0H";
      }

      var (mant, pfx) = Scale(henries, new[] { "p", "n", "u", "m", "" }, new[] { 1e-12, 1e-9, 1e-6, 1e-3, 1 });
      return Trim(mant) + pfx + "H";
    }

    /// <summary>JLCPCB-style keyword for a resistance, e.g. 10kΩ, 4.7kΩ, 100Ω, 1MΩ.</summary>
    public static string JlcResistance(double ohms) {
      if (ohms == 0) {
        return "0Ω";
      }

      var (mant, pfx) = Scale(ohms, new[] { "m", "", "k", "M", "G" }, new[] { 1e-3, 1, 1e3, 1e6, 1e9 });
      return Trim(mant) + pfx + "Ω";
    }

    /// <summary>
    /// Keep the first value of a multi-value attribute ("7V；12V" -> "7V") and strip spaces.
    /// </summary>
    public static string FirstOf(string text) {
      if (string.IsNullOrWhiteSpace(text) || text.Trim() == "-") {
        return null;
      }

      var first = text.Split(new[] { '；', ';', ',' }, StringSplitOptions.RemoveEmptyEntries)[0];
      return first.Replace(" ", "").Trim();
    }

    /// <summary>"±1%" -> "1%", "±0.25pF" -> "0.25pF", "-20%~+80%" -> "-20+80%".</summary>
    public static string Tolerance(string text) {
      var t = FirstOf(text);
      if (t == null) {
        return null;
      }

      t = t.Replace("±", "").Replace("+/-", "");
      var asym = Regex.Match(t, @"^(-?[\d.]+)%?~\+?([\d.]+)%$");
      if (asym.Success) {
        return asym.Groups[1].Value + "+" + asym.Groups[2].Value + "%";
      }

      return t;
    }

    /// <summary>"±100ppm/℃" -> "100ppm".</summary>
    public static string TempCoefficient(string text) {
      var t = FirstOf(text);
      if (t == null) {
        return null;
      }

      t = t.Replace("±", "").Replace("/℃", "").Replace("/°C", "").Replace("/C", "");
      return t;
    }

    /// <summary>Normalise a ceramic dielectric code: "NP0(C0G)" -> "C0G", "COG" -> "C0G", "NPO" -> "C0G".</summary>
    public static string Dielectric(string text) {
      var t = FirstOf(text);
      if (t == null) {
        return null;
      }

      var u = t.ToUpperInvariant().Replace("Ｏ", "O");
      if (u.Contains("C0G") || u.Contains("COG") || u.Contains("NP0") || u.Contains("NPO")) {
        return "C0G";
      }

      return u.Split('(')[0];
    }

    /// <summary>Parse the numeric part of a voltage/power/current attribute, e.g. "50V" -> 50, "62.5mW" -> 0.0625.</summary>
    public static double? ParseQuantity(string text) {
      var t = FirstOf(text);
      if (t == null) {
        return null;
      }

      var m = Regex.Match(t, @"^([0-9]*\.?[0-9]+)\s*([pnumkKMG]?)(V|W|A|Hz|Ω|F|H)?");
      if (!m.Success) {
        return null;
      }

      double mul = PrefixMultiplier(m.Groups[2].Value);
      if (double.IsNaN(mul)) {
        return null;
      }

      return double.Parse(m.Groups[1].Value, Inv) * mul;
    }
  }
}
