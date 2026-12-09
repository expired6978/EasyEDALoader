using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PCB;

namespace EasyEDA_Loader {
  /// <summary>
  /// Checks footprints pad by pad. A footprint that is missing a pad, has a pad in the wrong place
  /// or has a pad of a shape the plugin cannot draw is never used: the pins of the symbol would
  /// then connect to the wrong copper, and nothing in Altium would point at the cause.
  /// </summary>
  internal static class FootprintCheck {
    /// <summary>A pad: its number, position relative to the centre of all pads, size and rotation.</summary>
    internal sealed class Pad {
      public string Name { get; set; }
      public double X { get; set; }
      public double Y { get; set; }
      public double XSize { get; set; }
      public double YSize { get; set; }
      public double Rotation { get; set; }

      public override string ToString() =>
          string.Format(CultureInfo.InvariantCulture, "{0} at ({1:0.###}, {2:0.###}) mm", Name, X, Y);
    }

    private static readonly HashSet<string> PadShapes = new HashSet<string> { "RECT", "OVAL", "ELLIPSE" };
    private static readonly HashSet<string> CopperLayers = new HashSet<string> { "TopLayer", "BottomLayer", "Multi-Layer" };

    /// <summary>The first pad the plugin cannot create exactly, described for the user, or null.</summary>
    public static string UnsupportedPad(FootprintData footprint) {
      foreach (var pad in Pads(footprint)) {
        if (!PadShapes.Contains(pad.Shape ?? "")) {
          return $"pad {pad.Number} has a {pad.Shape?.ToLowerInvariant() ?? "unknown"} shape, which the plugin cannot draw";
        }
        string layer = footprint.Layers?.GetLayer(pad.Layer ?? "")?.Name;
        if (layer == null || !CopperLayers.Contains(layer)) {
          return $"pad {pad.Number} is on layer '{layer ?? pad.Layer}', not a copper layer";
        }
      }
      return null;
    }

    /// <summary>The pads the footprint should have, from the EasyEDA data.</summary>
    public static List<Pad> Expected(FootprintData footprint, EeFootprintContext ctx) =>
        Centre(Pads(footprint).Select(p => new Pad {
          Name = (p.Number ?? "").Trim(),
          X = EeFootprintShape.ConvertX(p.CenterX, ctx),
          Y = EeFootprintShape.ConvertY(p.CenterY, ctx),
          XSize = p.Width,
          YSize = p.Height,
          Rotation = p.Rotation,
        }).ToList());

    /// <summary>The pads an Altium footprint actually has.</summary>
    public static List<Pad> Actual(IPCB_LibComponent footprint) {
      var list = new List<Pad>();
      // The iterator can return a primitive more than once (the importer registers each one with
      // the library and with the footprint), so pads are told apart by their object handle.
      var seen = new HashSet<string>(StringComparer.Ordinal);
      int visits = 0;
      var iterator = footprint.GroupIterator_Create();
      try {
        iterator.AddFilter_ObjectSet(new TObjectSet(TObjectId.ePadObject));
        for (var obj = iterator.FirstPCBObject(); obj != null; obj = iterator.NextPCBObject()) {
          if (obj.GetState_ObjectID() != TObjectId.ePadObject || obj is not IPCB_Pad pad) {
            continue;
          }
          ++visits;
          string handle = obj.GetState_Handle();
          if (string.IsNullOrEmpty(handle)) {
            handle = obj.GetState_UniqueId();
          }
          if (!string.IsNullOrEmpty(handle) && !seen.Add(handle)) {
            continue;
          }
          list.Add(new Pad {
            Name = (pad.GetState_Name() ?? "").Trim(),
            X = AltiumApi.CoordToMm(pad.GetState_XLocation() - footprint.GetState_XLocation()),
            Y = AltiumApi.CoordToMm(pad.GetState_YLocation() - footprint.GetState_YLocation()),
            XSize = AltiumApi.CoordToMm(pad.GetState_TopXSize()),
            YSize = AltiumApi.CoordToMm(pad.GetState_TopYSize()),
            Rotation = pad.GetState_Rotation(),
          });
        }
      } finally {
        footprint.GroupIterator_Destroy(ref iterator);
      }
      Log.Info($"Footprint {footprint.GetState_Pattern()}: {list.Count} pads ({visits} visits)");
      return Centre(list);
    }

    /// <summary>
    /// Returns null when every expected pad is present once, with its number, in its place (and,
    /// with <paramref name="sizes"/>, with its size and rotation); otherwise the first difference.
    /// </summary>
    public static string Compare(List<Pad> expected, List<Pad> actual, bool sizes) {
      const double Tolerance = 0.01;  // mm
      if (expected.Count == 0) {
        return "the EasyEDA footprint has no pads";
      }
      if (expected.Count != actual.Count) {
        return $"it has {actual.Count} pads, the EasyEDA footprint has {expected.Count}";
      }
      var unused = new List<Pad>(actual);
      foreach (var want in expected) {
        var match = unused.FirstOrDefault(p =>
            string.Equals(p.Name, want.Name, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(p.X - want.X) <= Tolerance && Math.Abs(p.Y - want.Y) <= Tolerance &&
            (!sizes || (Math.Abs(p.XSize - want.XSize) <= Tolerance && Math.Abs(p.YSize - want.YSize) <= Tolerance &&
                        AngleDifference(p.Rotation, want.Rotation) <= 0.01)));
        if (match == null) {
          return $"pad {want} is missing or different";
        }
        unused.Remove(match);
      }
      return null;
    }

    private static IEnumerable<EeFootprintPad> Pads(FootprintData footprint) =>
        footprint?.Shapes?.OfType<EeFootprintPad>() ?? Enumerable.Empty<EeFootprintPad>();

    /// <summary>Positions relative to the centre of all pads, so the footprint origin does not matter.</summary>
    private static List<Pad> Centre(List<Pad> pads) {
      if (pads.Count == 0) {
        return pads;
      }
      double cx = pads.Average(p => p.X), cy = pads.Average(p => p.Y);
      foreach (var pad in pads) {
        pad.X -= cx;
        pad.Y -= cy;
      }
      return pads;
    }

    private static double AngleDifference(double a, double b) {
      double d = Math.Abs(((a - b) % 360 + 360) % 360);
      return Math.Min(d, 360 - d);
    }
  }
}
