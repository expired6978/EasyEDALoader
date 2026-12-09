using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EDP;
using SCH;

namespace EasyEDA_Loader {
  /// <summary>
  /// Symbol templates. Each template is an ordinary component in the schematic library named
  /// _TEMPLATE_RES, _TEMPLATE_CAP, _TEMPLATE_NMOS and so on. Edit a template once in Altium and
  /// every part imported afterwards uses its graphics, pin layout and designator/comment
  /// placement. "Apply Symbol Templates" re-applies the templates to parts already imported.
  ///
  /// Template pins are matched to pads by pin name (see <see cref="PinAssigner"/>): R, C, L and
  /// ferrite bead templates use pins named "1" and "2"; diode, LED and TVS templates "A" and "K";
  /// the polarized capacitor template "+" and "-"; MOSFET templates "G", "D" and "S".
  /// </summary>
  public static class SymbolTemplates {
    /// <summary>Hidden parameter recording which template a part uses.</summary>
    public const string TemplateParameter = "EEL+ Template";

    /// <summary>Hidden parameter recording the template pin to pad mapping, e.g. "G=4;S=1,2,3;D=5,6,7,8".</summary>
    public const string PinMapParameter = "EEL+ Pin Map";

    // ---------------------------------------------------------------------------------------------
    // Applying templates
    // ---------------------------------------------------------------------------------------------

    private static readonly HashSet<TObjectId> GraphicKinds = new HashSet<TObjectId> {
      TObjectId.ePin, TObjectId.eLine, TObjectId.eRectangle, TObjectId.eRoundRectangle,
      TObjectId.eArc, TObjectId.eEllipticalArc, TObjectId.eEllipse, TObjectId.ePolygon,
      TObjectId.ePolyline, TObjectId.eBezier, TObjectId.eLabel, TObjectId.ePie,
      TObjectId.eTextFrame, TObjectId.eImage, TObjectId.eNote,
    };

    /// <summary>
    /// The direct children of a component that are of the given kind. Altium's .NET wrappers claim
    /// every interface, so children must be told apart by object ID, never with "is"/"OfType".
    /// </summary>
    public static List<T> Children<T>(ISch_BasicContainer owner, TObjectId kind) where T : class =>
        Children(owner).Where(c => c.GetState_ObjectId() == kind).Select(c => c as T).Where(c => c != null).ToList();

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

    /// <summary>The pin names a template must have, upper case.</summary>
    public static IEnumerable<string> TemplatePinNames(ISch_Component template) =>
        Children<ISch_Pin>(template, TObjectId.ePin)
            .Select(p => (p.GetState_Name() ?? "").Trim().ToUpperInvariant())
            .Distinct();

    /// <summary>
    /// Checks that the template's pins are exactly the pins the assignment expects. Returns null
    /// when they match, otherwise a message naming the difference.
    /// </summary>
    public static string CheckTemplatePins(ISch_Component template, PinAssignment assignment) {
      var have = TemplatePinNames(template).ToHashSet();
      var want = assignment.PinNames(1).ToHashSet();
      for (int part = 2; part <= assignment.PartCount; ++part) {
        want.UnionWith(assignment.PinNames(part));
      }
      if (have.SetEquals(want)) {
        return null;
      }
      return $"template {template.GetState_LibReference()} has pins [{string.Join(", ", have.OrderBy(n => n))}] " +
             $"but needs [{string.Join(", ", want.OrderBy(n => n))}]";
    }

    /// <summary>
    /// Replaces the graphics and pins of <paramref name="target"/> with copies of the template's,
    /// one copy per part, numbers each pin with its first pad, and copies the designator and
    /// comment placement. Parameters and footprint links of the target are kept. Call
    /// <see cref="PadMapping.Apply"/> afterwards to connect pins that own several pads.
    /// </summary>
    /// <returns>The number of pins and drawing primitives now in the component.</returns>
    public static int Apply(ISch_Component template, ISch_Component target, PinAssignment assignment) {
      string problem = CheckTemplatePins(template, assignment);
      if (problem != null) {
        throw new InvalidOperationException(problem);
      }
      ClearGraphics(target);
      if (GraphicsCount(target) != 0) {
        throw new InvalidOperationException("Altium did not remove the old symbol graphics");
      }
      // Only multi-channel parts (dual MOSFETs) get extra parts: A, B, ...
      if (assignment.PartCount > 1 && target.GetState_PartCountNoPart0() < assignment.PartCount) {
        target.SetState_PartCountNoPart0(assignment.PartCount);
      }

      var source = Children(template).Where(c => GraphicKinds.Contains(c.GetState_ObjectId()) &&
                                                 ((ISch_GraphicalObject)c).GetState_OwnerPartId() <= 1)
                                     .ToList();
      for (int part = 1; part <= assignment.PartCount; ++part) {
        foreach (var child in source) {
          ISch_GraphicalObject copy;
          if (child.GetState_ObjectId() == TObjectId.ePin) {
            var pin = (ISch_Pin)child;
            // Altium does not expose pin properties on replicated pins, so pins are rebuilt.
            var pads = assignment.PadsFor(part, pin.GetState_Name());
            copy = ClonePin(pin, pads[0]);
          } else {
            copy = child.Replicate() as ISch_GraphicalObject;
          }
          if (copy == null) {
            continue;
          }
          copy.SetState_OwnerPartId(part);
          target.AddSchObject(copy);
        }
      }

      CopyTextPlacement(template.GetState_SchDesignator(), target.GetState_SchDesignator());
      CopyTextPlacement(template.GetState_SchComment(), target.GetState_SchComment());
      target.SetState_PinsMoveable(template.GetState_PinsMoveable());
      target.GraphicallyInvalidate();

      int expected = source.Count * assignment.PartCount;
      int actual = GraphicsCount(target);
      if (actual != expected) {
        throw new InvalidOperationException($"the symbol has {actual} pins/primitives after applying the template, expected {expected}");
      }
      return actual;
    }

