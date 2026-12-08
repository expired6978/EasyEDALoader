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
    public async Task<double> GetZOffsetFromOrigin(EeFootprintContext ctx) {
      double? minZ = null;

      byte[] model = ctx.RawModelTask != null ? await ctx.RawModelTask.ConfigureAwait(false) : await new EasyedaApi().LoadRawModelAsync(Uuid, ctx.CancelToken).ConfigureAwait(false);

      using var reader = new StringReader(Encoding.UTF8.GetString(model));

      string line;
      while ((line = reader.ReadLine()) != null) {
        if (line.StartsWith("v ", StringComparison.OrdinalIgnoreCase)) {
          var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
          if (parts.Length >= 4 &&
              double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)) {
            if (!minZ.HasValue || z < minZ) {
              minZ = z;
            }
          }
        }
      }

      if (!minZ.HasValue) {
        throw new InvalidDataException("No vertices found in OBJ file.");
      }

      return Math.Abs(minZ.Value);
    }

    public override bool AddToComponent(IPCB_LibComponent c, EeFootprintContext ctx) {
      if (!ctx.Include3dModel) {
        return true;
      }

      string temp = Path.Combine(Path.GetTempPath(), $"{Uuid}.step");
      try {
        var api = new EasyedaApi();
        var modelTask = ctx.ModelTask ?? api.LoadModelAsync(Uuid, ctx.CancelToken);
        var heightTask = Task.Run(() => GetZOffsetFromOrigin(ctx));
        Task.WhenAll(modelTask, heightTask).GetAwaiter().GetResult();

        File.WriteAllBytes(temp, modelTask.Result);

        // EasyEDA positions a model so that the centre of its XY outline sits on the
        // "c_origin" point. STEP files often have their origin at a corner instead, which
        // made models land up and to the right of the footprint. The body is therefore
        // placed first and then moved so its outline centre matches c_origin exactly.
        // Z is the model's lowest vertex plus EasyEDA's Z offset.
        double x = ConvertX(Translation.X, ctx);
        double y = ConvertY(Translation.Y, ctx);
        var body = EEPCB.CreateComponentBody(c, temp, Rotation.X, Rotation.Y, Rotation.Z, x, y, Translation.Z + heightTask.Result);
        if (body == null) {
          throw new InvalidDataException($"Altium could not load the STEP model '{Name}'.");
        }

        EEPCB.AddToPCB(c, body);
        EEPCB.CenterBodyOn(c, body, x, y);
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
