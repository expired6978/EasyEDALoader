using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EasyEDA_Loader {
  /// <summary>The two SMD part families the parametric search supports.</summary>
  public enum PassiveFamily {
    Resistor,
    Capacitor,
  }

  /// <summary>Filters for the parametric resistor/capacitor search. Null means "any".</summary>
  public class PassiveQuery {
    public PassiveFamily Family { get; set; }

    /// <summary>Value in ohms or farads.</summary>
    public double? Value { get; set; }

    /// <summary>Package code such as "0402".</summary>
    public string Package { get; set; }

    /// <summary>Tolerance as displayed by JLCPCB, e.g. "±1%".</summary>
    public string Tolerance { get; set; }

    /// <summary>Minimum voltage rating in volts (capacitors).</summary>
    public double? MinVoltage { get; set; }

    /// <summary>Dielectric such as "X7R" or "C0G" (capacitors).</summary>
    public string Dielectric { get; set; }

    /// <summary>Minimum power rating in watts (resistors).</summary>
    public double? MinPower { get; set; }

    /// <summary>Temperature coefficient such as "±100ppm/℃" (resistors).</summary>
    public string TempCoefficient { get; set; }

    public bool InStockOnly { get; set; } = true;
    public bool BasicOnly { get; set; }
  }

  /// <summary>One row of the parametric search results.</summary>
  public class PassiveResult {
    public string LcscCode { get; set; }
    public string Mpn { get; set; }
    public string Manufacturer { get; set; }
    public string Package { get; set; }
    public string Value { get; set; }
    public string Tolerance { get; set; }
    public string Voltage { get; set; }
    public string Power { get; set; }
    public string Dielectric { get; set; }
    public string TempCoefficient { get; set; }
    public int Stock { get; set; }
    public bool IsBasic { get; set; }
    public bool IsPreferred { get; set; }
    public double? UnitPrice { get; set; }
    public string Description { get; set; }

    public string PartClass => IsBasic ? "Basic" : IsPreferred ? "Preferred" : "Extended";
  }

  /// <summary>
  /// Parametric search against the public JLCPCB parts library API (the same API behind
  /// jlcpcb.com/parts). Values that the API cannot filter on are filtered client side.
  /// </summary>
  public class JlcpcbApi {
    private const string SearchUrl =
        "https://jlcpcb.com/api/overseas-pcb-order/v1/shoppingCart/smtGood/selectSmtComponentList/v2";

    private const int PageSize = 100;
    private const int MaxPages = 5;

    public static string CategoryName(PassiveFamily family) =>
        family == PassiveFamily.Resistor ? "Chip Resistor - Surface Mount"
                                         : "Multilayer Ceramic Capacitors MLCC - SMD/SMT";

    public static string ParentCategoryName(PassiveFamily family) =>
        family == PassiveFamily.Resistor ? "Resistors" : "Capacitors";

    /// <summary>
    /// Runs the search, following pages until enough matching parts are found. Results are sorted
    /// with Basic parts first, then by stock.
    /// </summary>
    public async Task<List<PassiveResult>> SearchAsync(PassiveQuery query, int maxResults,
                                                       CancellationToken token) {
      string keyword = BuildKeyword(query);
      var (first, total) = await FetchPageAsync(query, keyword, 1, token).ConfigureAwait(false);
      var results = first.Where(r => Matches(r, query)).ToList();
      int pages = Math.Min(MaxPages, (total + PageSize - 1) / PageSize);
      if (pages > 1 && results.Count < maxResults) {
        var rest = await Task.WhenAll(Enumerable.Range(2, pages - 1)
            .Select(page => FetchPageAsync(query, keyword, page, token))).ConfigureAwait(false);
        results.AddRange(rest.SelectMany(r => r.items).Where(r => Matches(r, query)));
      }
      return results
          .GroupBy(r => r.LcscCode).Select(g => g.First())
          .OrderByDescending(r => r.IsBasic)
          .ThenByDescending(r => r.IsPreferred)
          .ThenByDescending(r => r.Stock)
          .Take(maxResults)
          .ToList();
    }

    /// <summary>The free-text part of the query; exact matching happens in <see cref="Matches"/>.</summary>
    public static string BuildKeyword(PassiveQuery q) {
      var words = new List<string>();
      if (q.Value.HasValue) {
        words.Add(q.Family == PassiveFamily.Resistor ? EngValue.JlcResistance(q.Value.Value)
                                                     : EngValue.FormatCapacitance(q.Value.Value));
      }
      if (!string.IsNullOrEmpty(q.Tolerance)) {
        words.Add(q.Tolerance);
      }
      if (q.Family == PassiveFamily.Capacitor && !string.IsNullOrEmpty(q.Dielectric)) {
        // JLCPCB lists C0G parts as "C0G" or "NP0"; searching either narrows too much.
        if (q.Dielectric != "C0G") {
          words.Add(q.Dielectric);
        }
      }
      return words.Count == 0 ? null : string.Join(" ", words);
    }

    private static async Task<(List<PassiveResult> items, int total)> FetchPageAsync(
        PassiveQuery q, string keyword, int page, CancellationToken token) {
      var body = new JObject {
        ["currentPage"] = page,
        ["pageSize"] = PageSize,
        ["searchSource"] = "search",
        ["keyword"] = keyword,
        ["firstSortName"] = ParentCategoryName(q.Family),
        ["secondSortName"] = CategoryName(q.Family),
        ["componentAttributeList"] = new JArray(),
        ["stockFlag"] = q.InStockOnly,
      };
      if (!string.IsNullOrEmpty(q.Package)) {
        body["componentSpecificationList"] = new JArray(q.Package);
      }
      if (q.BasicOnly) {
        body["componentLibraryType"] = "base";
      }

      using var request = new HttpRequestMessage(HttpMethod.Post, SearchUrl) {
        Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"),
      };
      request.Headers.Add("Origin", "https://jlcpcb.com");
      request.Headers.Add("Referer", "https://jlcpcb.com/parts");

      Log.Debug($"POST {SearchUrl} page {page} keyword '{keyword}'");
      using var response = await Http.Client.SendAsync(request, token).ConfigureAwait(false);
      response.EnsureSuccessStatusCode();
      string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

      var json = JObject.Parse(text);
      var pageInfo = json["data"]?["componentPageInfo"];
      if (pageInfo == null) {
        throw new InvalidOperationException(
            $"JLCPCB search failed: {(string)json["message"] ?? "unexpected response"}");
      }
      int total = (int?)pageInfo["total"] ?? 0;
      var items = (pageInfo["list"] as JArray)?.Select(Parse).ToList() ?? new List<PassiveResult>();
      return (items, total);
    }

    private static PassiveResult Parse(JToken item) {
      var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      if (item["attributes"] is JArray list) {
        foreach (var a in list) {
          string name = (string)a["attribute_name_en"];
          if (name != null) {
            attrs[name] = (string)a["attribute_value_name"];
          }
        }
      }
      string Attr(params string[] names) =>
          names.Select(n => attrs.TryGetValue(n, out var v) ? v : null)
               .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && v != "-");

      double? price = null;
      if (item["componentPrices"] is JArray prices && prices.Count > 0) {
        price = (double?)prices[0]["productPrice"];
      }

      return new PassiveResult {
        LcscCode = (string)item["componentCode"],
        Mpn = (string)item["componentModelEn"],
        Manufacturer = (string)item["componentBrandEn"],
        Package = (string)item["componentSpecificationEn"],
        Value = Attr("Resistance", "Capacitance"),
        Tolerance = Attr("Tolerance"),
        Voltage = Attr("Voltage Rating", "Overload Voltage (Max)", "Voltage-Supply(Max)"),
        Power = Attr("Power(Watts)"),
        Dielectric = Attr("Temperature Coefficient") is string tc && !tc.Contains("ppm") ? tc : null,
        TempCoefficient = Attr("Temperature Coefficient") is string tcr && tcr.Contains("ppm") ? tcr : null,
        Stock = (int?)item["stockCount"] ?? 0,
        IsBasic = string.Equals((string)item["componentLibraryType"], "base", StringComparison.OrdinalIgnoreCase),
        IsPreferred = (bool?)item["preferredComponentFlag"] ?? false,
        UnitPrice = price,
        Description = (string)item["describe"],
      };
    }

    /// <summary>Applies the filters that the API keyword search cannot express exactly.</summary>
    public static bool Matches(PassiveResult r, PassiveQuery q) {
      if (q.Value.HasValue) {
        double? v = EngValue.Parse(r.Value);
        if (!v.HasValue || !NearlyEqual(v.Value, q.Value.Value)) {
          return false;
        }
      }
      if (!string.IsNullOrEmpty(q.Package) &&
          !string.Equals(r.Package, q.Package, StringComparison.OrdinalIgnoreCase)) {
        return false;
      }
      if (!string.IsNullOrEmpty(q.Tolerance) &&
          EngValue.Tolerance(r.Tolerance) != EngValue.Tolerance(q.Tolerance)) {
        return false;
      }
      if (q.Family == PassiveFamily.Capacitor) {
        if (q.MinVoltage.HasValue && !(EngValue.ParseQuantity(r.Voltage) >= q.MinVoltage.Value - 1e-9)) {
          return false;
        }
        if (!string.IsNullOrEmpty(q.Dielectric) &&
            EngValue.Dielectric(r.Dielectric) != EngValue.Dielectric(q.Dielectric)) {
          return false;
        }
      } else {
        if (q.MinPower.HasValue && !(EngValue.ParseQuantity(r.Power) >= q.MinPower.Value - 1e-12)) {
          return false;
        }
        if (!string.IsNullOrEmpty(q.TempCoefficient) &&
            EngValue.TempCoefficient(r.TempCoefficient) != EngValue.TempCoefficient(q.TempCoefficient)) {
          return false;
        }
      }
      return true;
    }

    private static bool NearlyEqual(double a, double b) =>
        Math.Abs(a - b) <= Math.Max(Math.Abs(a), Math.Abs(b)) * 1e-6;
  }
}