    /// <summary>The number of pins and drawing primitives in a component.</summary>
    public static int GraphicsCount(ISch_Component component) =>
        Children(component).Count(c => GraphicKinds.Contains(c.GetState_ObjectId()));

    /// <summary>Removes every pin and drawing primitive, keeping parameters and models.</summary>
    public static void ClearGraphics(ISch_Component component) {
      foreach (var child in Children(component).Where(c => GraphicKinds.Contains(c.GetState_ObjectId()))) {
        component.RemoveSchObject(child);
      }
    }

    /// <summary>A new pin with the same geometry and settings as <paramref name="source"/>.</summary>
    public static ISch_Pin ClonePin(ISch_Pin source, string designator) {
      var pin = AltiumApi.GlobalVars.SCHServer.SchObjectFactory(TObjectId.ePin,
          TObjectCreationMode.eCreate_Default) as ISch_Pin;
      if (pin == null) {
        throw new InvalidOperationException("Altium could not create a pin.");
      }
      pin.SetState_OwnerPartId(source.GetState_OwnerPartId());
      pin.SetState_OwnerPartDisplayMode(source.GetState_OwnerPartDisplayMode());
      pin.SetState_Location(source.GetState_Location());
      pin.SetState_Orientation(source.GetState_Orientation());
      pin.SetState_PinLength(source.GetState_PinLength());
      pin.SetState_Name(source.GetState_Name() ?? "");
      pin.SetState_Designator(designator ?? source.GetState_Designator());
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
      foreach (var t in PartClassifier.Templates) {
        if (lib.GetState_SchComponentByLibRef(t.Name) != null) {
          continue;
        }
        var component = CreateDefaultTemplate(t.Kind, t.Variant, t.Name);
        if (component != null) {
          lib.AddSchComponent(component);
          added++;
        }
      }
      return added;
    }

    private static ISch_Component CreateDefaultTemplate(PartKind kind, string variant, string name) {
      string designator = kind switch {
        PartKind.Resistor => "R?",
        PartKind.Capacitor or PartKind.CapacitorPolarized => "C?",
        PartKind.Inductor => "L?",
        PartKind.FerriteBead => "FB?",
        PartKind.Led => "LED?",
        PartKind.Mosfet => "Q?",
        _ => "D?",
      };
      string pins = kind switch {
        PartKind.CapacitorPolarized => "+ and -",
        PartKind.Mosfet => "G, D and S",
        PartKind.Resistor or PartKind.Capacitor or PartKind.Inductor or PartKind.FerriteBead => "1 and 2",
        _ => "A and K",
      };
      var c = EESCH.CreateComponent(name, $"Symbol template for {(variant != null ? variant + "-channel " : "")}{kind}. " +
                                          $"Edit the graphics and text positions freely; keep the pins named {pins}.",
                                    designator);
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
        case PartKind.Mosfet:
          DrawMosfet(d, nChannel: variant != "P");
          d.PlaceDesignatorAndComment(420, 60, 420, -40);
          return c;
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

    /// <summary>
    /// Enhancement MOSFET with body diode. Gate on the left, drain at the top and source at the
    /// bottom; pin ends sit on the 100 mil grid at (0,0), (300,200) and (300,-200).
    /// </summary>
    private static void DrawMosfet(SymbolDraw d, bool nChannel) {
      d.Pin("G", 140, 0, TRotationBy90.eRotate180, 140);
      d.Pin("D", 300, 100, TRotationBy90.eRotate90, 100);
      d.Pin("S", 300, -100, TRotationBy90.eRotate270, 100);
      d.Line(140, -60, 140, 60, TSize.eSmall);                 // gate plate
      d.Line(170, 40, 170, 80, TSize.eSmall);                  // channel: drain segment
      d.Line(170, -20, 170, 20, TSize.eSmall);                 //          body segment
      d.Line(170, -80, 170, -40, TSize.eSmall);                //          source segment
      d.Line(170, 60, 300, 60, TSize.eSmall);                  // drain
      d.Line(300, 60, 300, 100, TSize.eSmall);
      d.Line(170, -60, 300, -60, TSize.eSmall);                // source
      d.Line(300, -60, 300, -100, TSize.eSmall);
      d.Line(170, 0, 300, 0, TSize.eSmall);                    // body tied to source
      d.Line(300, 0, 300, -60, TSize.eSmall);
      if (nChannel) {
        d.Triangle(175, 0, 215, 18, 215, -18);                 // arrow into the channel
      } else {
        d.Triangle(255, 0, 215, 18, 215, -18);                 // arrow out of the channel
      }
      d.Line(300, 60, 360, 60, TSize.eSmall);                  // body diode
      d.Line(360, 60, 360, -60, TSize.eSmall);
      d.Line(360, -60, 300, -60, TSize.eSmall);
      if (nChannel) {
        d.Triangle(340, -15, 380, -15, 360, 15);               // cathode towards the drain
        d.Line(340, 15, 380, 15, TSize.eSmall);
      } else {
        d.Triangle(340, 15, 380, 15, 360, -15);                // cathode towards the source
        d.Line(340, -15, 380, -15, TSize.eSmall);
      }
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
