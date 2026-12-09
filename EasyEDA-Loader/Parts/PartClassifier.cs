using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyEDA_Loader {
  /// <summary>The kind of part, used for naming, the schematic comment and symbol templates.</summary>
  public enum PartKind {
    Other = 0,
    Resistor,
    Capacitor,
    CapacitorPolarized,
    Inductor,
    FerriteBead,
    Diode,
    Schottky,
    Zener,
    Tvs,
    Led,
    Crystal,
    Mosfet,
  }

  /// <summary>Everything we know about a part from the EasyEDA / LCSC search API.</summary>
  public class PartFacts {
    public string LcscCode { get; set; }
    public string Mpn { get; set; }
    public string Manufacturer { get; set; }
    public string Package { get; set; }
    public string Category { get; set; }      // e.g. "Capacitors"
    public string SubCategory { get; set; }   // e.g. "Multilayer Ceramic Capacitors MLCC - SMD/SMT"
    public string Description { get; set; }
    public string PartClass { get; set; }     // "Basic Part" / "Extended Part"
    public Dictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string Attr(params string[] names) {
      foreach (var n in names) {
        if (Attributes.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v) && v.Trim() != "-") {
          return v.Trim();
        }
      }
      return null;
    }
  }

  /// <summary>The result of classifying a part: its kind, library name, comment text and BOM parameters.</summary>
  public class PartNaming {
    public PartKind Kind { get; set; }
    /// <summary>Design Item ID / library reference, e.g. CAP_100nF_10%_50V_X7R_0402.</summary>
    public string DesignItemId { get; set; }
    /// <summary>Text shown as the component Comment when placed, e.g. "100nF".</summary>
    public string Comment { get; set; }
    /// <summary>Formatted primary value ("10k", "100nF"), or null.</summary>
    public string Value { get; set; }
    /// <summary>Default designator prefix, e.g. "R?".</summary>
    public string Designator { get; set; }
    /// <summary>Short human description used as the component Description.</summary>
    public string Description { get; set; }
    /// <summary>Name of the symbol template component that applies to this part, or null.</summary>
    public string TemplateName { get; set; }
    /// <summary>Number of channels (sub-parts): 2 for a dual MOSFET, otherwise 1.</summary>
    public int Channels { get; set; } = 1;
  }

  /// <summary>One symbol template: its component name, the kind of part it draws and a variant ("N"/"P").</summary>
  public sealed class TemplateInfo {
    public string Name { get; init; }
    public PartKind Kind { get; init; }
    public string Variant { get; init; }
  }

  public static class PartClassifier {
    public const string TemplatePrefix = "_TEMPLATE_";

    /// <summary>
    /// Depletion-mode MOSFET families. LCSC lists these as plain "N-channel", so they are
    /// recognised by part number and keep their EasyEDA symbol (the templates are enhancement-mode).
    /// </summary>
    private static readonly Regex DepletionMpn = new Regex(
        @"BSS1(26|29|39|59|69)|BSP1(29|35|49)|DN2[4-6]\d\d|DN3[1-7]\d\d|LND[12]50|CPC3[79]\d\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Every template the plugin creates in a new library.</summary>
    public static readonly TemplateInfo[] Templates = {
      new TemplateInfo { Name = TemplatePrefix + "RES", Kind = PartKind.Resistor },
      new TemplateInfo { Name = TemplatePrefix + "CAP", Kind = PartKind.Capacitor },
      new TemplateInfo { Name = TemplatePrefix + "CAP_POL", Kind = PartKind.CapacitorPolarized },
      new TemplateInfo { Name = TemplatePrefix + "IND", Kind = PartKind.Inductor },
      new TemplateInfo { Name = TemplatePrefix + "FB", Kind = PartKind.FerriteBead },
      new TemplateInfo { Name = TemplatePrefix + "DIODE", Kind = PartKind.Diode },
      new TemplateInfo { Name = TemplatePrefix + "SCHOTTKY", Kind = PartKind.Schottky },
      new TemplateInfo { Name = TemplatePrefix + "ZENER", Kind = PartKind.Zener },
      new TemplateInfo { Name = TemplatePrefix + "TVS", Kind = PartKind.Tvs },
      new TemplateInfo { Name = TemplatePrefix + "LED", Kind = PartKind.Led },
      new TemplateInfo { Name = TemplatePrefix + "NMOS", Kind = PartKind.Mosfet, Variant = "N" },
      new TemplateInfo { Name = TemplatePrefix + "PMOS", Kind = PartKind.Mosfet, Variant = "P" },
    };

    /// <summary>The template for a kind of part (and MOSFET channel type), or null.</summary>
    public static string TemplateNameFor(PartKind kind, string variant = null) =>
        Templates.FirstOrDefault(t => t.Kind == kind && t.Variant == variant)?.Name;

    /// <summary>
    /// Channel types of a MOSFET from its LCSC parameters: "N", "P", "NN", "PP" or "NP". Null when
    /// they cannot be told. "NP" (complementary pair) does not say which channel is which.
    /// </summary>
    public static string MosfetChannels(PartFacts f) {
      string number = f.Attr("Number", "Number of Channels", "Configuration") ?? "";
      string type = f.Attr("Type", "FET Type", "Transistor Type") ?? "";
      string text = $"{number} {type} {f.Description}";
      bool n = Regex.IsMatch(text, @"\bN[- ]?(channel|ch)\b|\bNMOS\b|N沟道", RegexOptions.IgnoreCase);
      bool p = Regex.IsMatch(text, @"\bP[- ]?(channel|ch)\b|\bPMOS\b|P沟道", RegexOptions.IgnoreCase);
      if (n && p) {
        return "NP";
      }
      if (!n && !p) {
        return null;
      }
      var count = Regex.Match(number, @"^\s*(\d)\s*[NP]", RegexOptions.IgnoreCase);
      bool dual = (count.Success && count.Groups[1].Value == "2") ||
                  Regex.IsMatch(text, @"\bdual\b", RegexOptions.IgnoreCase);
      string c = n ? "N" : "P";
      return dual ? c + c : c;
    }

    static bool Has(string s, params string[] words) =>
        s != null && words.Any(w => s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

    public static PartKind Classify(PartFacts f) {
      string cat = f.Category ?? "";
      string sub = f.SubCategory ?? "";

      if (Has(cat, "Resistor")) {
        if (Has(sub, "Network", "Array", "Potentiometer", "Variable", "Trimmer", "Thermistor", "Varistor")) {
          return PartKind.Other;
        }

        return PartKind.Resistor;
      }
      if (Has(cat, "Capacitor")) {
        if (Has(sub, "Network", "Array", "Trimmer", "Variable")) {
          return PartKind.Other;
        }

        if (Has(sub, "Tantalum", "Electrolytic", "Polymer", "Niobium", "Supercapacitor") ||
            Has(f.Attr("Polarity type", "Polarity"), "Polarized")) {
          return PartKind.CapacitorPolarized;
        }

        return PartKind.Capacitor;
      }
      if (Has(sub, "Ferrite Bead")) {
        return PartKind.FerriteBead;
      }

      if (Has(cat, "Inductor")) {
        if (Has(sub, "Common Mode", "Transformer", "Coupled", "Array")) {
          return PartKind.Other;
        }

        return PartKind.Inductor;
      }
      if (Has(cat, "Diode")) {
        if (Has(sub, "Bridge", "Array") || Has(f.Attr("Diode Configuration"), "Dual", "Series", "Common", "Pair", "2 ")) {
          return PartKind.Other;
        }

        if (Has(sub, "Zener")) {
          return PartKind.Zener;
        }

        if (Has(sub, "Schottky")) {
          return PartKind.Schottky;
        }

        if (Has(sub, "TVS")) {
          return PartKind.Tvs;
        }

        return PartKind.Diode;
      }
      if (Has(sub, "TVS", "ESD and Surge")) {
        // Multi-channel ESD arrays are not two-pin diodes
        var ch = f.Attr("Number of Channels");
        if (ch != null && ch != "1") {
          return PartKind.Other;
        }

        return PartKind.Tvs;
      }
      if (Has(sub, "LED Indication") || (Has(cat, "Optoelectronics") && Has(sub, "LED") && !Has(sub, "Driver", "Display", "Module", "Strip"))) {
        return PartKind.Led;
      }

      if (Has(sub, "Crystal") && !Has(sub, "Oscillator")) {
        return PartKind.Crystal;
      }

      if (Has(sub, "MOSFET") && !Has(sub, "Driver", "Module", "Array")) {
        return PartKind.Mosfet;
      }

      return PartKind.Other;
    }

    static string OtherPrefix(PartFacts f) {
      string cat = f.Category ?? "";
      string sub = f.SubCategory ?? "";
      if (Has(sub, "MOSFET")) {
        return "MOSFET";
      }

      if (Has(sub, "Bipolar", "BJT", "Transistor")) {
        return "BJT";
      }

      if (Has(cat, "Connector")) {
        return "CONN";
      }

      if (Has(sub, "Oscillator")) {
        return "OSC";
      }

      if (Has(sub, "Crystal")) {
        return "XTAL";
      }

      if (Has(sub, "Fuse")) {
        return "FUSE";
      }

      if (Has(cat, "Switch")) {
        return "SW";
      }

      if (Has(cat, "Resistor")) {
        return "RESNET";
      }

      if (Has(cat, "Capacitor")) {
        return "CAPNET";
      }

      if (Has(cat, "Inductor")) {
        return "MAGNETIC";
      }

      if (Has(cat, "Diode", "Circuit Protection")) {
        return "DIODE";
      }

      if (Has(cat, "Optoelectronics")) {
        return "OPTO";
      }

      if (Has(cat, "Relay")) {
        return "RELAY";
      }

      if (Has(cat, "Sensor")) {
        return "SENSOR";
      }

      if (Has(cat, "Module", "IoT", "RF")) {
        return "MODULE";
      }

      if (Has(cat, "Buzzer", "Audio", "Speaker")) {
        return "AUDIO";
      }

      if (Has(cat, "Crystals")) {
        return "XTAL";
      }

      return "IC";
    }

    /// <summary>Make a string safe for use in an Altium Design Item ID.</summary>
    public static string Sanitize(string s) {
      if (string.IsNullOrWhiteSpace(s)) {
        return null;
      }

      s = s.Replace("±", "").Replace("Ω", "R").Replace("µ", "u").Replace("μ", "u").Replace("℃", "C").Replace("°", "");
      s = Regex.Replace(s, @"\((mm|metric|inch)\)", "", RegexOptions.IgnoreCase);
      s = Regex.Replace(s, @"[\s,/\\\*\?""<>|:;'`]+", "-");
      s = Regex.Replace(s, @"[()\[\]{}]", "");
      s = Regex.Replace(s, "-{2,}", "-").Trim('-', '_');
      return s.Length == 0 ? null : s;
    }

    /// <summary>Remove a trailing Chinese name in brackets: "YAGEO(国巨)" -> "YAGEO".</summary>
    public static string CleanManufacturer(string m) {
      if (string.IsNullOrWhiteSpace(m)) {
        return m;
      }

      return Regex.Replace(m, @"\s*[\(（][^\)）]*[㐀-鿿][^\)）]*[\)）]\s*", "").Trim();
    }

    static string Join(params string[] parts) =>
        string.Join("_", parts.Select(Sanitize).Where(p => !string.IsNullOrEmpty(p)));

    static string ShortPackage(PartFacts f) {
      var p = f.Package ?? f.Attr("Supplier Footprint");
      if (string.IsNullOrWhiteSpace(p)) {
        return null;
      }
      // "0402(1005metric)" -> "0402"; "SMA(DO-214AC)" -> "SMA"
      var m = Regex.Match(p, @"^([0-9]{4})\b");
      if (m.Success) {
        return m.Groups[1].Value;
      }

      m = Regex.Match(p, @"^([A-Za-z0-9\-\.]+)\(");
      if (m.Success) {
        return m.Groups[1].Value;
      }

      return p;
    }

    public static PartNaming Name(PartFacts f) {
      var kind = Classify(f);
      string pkg = ShortPackage(f);
      string mpn = f.Mpn ?? f.Attr("Manufacturer Part");
      var n = new PartNaming { Kind = kind, TemplateName = kind == PartKind.Mosfet ? null : TemplateNameFor(kind) };

      switch (kind) {
        case PartKind.Resistor: {
            var ohms = EngValue.Parse(f.Attr("Resistance", "Value"));
            n.Value = ohms.HasValue ? EngValue.FormatResistance(ohms.Value) : null;
            string tol = EngValue.Tolerance(f.Attr("Tolerance"));
            string pwr = EngValue.FirstOf(f.Attr("Power(Watts)", "Power"));
            string tcr = EngValue.TempCoefficient(f.Attr("Temperature Coefficient"));
            n.DesignItemId = Join("RES", n.Value ?? mpn, tol, pwr, tcr, pkg);
            n.Comment = n.Value ?? mpn;
            n.Designator = "R?";
            n.Description = JoinSpace("Resistor", n.Value, tol, pwr, tcr, pkg, f.Attr("Type"));
            break;
          }
        case PartKind.Capacitor:
        case PartKind.CapacitorPolarized: {
            var farads = EngValue.Parse(f.Attr("Capacitance", "Value"));
            n.Value = farads.HasValue ? EngValue.FormatCapacitance(farads.Value) : null;
            string tol = EngValue.Tolerance(f.Attr("Tolerance"));
            string volts = EngValue.FirstOf(f.Attr("Voltage Rating", "Voltage Rated", "Rated Voltage"));
            string diel;
            if (kind == PartKind.CapacitorPolarized) {
              string sub = f.SubCategory ?? "";
              diel = Has(sub, "Tantalum") ? "TANT" : Has(sub, "Polymer") ? "POLY" : Has(sub, "Niobium") ? "NIOB"
                   : Has(sub, "Super") ? "SUPER" : "ELEC";
            } else {
              diel = EngValue.Dielectric(f.Attr("Temperature Coefficient", "Dielectric"));
            }
            n.DesignItemId = Join("CAP", n.Value ?? mpn, tol, volts, diel, pkg);
            n.Comment = n.Value ?? mpn;
            n.Designator = "C?";
            n.Description = JoinSpace(kind == PartKind.CapacitorPolarized ? "Polarized capacitor" : "Capacitor", n.Value, tol, volts, diel, pkg);
            break;
          }
        case PartKind.Inductor: {
            var h = EngValue.Parse(f.Attr("Inductance", "Value"));
            n.Value = h.HasValue ? EngValue.FormatInductance(h.Value) : null;
            string tol = EngValue.Tolerance(f.Attr("Tolerance"));
            string amps = EngValue.FirstOf(f.Attr("Rated Current", "Current Rating", "Saturation Current (Isat)", "Current - Saturation (Isat)"));
            n.DesignItemId = Join("IND", n.Value ?? mpn, tol, amps, pkg);
            n.Comment = n.Value ?? mpn;
            n.Designator = "L?";
            n.Description = JoinSpace("Inductor", n.Value, tol, amps, pkg);
            break;
          }
        case PartKind.FerriteBead: {
            string imp = EngValue.FirstOf(f.Attr("Impedance @ Frequency", "Impedance"));
            n.Value = imp?.Replace("Ω", "R");
            string amps = EngValue.FirstOf(f.Attr("Current Rating", "Rated Current"));
            n.DesignItemId = Join("FB", n.Value ?? mpn, amps, pkg);
            n.Comment = n.Value ?? mpn;
            n.Designator = "FB?";
            n.Description = JoinSpace("Ferrite bead", n.Value, amps, pkg);
            break;
          }
        case PartKind.Zener: {
            string vz = EngValue.FirstOf(f.Attr("Zener Voltage(Nom)", "Zener Voltage(Nom.)", "Zener Voltage"));
            string pd = EngValue.FirstOf(f.Attr("Pd - Power Dissipation", "Power Dissipation"));
            n.Value = vz;
            n.DesignItemId = Join("ZENER", vz, pd, mpn, pkg);
            n.Comment = vz ?? mpn;
            n.Designator = "D?";
            n.Description = JoinSpace("Zener diode", vz, pd, pkg, mpn);
            break;
          }
        case PartKind.Tvs: {
            string vrwm = EngValue.FirstOf(f.Attr("Reverse Stand-Off Voltage (Vrwm)", "Reverse Stand-Off Voltage(Vrwm)", "Reverse Stand-Off Voltage"));
            string pol = f.Attr("Polarity");
            string dir = Has(pol, "Bi") ? "BI" : Has(pol, "Uni") ? "UNI" : null;
            n.Value = vrwm;
            n.DesignItemId = Join("TVS", vrwm, dir, mpn, pkg);
            n.Comment = vrwm ?? mpn;
            n.Designator = "D?";
            n.Description = JoinSpace("TVS diode", vrwm, pol, pkg, mpn);
            // The TVS template is a unidirectional symbol: bidirectional parts, and parts whose
            // polarity is not stated, keep the EasyEDA symbol.
            if (dir != "UNI") {
              n.TemplateName = null;
            }
            break;
          }
        case PartKind.Diode:
        case PartKind.Schottky: {
            string vr = EngValue.FirstOf(f.Attr("Voltage - DC Reverse(Vr)", "Reverse Voltage (Vr)", "Voltage - DC Reverse (Vr)", "Reverse Voltage"));
            string io = EngValue.FirstOf(f.Attr("Current - Rectified", "Average Rectified Current (Io)", "Rectified Current"));
            n.Value = vr;
            n.DesignItemId = Join(kind == PartKind.Schottky ? "SCHOTTKY" : "DIODE", vr, io, mpn, pkg);
            n.Comment = vr ?? mpn;
            n.Designator = "D?";
            n.Description = JoinSpace(kind == PartKind.Schottky ? "Schottky diode" : "Diode", vr, io, pkg, mpn);
            break;
          }
        case PartKind.Led: {
            string color = EngValue.FirstOf(f.Attr("Illumination Color", "Emitted Color", "Color"));
            n.Value = color?.ToUpperInvariant();
            n.DesignItemId = Join("LED", n.Value, pkg, mpn);
            n.Comment = n.Value ?? mpn;
            n.Designator = "LED?";
            n.Description = JoinSpace("LED", color, pkg, mpn);
            break;
          }
        case PartKind.Crystal: {
            string freq = EngValue.FirstOf(f.Attr("Frequency", "Value"));
            string cl = EngValue.FirstOf(f.Attr("Load Capacitance"));
            n.Value = freq;
            n.DesignItemId = Join("XTAL", freq, cl, pkg, mpn);
            n.Comment = freq ?? mpn;
            n.Designator = "Y?";
            n.Description = JoinSpace("Crystal", freq, cl, pkg, mpn);
            break;
          }
        case PartKind.Mosfet: {
            // MOSFET_N_30V_5.8A_AO3400A_SOT-23: sorts by channel type, then voltage.
            string channels = MosfetChannels(f);
            string vds = EngValue.FirstOf(f.Attr("Drain to Source Voltage", "Drain Source Voltage (Vdss)"))?.TrimStart('-');
            string id = EngValue.FirstOf(f.Attr("Current - Continuous Drain(Id)", "Continuous Drain Current (Id)"))?.TrimStart('-');
            n.DesignItemId = Join("MOSFET", channels == "NN" ? "2N" : channels == "PP" ? "2P" : channels, vds, id, mpn, pkg);
            n.Comment = mpn ?? f.LcscCode;
            n.Designator = "Q?";
            n.Description = f.Description;
            n.Channels = channels?.Length ?? 1;
            // A complementary pair does not say which channel is N and which is P, and the
            // templates draw enhancement-mode devices: those parts keep the EasyEDA symbol.
            bool depletion = Regex.IsMatch($"{f.Description} {f.Attr("Type", "FET Type", "Mode")}",
                                           @"depletion", RegexOptions.IgnoreCase) ||
                             DepletionMpn.IsMatch(mpn ?? "");
            n.TemplateName = depletion ? null
                           : channels is "N" or "NN" ? TemplateNameFor(kind, "N")
                           : channels is "P" or "PP" ? TemplateNameFor(kind, "P") : null;
            break;
          }
        default: {
            n.DesignItemId = Join(OtherPrefix(f), mpn ?? f.LcscCode);
            n.Comment = mpn ?? f.LcscCode;
            n.Designator = null; // keep EasyEDA's designator prefix
            n.Description = f.Description;
            break;
          }
      }

      if (string.IsNullOrEmpty(n.DesignItemId)) {
        n.DesignItemId = Sanitize(mpn ?? f.LcscCode) ?? "PART";
      }

      if (string.IsNullOrEmpty(n.Description)) {
        n.Description = f.Description ?? mpn;
      }

      return n;
    }

    static string JoinSpace(params string[] parts) =>
        string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>
    /// The component Description: the MPN followed by the LCSC description, e.g.
    /// "CC0402KRX7R9BB333 Capacitance:33nF Tolerance:±10% Voltage Rated:50V ...". EasyEDA repeats
    /// some "Key:Value" pairs; consecutive duplicates are collapsed.
    /// </summary>
    public static string FullDescription(PartFacts facts, string description) {
      string text = (description ?? facts.Description ?? "").Trim();
      text = Regex.Replace(text, @"([A-Za-z][^:]{0,60}:\s?\S+)(\s+\1)+(?=\s|$)", "$1");
      string mpn = facts.Mpn ?? facts.Attr("Manufacturer Part");
      if (string.IsNullOrEmpty(mpn) || text.StartsWith(mpn, StringComparison.OrdinalIgnoreCase)) {
        return string.IsNullOrEmpty(text) ? mpn ?? "" : text;
      }

      return string.IsNullOrEmpty(text) ? mpn : $"{mpn} {text}";
    }

    /// <summary>
    /// Parameters written to the component for BOMs. Order matters only for readability in Altium.
    /// </summary>
    public static List<KeyValuePair<string, string>> BomParameters(PartFacts f, PartNaming n) {
      var list = new List<KeyValuePair<string, string>>();
      void Add(string k, string v) {
        if (!string.IsNullOrWhiteSpace(v)) {
          list.Add(new KeyValuePair<string, string>(k, v));
        }
      }
      Add("Value", n.Value);
      Add("Manufacturer", CleanManufacturer(f.Manufacturer ?? f.Attr("Manufacturer")));
      Add("Manufacturer Part Number", f.Mpn ?? f.Attr("Manufacturer Part"));
      Add("LCSC Part #", f.LcscCode ?? f.Attr("Supplier Part"));
      Add("JLCPCB Part Class", f.PartClass ?? f.Attr("JLCPCB Part Class"));
      Add("Package", f.Package ?? f.Attr("Supplier Footprint"));
      Add("Part Type", n.Kind.ToString());
      return list;
    }
  }
}
