using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EDP;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>
  /// Symbol templates for two-pin parts. Each template is an ordinary component in the schematic
  /// library named _TEMPLATE_RES, _TEMPLATE_CAP and so on. Edit a template once in Altium and every
  /// part imported afterwards uses its graphics, pin layout and designator/comment placement.
  /// "Apply Symbol Templates" re-applies the templates to parts that were already imported.
  ///
  /// Pins are matched by pin name: R, C, L and ferrite bead templates use pins named "1" and "2";
  /// diode, LED and TVS templates use "A" and "K"; the polarized capacitor template uses "+" and "-".
  /// </summary>
  public static class SymbolTemplates {
    /// <summary>Hidden parameter recording which template a part uses.</summary>
    public const string TemplateParameter = "EEL+ Template";

    /// <summary>Hidden parameter recording the template pin name to pad mapping, e.g. "A=2;K=1".</summary>
    public const string PinMapParameter = "EEL+ Pin Map";

    private static readonly string[] AnodeNames = { "A", "ANODE", "+", "AN" };
    private static readonly string[] CathodeNames = { "K", "C", "CATHODE", "-", "KA", "CA" };

    // ---------------------------------------------------------------------------------------------
    // Pin mapping
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Works out which pad number each template pin connects to, using the EasyEDA symbol.
    /// Returns null when the part cannot safely use a template (for example a polarized part whose
    /// polarity cannot be determined), in which case the EasyEDA symbol is used instead.
    /// </summary>
    public static Dictionary<string, string> BuildPinMap(PartKind kind, SymbolData eeSymbol) {
      var pins = eeSymbol?.Shapes?.OfType<EeSymbolPin>().ToList();
      if (pins == null || pins.Count != 2) {
        return null;
      }
      string Number(EeSymbolPin p) => p.Settings.SpicePinNumber?.Trim();
      string PinName(EeSymbolPin p) => p.Name?.Text?.Trim().ToUpperInvariant() ?? "";

      switch (kind) {
        case PartKind.Resistor:
        case PartKind.Capacitor:
        case PartKind.Inductor:
        case PartKind.FerriteBead: {
            // Non-polarized: keep the pad numbers in ascending order.
            var ordered = pins.OrderBy(p => Number(p), StringComparer.Ordinal).ToList();
            return new Dictionary<string, string> { ["1"] = Number(ordered[0]), ["2"] = Number(ordered[1]) };
          }
        case PartKind.CapacitorPolarized: {
            var plus = pins.FirstOrDefault(p => PinName(p) == "+");
            var minus = pins.FirstOrDefault(p => PinName(p) == "-");
            if (plus == null || minus == null) {
              plus = FindPinNearPlusSign(eeSymbol, pins);
              minus = pins.FirstOrDefault(p => p != plus);
            }
            if (plus == null || minus == null) {
              return null;
            }
            return new Dictionary<string, string> { ["+"] = Number(plus), ["-"] = Number(minus) };
          }
        case PartKind.Diode:
        case PartKind.Schottky:
        case PartKind.Zener:
        case PartKind.Tvs:
        case PartKind.Led: {
            var anode = pins.FirstOrDefault(p => AnodeNames.Contains(PinName(p)));
            var cathode = pins.FirstOrDefault(p => p != anode && CathodeNames.Contains(PinName(p)));
            if (anode != null && cathode != null) {
              return new Dictionary<string, string> { ["A"] = Number(anode), ["K"] = Number(cathode) };
            }
            if (kind == PartKind.Tvs) {
              // Bidirectional TVS diodes have unnamed pins and no polarity.
              var ordered = pins.OrderBy(p => Number(p), StringComparer.Ordinal).ToList();
              return new Dictionary<string, string> { ["A"] = Number(ordered[0]), ["K"] = Number(ordered[1]) };
            }
            return null;
          }
        default:
          return null;
      }
    }

    /// <summary>
    /// EasyEDA draws the "+" of a polarized capacitor as two short crossing polylines. Finds that
    /// mark and returns the pin closest to it.
    /// </summary>
    private static EeSymbolPin FindPinNearPlusSign(SymbolData symbol, List<EeSymbolPin> pins) {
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
          double vx = v.a.x, vcy = (v.a.y + v.b.y) / 2;
          if (Math.Abs(vx - cx) < 0.6 && Math.Abs(vcy - cy) < 0.6) {
            return pins.OrderBy(p => Math.Pow(p.Settings.PosX - cx, 2) + Math.Pow(p.Settings.PosY - cy, 2))
                       .First();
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

    public static string FormatPinMap(Dictionary<string, string> map) =>
        string.Join(";", map.Select(kvp => $"{kvp.Key}={kvp.Value}"));

    public static Dictionary<string, string> ParsePinMap(string text) {
      var map = new Dictionary<string, string>();
      foreach (var pair in (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
        int eq = pair.IndexOf('=');
        if (eq > 0) {
          map[pair.Substring(0, eq)] = pair.Substring(eq + 1);
        }
      }
      return map;
    }

    // ---------------------------------------------------------------------------------------------
    // Applying templates
    // ---------------------------------------------------------------------------------------------

    private static readonly HashSet<TObjectId> GraphicKinds = new HashSet<TObjectId> {
      TObjectId.ePin, TObjectId.eLine, TObjectId.eRectangle, TObjectId.eRoundRectangle,
      TObjectId.eArc, TObjectId.eEllipticalArc, TObjectId.eEllipse, TObjectId.ePolygon,
      TObjectId.ePolyline, TObjectId.eBezier, TObjectId.eLabel, TObjectId.ePie,
      TObjectId.eTextFrame, TObjectId.eImage, TObjectId.eNote,
    };

    /// <summary>Lists the direct children of a component.</summary>
    public static List<ISch_BasicContainer> Children(ISch_BasicContainer owner) {
      var list = new List<ISch_BasicContainer>();
      ISch_Iterator iterator = owner.SchIterator_Create();
      try {
        for (var obj = iterator.FirstSchObject(); obj != null; obj = iterator.NextSchObject()) {
          list.Add(obj);
        }
      } finally {
        owner.SchIterator_Destroy(ref iterator);
      }
      return list;
    }

    /// <summary>
    /// Replaces the graphics and pins of <paramref name="target"/> with copies of the template's,
    /// renumbers the pins with <paramref name="pinMap"/>, and copies the designator and comment
    /// placement. Parameters and footprint links of the target are kept.
    /// </summary>
    public static void Apply(ISch_Component template, ISch_Component target,
                             Dictionary<string, string> pinMap) {
      foreach (var child in Children(target).Where(c => GraphicKinds.Contains(c.GetState_ObjectId()))) {
        target.RemoveSchObject(child);
      }

      foreach (var child in Children(template)) {
        var kind = child.GetState_ObjectId();
        if (!GraphicKinds.Contains(kind)) {
          continue;
        }
        if (kind == TObjectId.ePin && child is ISch_Pin pin) {
          // Altium does not expose pin properties on replicated pins, so pins are rebuilt from
          // the template's pin instead of copied.
          target.AddSchObject(ClonePin(pin, pinMap));
        } else if (child.Replicate() is ISch_BasicContainer copy) {
          target.AddSchObject(copy);
        }
      }

      CopyTextPlacement(template.GetState_SchDesignator(), target.GetState_SchDesignator());
      CopyTextPlacement(template.GetState_SchComment(), target.GetState_SchComment());
      target.SetState_PinsMoveable(template.GetState_PinsMoveable());
      target.GraphicallyInvalidate();
    }

    private static ISch_Pin ClonePin(ISch_Pin source, Dictionary<string, string> pinMap) {
      var pin = AltiumApi.GlobalVars.SCHServer.SchObjectFactory(TObjectId.ePin,
          TObjectCreationMode.eCreate_Default) as ISch_Pin;
      if (pin == null) {
        throw new InvalidOperationException("Altium could not create a pin.");
      }
      string name = source.GetState_Name() ?? "";
      string designator = source.GetState_Designator();
      if (pinMap != null) {
        string key = pinMap.Keys.FirstOrDefault(
            k => string.Equals(k, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (key != null) {
          designator = pinMap[key];
        }
      }
      pin.SetState_OwnerPartId(source.GetState_OwnerPartId());
      pin.SetState_OwnerPartDisplayMode(source.GetState_OwnerPartDisplayMode());
      pin.SetState_Location(source.GetState_Location());
      pin.SetState_Orientation(source.GetState_Orientation());
      pin.SetState_PinLength(source.GetState_PinLength());
      pin.SetState_Name(name);
      pin.SetState_Designator(designator);
      pin.SetState_Electrical(source.GetState_Electrical());
      pin.SetState_ShowName(source.GetState_ShowName());
      pin.SetState_ShowDesignator(source.GetState_ShowDesignator());
      pin.SetState_IsHidden(source.GetState_IsHidden());
      pin.SetState_Color(source.GetState_Color());
      return pin;
    }

    private static void CopyTextPlacement(ISch_Parameter from, ISch_Parameter to) {
      if (from == null || to == null) {
        return;
      }
      to.SetState_Location(from.GetState_Location());
      to.SetState_Orientation(from.GetState_Orientation());
      to.SetState_Justification(from.GetState_Justification());
      to.SetState_FontId(from.GetState_FontId());
      to.SetState_IsHidden(from.GetState_IsHidden());
      to.SetState_ShowName(from.GetState_ShowName());
    }

    // ---------------------------------------------------------------------------------------------
    // Default templates
    // ---------------------------------------------------------------------------------------------

    /// <summary>Adds any missing _TEMPLATE_ components to the library. Returns how many were added.</summary>
    public static int EnsureTemplates(ISch_Lib lib) {
      int added = 0;
      foreach (var kind in PartClassifier.TemplatedKinds) {
        string name = PartClassifier.TemplateNameFor(kind);
        if (lib.GetState_SchComponentByLibRef(name) != null) {
          continue;
        }
        var component = CreateDefaultTemplate(kind, name);
        if (component != null) {
          lib.AddSchComponent(component);
          added++;
        }
      }
      return added;
    }

    private static ISch_Component CreateDefaultTemplate(PartKind kind, string name) {
      string designator = kind switch {
        PartKind.Resistor => "R?",
        PartKind.Capacitor or PartKind.CapacitorPolarized => "C?",
        PartKind.Inductor => "L?",
        PartKind.FerriteBead => "FB?",
        PartKind.Led => "LED?",
        _ => "D?",
      };
      var c = EESCH.CreateComponent(name, $"Symbol template for {kind}. Edit the graphics, pins and " +
                                          "text positions; keep the pin names.", designator);
      if (c == null) {
        return null;
      }
      var d = new SymbolDraw(c);

      switch (kind) {
        case PartKind.Resistor:
          d.Pin("1", 100, 0, TRotationBy90.eRotate180, 100);
          d.Pin("2", 300, 0, TRotationBy90.eRotate0, 100);
          d.Box(100, -40, 300, 40, filled: false);
          break;
        case PartKind.FerriteBead:
          d.Pin("1", 100, 0, TRotationBy90.eRotate180, 100);
          d.Pin("2", 300, 0, TRotationBy90.eRotate0, 100);
          d.Box(100, -30, 300, 30, filled: true);
          break;
        case PartKind.Capacitor:
          d.Pin("1", 170, 0, TRotationBy90.eRotate180, 170);
          d.Pin("2", 230, 0, TRotationBy90.eRotate0, 170);
          d.Line(170, -80, 170, 80, TSize.eSmall);
          d.Line(230, -80, 230, 80, TSize.eSmall);
          break;
        case PartKind.CapacitorPolarized:
          d.Pin("+", 170, 0, TRotationBy90.eRotate180, 170, designator: "1");
          d.Pin("-", 230, 0, TRotationBy90.eRotate0, 170, designator: "2");
          d.Line(170, -80, 170, 80, TSize.eSmall);
          d.Arc(330, 0, 100, 143, 217, TSize.eSmall);
          d.Line(110, 50, 140, 50, TSize.eSmall);   // "+" mark
          d.Line(125, 35, 125, 65, TSize.eSmall);
          break;
        case PartKind.Inductor:
          d.Pin("1", 100, 0, TRotationBy90.eRotate180, 100);
          d.Pin("2", 300, 0, TRotationBy90.eRotate0, 100);
          for (int i = 0; i < 4; ++i) {
            d.Arc(125 + 50 * i, 0, 25, 0, 180, TSize.eSmall);
          }
          break;
        default:
          // Diode family: anode on the left, cathode on the right.
          d.Pin("A", 150, 0, TRotationBy90.eRotate180, 150, designator: "1");
          d.Pin("K", 250, 0, TRotationBy90.eRotate0, 150, designator: "2");
          d.Triangle(150, -50, 150, 50, 250, 0);
          d.Line(250, -50, 250, 50, TSize.eSmall);
          if (kind == PartKind.Schottky) {
            d.Line(250, 50, 230, 50, TSize.eSmall);
            d.Line(230, 50, 230, 35, TSize.eSmall);
            d.Line(250, -50, 270, -50, TSize.eSmall);
            d.Line(270, -50, 270, -35, TSize.eSmall);
          } else if (kind == PartKind.Zener || kind == PartKind.Tvs) {
            d.Line(250, 50, 230, 60, TSize.eSmall);
            d.Line(250, -50, 270, -60, TSize.eSmall);
          } else if (kind == PartKind.Led) {
            d.Arrow(200, 60, 240, 100);
            d.Arrow(235, 50, 275, 90);
          }
          break;
      }

      d.PlaceDesignatorAndComment(150, 70, 150, -120);
      return c;
    }

    /// <summary>Small drawing helper for template graphics. Coordinates are in mils.</summary>
    private sealed class SymbolDraw {
      private readonly ISch_Component _component;
      private readonly ISch_ServerInterface _server = AltiumApi.GlobalVars.SCHServer;

      public SymbolDraw(ISch_Component component) {
        _component = component;
      }

      private static DXP.Point P(double x, double y) =>
          new DXP.Point { X = AltiumApi.MilsToCoord(x), Y = AltiumApi.MilsToCoord(y) };

      private T Create<T>(TObjectId id) where T : class, ISch_GraphicalObject {
        var obj = _server.SchObjectFactory(id, TObjectCreationMode.eCreate_Default) as T;
        if (obj != null) {
          obj.SetState_OwnerPartId(1);
          obj.SetState_OwnerPartDisplayMode(0);
        }
        return obj;
      }

      public void Pin(string name, double x, double y, TRotationBy90 orientation, double length,
                      string designator = null) {
        var pin = Create<ISch_Pin>(TObjectId.ePin);
        if (pin == null) {
          return;
        }
        pin.SetState_Location(P(x, y));
        pin.SetState_Orientation(orientation);
        pin.SetState_PinLength(AltiumApi.MilsToCoord(length));
        pin.SetState_Name(name);
        pin.SetState_Designator(designator ?? name);
        pin.SetState_Electrical(TPinElectrical.eElectricPassive);
        pin.SetState_ShowName(false);
        pin.SetState_ShowDesignator(false);
        pin.SetState_Color(0);
        _component.AddSchObject(pin);
      }

      public void Line(double x1, double y1, double x2, double y2, TSize width) {
        var line = Create<ISch_Line>(TObjectId.eLine);
        if (line == null) {
          return;
        }
        line.SetState_Location(P(x1, y1));
        line.SetState_Corner(P(x2, y2));
        line.SetState_LineWidth(width);
        line.SetState_Color(EESCH.RGB(0, 0, 128));
        _component.AddSchObject(line);
      }

      public void Box(double x1, double y1, double x2, double y2, bool filled) {
        var rect = Create<ISch_Rectangle>(TObjectId.eRectangle);
        if (rect == null) {
          return;
        }
        rect.SetState_Location(P(x1, y1));
        rect.SetState_Corner(P(x2, y2));
        rect.SetState_LineWidth(TSize.eSmall);
        rect.SetState_Color(EESCH.RGB(0, 0, 128));
        rect.SetState_AreaColor(filled ? EESCH.RGB(0, 0, 128) : EESCH.RGB(255, 255, 255));
        rect.SetState_IsSolid(filled);
        rect.SetState_Transparent(!filled);
        _component.AddSchObject(rect);
      }

      public void Arc(double cx, double cy, double radius, double startDeg, double endDeg, TSize width) {
        var arc = Create<ISch_Arc>(TObjectId.eArc);
        if (arc == null) {
          return;
        }
        arc.SetState_Location(P(cx, cy));
        arc.SetState_Radius(AltiumApi.MilsToCoord(radius));
        arc.SetState_StartAngle(startDeg);
        arc.SetState_EndAngle(endDeg);
        arc.SetState_LineWidth(width);
        arc.SetState_Color(EESCH.RGB(0, 0, 128));
        _component.AddSchObject(arc);
      }

      public void Triangle(double x1, double y1, double x2, double y2, double x3, double y3) {
        var poly = Create<ISch_Polygon>(TObjectId.ePolygon);
        if (poly == null) {
          return;
        }
        poly.SetState_VerticesCount(3);
        poly.SetState_Vertex(1, P(x1, y1));
        poly.SetState_Vertex(2, P(x2, y2));
        poly.SetState_Vertex(3, P(x3, y3));
        poly.SetState_LineWidth(TSize.eSmall);
        poly.SetState_Color(EESCH.RGB(0, 0, 128));
        poly.SetState_AreaColor(EESCH.RGB(0, 0, 128));
        poly.SetState_IsSolid(true);
        _component.AddSchObject(poly);
      }

      /// <summary>Light-emission arrow from (x1,y1) to (x2,y2) with a small head.</summary>
      public void Arrow(double x1, double y1, double x2, double y2) {
        Line(x1, y1, x2, y2, TSize.eSmall);
        Line(x2, y2, x2 - 15, y2, TSize.eSmall);
        Line(x2, y2, x2, y2 - 15, TSize.eSmall);
      }

      public void PlaceDesignatorAndComment(double dx, double dy, double cx, double cy) {
        var designator = _component.GetState_SchDesignator();
        designator?.SetState_Location(P(dx, dy));
        var comment = _component.GetState_SchComment();
        if (comment != null) {
          comment.SetState_Location(P(cx, cy));
          comment.SetState_IsHidden(false);
          comment.SetState_Text("*");
        }
      }
    }
  }
}
