using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using PCB;

namespace EasyEDA_Loader {
  public class EeFootprint3dModel : EeFootprintShape {
    public static EeFootprint3dModel FromString(string data) {
      var parts = data.Split(new[] { "~" }, StringSplitOptions.None);
      SvgNode node = JsonConvert.DeserializeObject<SvgNode>(parts[1]);
      var originParts = node.Attrs.COrigin.Split(new[] { "," }, StringSplitOptions.None);
      var rotationParts = node.Attrs.CRotation.Split(new[] { "," }, StringSplitOptions.None);

      double CenterX = double.Parse(originParts[0], System.Globalization.CultureInfo.InvariantCulture);
      double CenterY = double.Parse(originParts[1], System.Globalization.CultureInfo.InvariantCulture);

      // The outline3D child nodes trace the model's footprint on the canvas; the centre of their
      // bounding box is where EasyEDA draws the model. "c_origin" is sometimes unrelated to the
      // part (e.g. C19632011), which sent models far off the footprint, so prefer the outline.
      if (OutlineCentre(node) is (double ox, double oy)) {
        CenterX = ox;
        CenterY = oy;
      }

      return new EeFootprint3dModel {
        Name = node.Attrs.Title,
        Uuid = node.Attrs.Uuid,
        Height = ConvertToMM(double.Parse(node.Attrs.CHeight, System.Globalization.CultureInfo.InvariantCulture)),
        Width = ConvertToMM(double.Parse(node.Attrs.CWidth, System.Globalization.CultureInfo.InvariantCulture)),
        Translation = new Vec3 {
          X = ConvertToMM(CenterX),
          Y = ConvertToMM(CenterY),
          Z = ConvertToMM(double.Parse(node.Attrs.Z, System.Globalization.CultureInfo.InvariantCulture))
        },
        Rotation = new Vec3 {
          X = double.Parse(rotationParts[0], System.Globalization.CultureInfo.InvariantCulture),
          Y = double.Parse(rotationParts[1], System.Globalization.CultureInfo.InvariantCulture),
          Z = double.Parse(rotationParts[2], System.Globalization.CultureInfo.InvariantCulture)
        }
      };
    }
    private static (double, double)? OutlineCentre(SvgNode node) {
      double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
      foreach (var child in node.ChildNodes ?? new System.Collections.Generic.List<ChildNode>()) {
        var values = (child.Attrs?.Points ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < values.Length; i += 2) {
          if (double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
              double.TryParse(values[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)) {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
          }
        }
      }
      if (minX > maxX || minY > maxY) {
        return null;
      }
      return ((minX + maxX) / 2, (minY + maxY) / 2);
    }

    /// <summary>
    /// Where the model's geometry sits relative to its own origin once rotated as Altium will
    /// rotate it: the XY centre of its bounding box and its lowest Z. Uses the OBJ mesh, which
    /// shares the STEP file's coordinates.
    /// </summary>
    public async Task<(double centreX, double centreY, double minZ)> GetMeshPlacementAsync(EeFootprintContext ctx) {
      byte[] model = ctx.RawModelTask != null
          ? await ctx.RawModelTask.ConfigureAwait(false)
          : await new EasyedaApi().LoadRawModelAsync(Uuid, ctx.CancelToken).ConfigureAwait(false);
      return MeshPlacement(Encoding.UTF8.GetString(model), Rotation);
    }

    /// <summary>Rotates every OBJ vertex (X, then Y, then Z, in degrees) and measures the result.</summary>
    public static (double centreX, double centreY, double minZ) MeshPlacement(string obj, Vec3 rotation) {
      double rx = rotation.X * Math.PI / 180, ry = rotation.Y * Math.PI / 180, rz = rotation.Z * Math.PI / 180;
      double cx = Math.Cos(rx), sx = Math.Sin(rx), cy = Math.Cos(ry), sy = Math.Sin(ry);
      double cz = Math.Cos(rz), sz = Math.Sin(rz);
      double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
      double minZ = double.MaxValue;

      using var reader = new StringReader(obj);
      string line;
      while ((line = reader.ReadLine()) != null) {
        if (!line.StartsWith("v ", StringComparison.Ordinal)) {
          continue;
        }
        var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
            !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)) {
          continue;
        }
        // Rotate about X, then Y, then Z.
        double y1 = y * cx - z * sx, z1 = y * sx + z * cx;
        double x2 = x * cy + z1 * sy, z2 = -x * sy + z1 * cy;
        double x3 = x2 * cz - y1 * sz, y3 = x2 * sz + y1 * cz;
        minX = Math.Min(minX, x3);
        maxX = Math.Max(maxX, x3);
        minY = Math.Min(minY, y3);
        maxY = Math.Max(maxY, y3);
        minZ = Math.Min(minZ, z2);
      }
      if (minZ == double.MaxValue) {
        throw new InvalidDataException("No vertices found in the OBJ model.");
      }
      return ((minX + maxX) / 2, (minY + maxY) / 2, minZ);
    }

    public override bool AddToComponent(IPCB_LibComponent c, EeFootprintContext ctx) {
      if (!ctx.Include3dModel) {
        return true;
      }

      string temp = Path.Combine(Path.GetTempPath(), $"{Uuid}.step");
      try {
        var api = new EasyedaApi();
        var modelTask = ctx.ModelTask ?? api.LoadModelAsync(Uuid, ctx.CancelToken);
        var meshTask = Task.Run(() => GetMeshPlacementAsync(ctx));
        Task.WhenAll(modelTask, meshTask).GetAwaiter().GetResult();
        var (centreX, centreY, minZ) = meshTask.Result;

        File.WriteAllBytes(temp, modelTask.Result);

        // EasyEDA draws the model with the centre of its outline on the outline3D centre and its
        // lowest point on the board (plus EasyEDA's Z offset). Place the model origin so the
        // rotated geometry ends up exactly there.
        double x = ConvertX(Translation.X, ctx) - centreX;
        double y = ConvertY(Translation.Y, ctx) - centreY;
        double z = Translation.Z - minZ;
        var body = EEPCB.CreateComponentBody(c, temp, Rotation.X, Rotation.Y, Rotation.Z, x, y, z);
        if (body == null) {
          throw new InvalidDataException($"Altium could not load the STEP model '{Name}'.");
        }
        EEPCB.AddToPCB(c, body);
      } catch (Exception ex) {
        if (ctx.Exception != null && !ctx.Exception(ex)) {
          return false;
        }
      } finally {
        try { File.Delete(temp); } catch (IOException) { }
      }

      return true;
    }

    public string Name { get; set; }
    public string Uuid { get; set; }
    public double Height { get; set; }
    public double Width { get; set; }
    public Vec3 Translation { get; set; }
    public Vec3 Rotation { get; set; }
    public string Raw { get; set; }
    public byte[] Step { get; set; }
  }

}
