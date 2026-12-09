using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace EasyEDA_Loader {
  /// <summary>
  /// Which footprint pads each template pin connects to. A template pin can own several pads (a
  /// MOSFET's drain is often pads 5 to 8 plus the thermal pad), and a part can have several
  /// sub-parts (a dual MOSFET becomes parts A and B).
  ///
  /// Stored on the component as the "EEL+ Pin Map" parameter, for example
  ///   "A=2;K=1"                                single part, one pad per pin
  ///   "G=4;S=1,2,3;D=5,6,7,8,9"                single part, several pads per pin
  ///   "1:G=6;1:S=1;1:D=2,5;2:G=4;2:S=3;2:D=2,5" two parts
  /// </summary>
  public sealed class PinAssignment {
    private readonly Dictionary<(int part, string pin), List<string>> _pads =
        new Dictionary<(int, string), List<string>>();

    public int PartCount { get; private set; } = 1;

    public void Add(int part, string pin, IEnumerable<string> pads) {
      var key = (part, Normalize(pin));
      if (!_pads.TryGetValue(key, out var list)) {
        _pads[key] = list = new List<string>();
      }
      foreach (string pad in pads) {
        if (!list.Contains(pad)) {
          list.Add(pad);
        }
      }
      list.Sort(PadOrder.Instance);
      PartCount = Math.Max(PartCount, part);
    }

    /// <summary>The pads for a template pin, or null when the pin is not in the map.</summary>
    public IReadOnlyList<string> PadsFor(int part, string pin) =>
        _pads.TryGetValue((part, Normalize(pin)), out var list) ? list : null;

    /// <summary>The pin names used by one part, upper case.</summary>
    public IEnumerable<string> PinNames(int part) =>
        _pads.Keys.Where(k => k.part == part).Select(k => k.pin);

    /// <summary>Every pad referenced by the map.</summary>
    public IEnumerable<string> AllPads => _pads.Values.SelectMany(v => v).Distinct();

    /// <summary>Template pins that connect to more than one pad, keyed by their first pad.</summary>
    public IEnumerable<IReadOnlyList<string>> MultiPadGroups =>
        _pads.Values.Where(v => v.Count > 1).GroupBy(v => v[0]).Select(g => (IReadOnlyList<string>)g.First());

    public string Format() => string.Join(";", _pads
        .OrderBy(kvp => kvp.Key.part)
        .Select(kvp => (PartCount > 1 ? $"{kvp.Key.part}:" : "") + $"{kvp.Key.pin}={string.Join(",", kvp.Value)}"));

    public static PinAssignment Parse(string text) {
      var map = new PinAssignment();
      foreach (string entry in (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
        int eq = entry.IndexOf('=');
        if (eq <= 0) {
          continue;
        }
        string key = entry.Substring(0, eq);
        int part = 1;
        int colon = key.IndexOf(':');
        if (colon > 0 && int.TryParse(key.Substring(0, colon), NumberStyles.Integer,
                                      CultureInfo.InvariantCulture, out int p)) {
          part = p;
          key = key.Substring(colon + 1);
        }
        map.Add(part, key, entry.Substring(eq + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
      }
      return map;
    }

    private static string Normalize(string pin) => (pin ?? "").Trim().ToUpperInvariant();

    /// <summary>Orders pad numbers numerically where possible ("2" before "10").</summary>
    public sealed class PadOrder : IComparer<string> {
      public static readonly PadOrder Instance = new PadOrder();

      public int Compare(string a, string b) {
        bool na = int.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ia);
        bool nb = int.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ib);
        if (na && nb) {
          return ia.CompareTo(ib);
        }
        return na != nb ? (na ? -1 : 1) : string.CompareOrdinal(a, b);
      }
    }
  }

  /// <summary>
  /// Works out a <see cref="PinAssignment"/> for a part from its EasyEDA symbol. EasyEDA symbol pin
  /// numbers are the footprint pad numbers, and pin names say what each pin is (A/K, +/-, G/D/S),
  /// so pins are matched by name, never by position or pin number. When the names do not identify
  /// every pin unambiguously the part keeps its EasyEDA symbol instead of a template.
  /// </summary>
  public static class PinAssigner {
    private static readonly HashSet<string> AnodeNames = new HashSet<string> { "A", "ANODE", "+", "AN" };
    private static readonly HashSet<string> CathodeNames = new HashSet<string> { "K", "C", "CATHODE", "-", "KA", "CA" };
    private static readonly HashSet<string> NoConnectNames = new HashSet<string> { "NC", "N.C.", "N/C", "DNC", "NC." };

    /// <summary>The result: an assignment, or the reason a template cannot be used.</summary>
    public sealed class Result {
      public PinAssignment Assignment { get; set; }
      public string Problem { get; set; }

      public static Result Fail(string problem) => new Result { Problem = problem };
    }

    public static Result Build(PartNaming naming, SymbolData symbol, FootprintData footprint) {
      var pins = symbol?.Shapes?.OfType<EeSymbolPin>()
          .Select(p => (number: p.Settings.SpicePinNumber?.Trim(), name: p.Name?.Text?.Trim() ?? ""))
          .Where(p => !string.IsNullOrEmpty(p.number))
          .ToList();
      if (pins == null || pins.Count == 0) {
        return Result.Fail("the EasyEDA symbol has no pins");
      }

      Result result = naming.Kind switch {
        PartKind.Resistor or PartKind.Capacitor or PartKind.Inductor or PartKind.FerriteBead =>
            TwoTerminal(pins),
        PartKind.CapacitorPolarized => PolarizedCapacitor(pins, symbol),
        PartKind.Diode or PartKind.Schottky or PartKind.Zener or PartKind.Led => ByRoles(pins, DiodeRole),
        PartKind.Tvs => Tvs(pins),
        PartKind.Mosfet => Mosfet(pins, naming.Channels),
        _ => Result.Fail("no template for this kind of part"),
      };
      return result.Assignment == null ? result : CheckAgainstFootprint(result, footprint);
    }

    /// <summary>Every pad the map uses must exist in the footprint; unused footprint pads are reported.</summary>
    private static Result CheckAgainstFootprint(Result result, FootprintData footprint) {
      var pads = footprint?.Shapes?.OfType<EeFootprintPad>()
          .Select(p => p.Number?.Trim()).Where(n => !string.IsNullOrEmpty(n))
          .ToHashSet(StringComparer.OrdinalIgnoreCase);
      if (pads == null || pads.Count == 0) {
        return result;
      }
      var missing = result.Assignment.AllPads.Where(p => !pads.Contains(p)).ToList();
      if (missing.Count > 0) {
        return Result.Fail($"symbol pin(s) {string.Join(", ", missing)} have no matching footprint pad");
      }
      var unused = pads.Except(result.Assignment.AllPads, StringComparer.OrdinalIgnoreCase).ToList();
      if (unused.Count > 0) {
        result.Problem = $"footprint pad(s) {string.Join(", ", unused.OrderBy(p => p, PinAssignment.PadOrder.Instance))} " +
                         "are not connected to any symbol pin (same as the EasyEDA symbol)";
      }
      return result;
    }

    private static Result TwoTerminal(List<(string number, string name)> pins) {
      if (pins.Count != 2) {
        return Result.Fail($"expected 2 pins, found {pins.Count}");
      }
      var ordered = pins.OrderBy(p => p.number, PinAssignment.PadOrder.Instance).ToList();
      var map = new PinAssignment();
      map.Add(1, "1", new[] { ordered[0].number });
      map.Add(1, "2", new[] { ordered[1].number });
      return new Result { Assignment = map };
    }

    private static Result PolarizedCapacitor(List<(string number, string name)> pins, SymbolData symbol) {
      var byName = ByRoles(pins, n => n == "+" ? "+" : n == "-" ? "-" : null);
      if (byName.Assignment != null) {
        // When the symbol also draws a "+" mark, it must agree with the pin names.
        string marked = PlusMark.NearestPin(symbol);
        if (marked != null && !byName.Assignment.PadsFor(1, "+").Contains(marked)) {
          return Result.Fail("the '+' pin name and the '+' mark in the EasyEDA symbol disagree");
        }
        return byName;
      }
      if (pins.Count != 2) {
        return Result.Fail($"expected 2 pins, found {pins.Count}");
      }
      string plus = PlusMark.NearestPin(symbol);
      if (plus == null) {
        return Result.Fail("cannot tell which pin is '+' (no pin names and no '+' mark)");
      }
      var map = new PinAssignment();
      map.Add(1, "+", new[] { plus });
      map.Add(1, "-", new[] { pins.First(p => p.number != plus).number });
      return new Result { Assignment = map };
    }

    private static string DiodeRole(string name) =>
        AnodeNames.Contains(name) ? "A" : CathodeNames.Contains(name) ? "K" : null;

    private static Result Tvs(List<(string number, string name)> pins) {
      var byName = ByRoles(pins, DiodeRole);
      if (byName.Assignment != null) {
        return byName;
      }
      // Bidirectional TVS diodes have unnamed pins and no polarity.
      if (pins.Count == 2 && pins.All(p => DiodeRole(p.name.ToUpperInvariant()) == null)) {
        var ordered = pins.OrderBy(p => p.number, PinAssignment.PadOrder.Instance).ToList();
        var map = new PinAssignment();
        map.Add(1, "A", new[] { ordered[0].number });
        map.Add(1, "K", new[] { ordered[1].number });
        return new Result { Assignment = map };
      }
      return byName;
    }

    /// <summary>
    /// Single-part assignment where every pin's name gives its role. Pins sharing a role (two
    /// cathode pads, four drain pads) all map to that role. Fails if any pin has an unknown name
    /// or a role has no pin.
    /// </summary>
    private static Result ByRoles(List<(string number, string name)> pins, Func<string, string> role) {
      var map = new PinAssignment();
      var roles = new HashSet<string>();
      foreach (var pin in pins) {
        string name = pin.name.ToUpperInvariant();
        if (NoConnectNames.Contains(name)) {
          continue;
        }
        string r = role(name);
        if (r == null) {
          return Result.Fail($"pin {pin.number} is named '{pin.name}', which does not identify it");
        }
        map.Add(1, r, new[] { pin.number });
        roles.Add(r);
      }
      return roles.Count >= 2 ? new Result { Assignment = map }
                              : Result.Fail("the pin names do not identify both terminals");
    }

    // ---------------------------------------------------------------------------------------------
    // MOSFETs
    // ---------------------------------------------------------------------------------------------

    private static readonly Regex MosfetPinName = new Regex(
        @"^(?<role>G|GATE|S|SOURCE|D|DRAIN)(?<n>\d)?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Maps G, D and S by pin name. Single MOSFETs often number repeated pins (S1, S2, S3 for three
    /// source pads); dual MOSFETs use the number for the channel (G1/S1/D1 and G2/S2/D2), and a
    /// drain shared by both channels is named "D1/D2". Pins named only by number, Kelvin-source
    /// pins and anything else unrecognised stop the template being used.
    /// </summary>
    private static Result Mosfet(List<(string number, string name)> pins, int channels) {
      var parsed = new List<(string pad, string role, int channel)>();
      foreach (var pin in pins) {
        string name = Regex.Replace(pin.name.ToUpperInvariant(), @"\s+", "");
        if (NoConnectNames.Contains(name)) {
          continue;
        }
        // "D(TAB)", "TAB(D)" and "D/TAB" name a drain tab.
        name = Regex.Replace(name, @"^(D\(TAB\)|TAB\(D\)|D/TAB)$", "D");
        foreach (string part in name.Split('/', ',', '&')) {
          var m = MosfetPinName.Match(part);
          if (!m.Success) {
            return Result.Fail($"pin {pin.number} is named '{pin.name}', which is not G, D or S");
          }
          int n = m.Groups["n"].Success ? m.Groups["n"].Value[0] - '0' : 0;
          parsed.Add((pin.number, m.Groups["role"].Value.Substring(0, 1), n));
        }
      }

      int gates = parsed.Count(p => p.role == "G");
      var map = new PinAssignment();
      if (channels <= 1) {
        if (gates != 1) {
          return Result.Fail($"a single MOSFET should have one gate pin, found {gates}");
        }
        foreach (var p in parsed) {
          map.Add(1, p.role, new[] { p.pad });
        }
      } else {
        // A drain or source named without a channel number ("D") is shared by every channel.
        if (gates != channels || parsed.Any(p => p.channel > channels || (p.channel == 0 && p.role == "G"))) {
          return Result.Fail("the dual MOSFET's pins are not numbered by channel (G1/D1/S1, G2/D2/S2)");
        }
        foreach (var p in parsed) {
          for (int part = 1; part <= channels; ++part) {
            if (p.channel == part || p.channel == 0) {
              map.Add(part, p.role, new[] { p.pad });
            }
          }
        }
      }
      for (int part = 1; part <= Math.Max(1, channels); ++part) {
        foreach (string role in new[] { "G", "D", "S" }) {
          if (map.PadsFor(part, role) == null) {
            return Result.Fail($"no {role} pin found{(channels > 1 ? $" for channel {part}" : "")}");
          }
        }
      }
      return new Result { Assignment = map };
    }

    // ---------------------------------------------------------------------------------------------
    // "+" mark detection for polarized capacitors
    // ---------------------------------------------------------------------------------------------

    private static class PlusMark {
      /// <summary>
      /// EasyEDA draws a polarized capacitor's "+" as two short crossing lines. Returns the number of
      /// the pin nearest that mark, or null when there is no mark.
      /// </summary>
      public static string NearestPin(SymbolData symbol) {
        var pins = symbol?.Shapes?.OfType<EeSymbolPin>().ToList();
        if (pins == null || pins.Count == 0) {
          return null;
        }
        var segments = symbol.Shapes.OfType<EeSymbolPolyline>()
            .Select(p => ParsePoints(p.Points))
            .Where(pts => pts.Count == 2)
            .Select(pts => (a: pts[0], b: pts[1]))
            .ToList();

        bool IsShort(((double x, double y) a, (double x, double y) b) s) =>
            Math.Abs(s.a.x - s.b.x) + Math.Abs(s.a.y - s.b.y) <= 8;

        var horizontals = segments.Where(s => s.a.y == s.b.y && s.a.x != s.b.x && IsShort(s)).ToList();
        var verticals = segments.Where(s => s.a.x == s.b.x && s.a.y != s.b.y && IsShort(s)).ToList();
        foreach (var h in horizontals) {
          double cx = (h.a.x + h.b.x) / 2, cy = h.a.y;
          foreach (var v in verticals) {
            if (Math.Abs(v.a.x - cx) < 0.6 && Math.Abs((v.a.y + v.b.y) / 2 - cy) < 0.6) {
              return pins.OrderBy(p => Math.Pow(p.Settings.PosX - cx, 2) + Math.Pow(p.Settings.PosY - cy, 2))
                         .First().Settings.SpicePinNumber?.Trim();
            }
          }
        }
        return null;
      }

      private static List<(double x, double y)> ParsePoints(string text) {
        var values = (text ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                             ? v : double.NaN)
            .ToList();
        var points = new List<(double, double)>();
        for (int i = 0; i + 1 < values.Count; i += 2) {
          points.Add((values[i], values[i + 1]));
        }
        return points;
      }
    }
  }
}
