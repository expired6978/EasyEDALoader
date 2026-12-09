using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json;
using PCB;

namespace EasyEDA_Loader {
  public class EeFootprintContext {
    public BoundingBoxMm Box { get; set; }
    public EeFootprintLayers Layers { get; set; }
    public Func<Exception, bool> Exception { get; set; }
    public CancellationToken CancelToken { get; set; }
    public Task<byte[]> ModelTask { get; set; }
    public Task<byte[]> RawModelTask { get; set; }

    /// <summary>
    /// Footprint origin in EasyEDA canvas millimetres. Null means the centre of the bounding box
    /// (the original behaviour); importing sets it to EasyEDA's own origin so the Altium origin
    /// matches the part centre used for JLCPCB pick-and-place.
    /// </summary>
    public double? OriginX { get; set; }
    public double? OriginY { get; set; }

    /// <summary>Uses the footprint's EasyEDA origin when it falls inside its bounding box.</summary>
    public void UseFootprintOrigin(FootprintData footprint) {
      var head = footprint?.Head;
      var box = footprint?.BoundingBox;
      if (head == null || box == null) {
        return;
      }
      const double Tolerance = 0.01;
      bool inside = head.X >= box.X - Tolerance && head.X <= box.X + box.Width + Tolerance &&
                    head.Y >= box.Y - Tolerance && head.Y <= box.Y + box.Height + Tolerance;
      if (inside) {
        OriginX = head.X;
        OriginY = head.Y;
      }
    }
    /// <summary>When false the 3D model is skipped entirely.</summary>
    public bool Include3dModel { get; set; } = true;
  }
  [JsonConverter(typeof(EeFootprintShapeConverter))]
  public class EeFootprintShape : EeShape {
    public virtual List<UIElement> AddToCanvas(Canvas c, EeFootprintContext context) {
      return new List<UIElement>();
    }

    public virtual bool AddToComponent(IPCB_LibComponent c, EeFootprintContext context) {
      return true;
    }

    public static double ConvertX(double x, EeFootprintContext ctx) {
      return x - (ctx.OriginX ?? ctx.Box.X + ctx.Box.Width / 2);
    }

    public static double ConvertY(double y, EeFootprintContext ctx) {
      return (ctx.OriginY ?? ctx.Box.Y + ctx.Box.Height / 2) - y;
    }

    public static double ConvertAngle(double rot, EeFootprintContext ctx) {
      return (360 - rot) % 360;
    }
  }

  public class EeFootprintLayerException : Exception { }

}
