using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace EasyEDA_Loader {
  /// <summary>
  /// One row of the results grid. Rows come either from the EasyEDA keyword search or from the
  /// JLCPCB parametric search; the EasyEDA data needed for import is fetched lazily.
  /// </summary>
  public sealed class ResultRow : INotifyPropertyChanged {
    private bool _addToLibrary;
    private bool _hasFootprint;
    private bool _has3d;

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Invoked whenever a row's check box changes.</summary>
    public System.Action<ResultRow> CheckedChanged { get; set; }

    public bool AddToLibrary {
      get => _addToLibrary;
      set {
        if (Set(ref _addToLibrary, value)) {
          CheckedChanged?.Invoke(this);
        }
      }
    }

    public bool HasFootprint { get => _hasFootprint; set => Set(ref _hasFootprint, value); }
    public bool Has3d { get => _has3d; set => Set(ref _has3d, value); }

    public string Lcsc { get; init; }
    public string Mpn { get; init; }
    public string Manufacturer { get; init; }
    public string Value { get; init; }
    public string Tolerance { get; init; }
    public string Rating { get; init; }
    public string Grade { get; init; }
    public string Package { get; init; }
    public int Stock { get; init; }
    public string PartClass { get; init; }
    public double? UnitPrice { get; init; }
    public string Description { get; init; }

    public string Price =>
        UnitPrice.HasValue ? "$" + UnitPrice.Value.ToString("0.0000", CultureInfo.InvariantCulture) : "";

    /// <summary>EasyEDA search data (part facts and parameters); null until fetched.</summary>
    public EasyedaApi.PartInfo PartInfo { get; set; }

    /// <summary>EasyEDA symbol/footprint JSON; null until fetched.</summary>
    public Root Component { get; set; }

    public static ResultRow FromEasyeda(EasyedaApi.PartInfo p) {
      var naming = p.Facts != null ? PartClassifier.Name(p.Facts) : null;
      var f = p.Facts ?? new PartFacts();
      string tcr = f.Attr("Temperature Coefficient");
      return new ResultRow {
        Tolerance = f.Attr("Tolerance"),
        Rating = f.Attr("Voltage Rating", "Voltage Rated", "Power(Watts)", "Voltage - DC Reverse(Vr)",
                        "Zener Voltage(Nom)", "Reverse Stand-Off Voltage (Vrwm)", "Drain to Source Voltage"),
        Grade = tcr,
        PartInfo = p,
        Lcsc = p.Part,
        Mpn = p.Name,
        Manufacturer = PartClassifier.CleanManufacturer(p.Facts?.Manufacturer),
        Value = naming?.Value,
        Package = p.Facts?.Package,
        Stock = p.Stock,
        PartClass = p.Facts?.PartClass?.Replace(" Part", ""),
        Description = p.Description,
        HasFootprint = p.HasFootprint,
        Has3d = p.Has3d,
      };
    }

    public static ResultRow FromJlcpcb(PassiveResult r) => new ResultRow {
      Lcsc = r.LcscCode,
      Mpn = r.Mpn,
      Manufacturer = r.Manufacturer,
      Value = r.Value,
      Tolerance = r.Tolerance,
      Rating = r.Voltage ?? r.Power,
      Grade = r.Dielectric ?? r.TempCoefficient,
      Package = r.Package,
      Stock = r.Stock,
      PartClass = r.PartClass,
      UnitPrice = r.UnitPrice,
      Description = r.Description,
      HasFootprint = true,
      Has3d = true,
    };

    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
      if (Equals(field, value)) {
        return false;
      }
      field = value;
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
      return true;
    }
  }
}
