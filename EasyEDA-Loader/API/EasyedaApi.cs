using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EasyEDA_Loader {
  /// <summary>One HttpClient for the whole plugin, as recommended for HttpClient.</summary>
  internal static class Http {
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/142.0.0.0 Safari/537.36";

    public static readonly HttpClient Client = Create();

    // EasyEDA starts answering with an HTML error page when it gets many requests at once, so
    // requests to it go through this gate (at most three at a time) and are retried with back-off.
    // EasyEDA refuses requests for about a minute after a burst of 20-30, so requests go out two at
    // a time and a refused one is retried for a little over a minute before giving up.
    private static readonly SemaphoreSlim EasyedaGate = new SemaphoreSlim(2);
    private static readonly int[] RetryDelaysMs = { 3000, 8000, 20000, 40000 };

    /// <summary>
    /// Sends a request to EasyEDA, retrying while it reports that it is busy (HTTP 429/403/5xx or
    /// an HTML page instead of JSON). <paramref name="makeRequest"/> builds a fresh request per try.
    /// </summary>
    public static async Task<string> SendEasyedaAsync(Func<HttpRequestMessage> makeRequest, CancellationToken token) {
      for (int attempt = 0; ; ++attempt) {
        string body = null;
        bool busy;
        await EasyedaGate.WaitAsync(token).ConfigureAwait(false);
        try {
          using var request = makeRequest();
          Log.Debug($"{request.Method} {request.RequestUri}");
          using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
          int status = (int)response.StatusCode;
          busy = status == 429 || status == 403 || status >= 500;
          if (!busy) {
            response.EnsureSuccessStatusCode();
            body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            busy = body.TrimStart().StartsWith("<", StringComparison.Ordinal);
          }
        } finally {
          EasyedaGate.Release();
        }
        if (!busy) {
          return body;
        }
        if (attempt >= RetryDelaysMs.Length) {
          throw new InvalidOperationException(
              "EasyEDA is limiting requests right now (too many in a short time). Wait a minute and try again.");
        }
        Log.Warn($"EasyEDA busy, retrying in {RetryDelaysMs[attempt] / 1000} s");
        await Task.Delay(RetryDelaysMs[attempt], token).ConfigureAwait(false);
      }
    }

    private static HttpClient Create() {
      var client = new HttpClient(new HttpClientHandler {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                                 System.Net.DecompressionMethods.Deflate |
                                 System.Net.DecompressionMethods.Brotli,
      }) {
        Timeout = TimeSpan.FromSeconds(30),
      };
      client.DefaultRequestHeaders.Add("Accept", "application/json, text/javascript, */*; q=0.01");
      client.DefaultRequestHeaders.Add("User-Agent", UserAgent);
      return client;
    }
  }

  /// <summary>Client for the EasyEDA / LCSC component APIs.</summary>
  public class EasyedaApi {
    private const string EditorVersion = "6.4.19.5";
    private const string ProSite = "https://pro.easyeda.com";

    /// <summary>Downloads the symbol, footprint and 3D model references for an LCSC part.</summary>
    public async Task<Root> GetComponentJsonAsync(string lcscId, CancellationToken token) {
      string url = $"https://easyeda.com/api/products/{Uri.EscapeDataString(lcscId)}/components" +
                   $"?version={EditorVersion}";
      string content = await Http.SendEasyedaAsync(() => new HttpRequestMessage(HttpMethod.Get, url), token)
          .ConfigureAwait(false);
      return JsonConvert.DeserializeObject<Root>(content);
    }

    /// <summary>Loads a thumbnail image. Returns null on failure.</summary>
    public async Task<BitmapImage> LoadPngAsync(string imageUrl, CancellationToken token) {
      if (!imageUrl.Contains("//")) {
        imageUrl = "//image.lceda.cn" + imageUrl;
      }
      byte[] data = await GetBytesAsync($"https:{imageUrl}", token).ConfigureAwait(false);
      var bitmap = new BitmapImage();
      bitmap.BeginInit();
      bitmap.CacheOption = BitmapCacheOption.OnLoad;
      bitmap.StreamSource = new MemoryStream(data);
      bitmap.EndInit();
      bitmap.Freeze();
      return bitmap;
    }

    /// <summary>Downloads the STEP model for a 3D model UUID.</summary>
    public Task<byte[]> LoadModelAsync(string modelUuid, CancellationToken token) =>
        GetBytesAsync($"https://modules.easyeda.com/qAxj6KHrDKw4blvCG8QJPs7Y/{modelUuid}", token);

    /// <summary>Downloads the OBJ mesh for a 3D model UUID (used to find the model's base).</summary>
    public Task<byte[]> LoadRawModelAsync(string modelUuid, CancellationToken token) =>
        GetBytesAsync($"https://modules.easyeda.com/3dmodel/{modelUuid}", token);

    private static async Task<byte[]> GetBytesAsync(string url, CancellationToken token) {
      Log.Debug($"GET {url}");
      using var response = await Http.Client.GetAsync(url, token).ConfigureAwait(false);
      response.EnsureSuccessStatusCode();
      return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }

    /// <summary>Search result row.</summary>
    public class PartInfo {
      public string Name { get; set; }
      public string Part { get; set; }
      public string Description { get; set; }
      public ProductInfo Info { get; set; }
      public PartFacts Facts { get; set; }
      public bool HasSymbol { get; set; }
      public bool Has3d { get; set; }
      public bool HasFootprint { get; set; }
      public int Stock { get; set; }
      public string PartClass => Facts?.PartClass;
      public string Package => Facts?.Package;
    }

    /// <summary>Description and parameters copied into the schematic component.</summary>
    public class ProductInfo {
      public string Description { get; set; }
      public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>Attributes that are EasyEDA bookkeeping rather than useful part parameters.</summary>
    private static readonly HashSet<string> IgnoredAttributes = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase) {
      "Add into BOM", "Convert to PCB", "Symbol", "Designator", "Footprint", "3D Model",
      "3D Model Title", "3D Model Transform", "Name", "LCSC Part Name", "Supplier",
    };

    /// <summary>Builds a ProductInfo from the EasyEDA "attributes" dictionary.</summary>
    public static ProductInfo ProductFromAttributes(Dictionary<string, string> attributes,
                                                    string description) {
      return new ProductInfo {
        Description = description,
        Parameters = attributes?
            .Where(kvp => !IgnoredAttributes.Contains(kvp.Key) && kvp.Value != "-" &&
                          !string.IsNullOrWhiteSpace(kvp.Value))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value) ?? new Dictionary<string, string>(),
      };
    }

    /// <summary>
    /// Searches EasyEDA Pro for a part number or keyword. Returns an empty list when nothing
    /// matches; throws on network errors so the caller can show a message.
    /// </summary>
    public async Task<List<PartInfo>> SearchProductInfoAsync(string keyword,
                                                             CancellationToken token = default) {
      // The server reads the part number from the query string and ignores the JSON body.
      string url = $"{ProSite}/api/v2/eda/product/search?keyword={Uri.EscapeDataString(keyword)}";
      HttpRequestMessage MakeRequest() {
        var request = new HttpRequestMessage(HttpMethod.Post, url) {
          Content = new StringContent(JsonConvert.SerializeObject(new { codes = keyword }),
                                      Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Referer", $"{ProSite}/editor");
        request.Headers.Add("Origin", ProSite);
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return request;
      }
      string body = await Http.SendEasyedaAsync(MakeRequest, token).ConfigureAwait(false);

      var results = new List<PartInfo>();
      if (JObject.Parse(body)["result"]?["productList"] is not JArray products) {
        return results;
      }
      foreach (JToken product in products) {
        try {
          results.Add(ParseProduct(product));
        } catch (Exception ex) when (ex is JsonException || ex is InvalidCastException ||
                                     ex is NullReferenceException) {
          Log.Debug($"Skipping malformed search result: {ex.Message}");
        }
      }
      return results;
    }

    /// <summary>Looks up a single LCSC part (e.g. "C25744"). Returns null when not found.</summary>
    public async Task<PartInfo> GetPartAsync(string lcscCode, CancellationToken token = default) {
      // Only an exact match: the search also returns other parts whose numbers contain this one
      // (C1015 finds C101015), and using one of those would give the part the wrong facts.
      var results = await SearchProductInfoAsync(lcscCode, token).ConfigureAwait(false);
      return results.FirstOrDefault(r => string.Equals(r.Part, lcscCode, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Part facts from the JLCPCB parts library listing (same LCSC data as EasyEDA's).</summary>
    public static PartInfo FromJlcPart(JlcPart part) {
      var attributes = new Dictionary<string, string>(part.Attributes, StringComparer.OrdinalIgnoreCase);
      var facts = new PartFacts {
        LcscCode = part.LcscCode,
        Mpn = part.Mpn,
        Manufacturer = part.Manufacturer,
        Package = part.Package,
        Category = part.FirstCategory,
        SubCategory = part.SecondCategory,
        Description = part.Description ?? "",
        PartClass = part.IsBasic ? "Basic Part" : part.IsPreferred ? "Preferred Part" : "Extended Part",
      };
      foreach (var kvp in attributes) {
        facts.Attributes[kvp.Key] = kvp.Value;
      }
      return new PartInfo {
        Name = part.Mpn,
        Part = part.LcscCode,
        Description = facts.Description,
        Info = ProductFromAttributes(attributes, facts.Description),
        Facts = facts,
        HasSymbol = true,
        HasFootprint = true,
        Stock = part.Stock,
      };
    }

    private static PartInfo ParseProduct(JToken product) {
      var deviceInfo = product["device_info"] as JObject;
      var attributes = AsObject(deviceInfo?["attributes"])?.ToObject<Dictionary<string, string>>() ??
                       new Dictionary<string, string>();
      string description = (string)deviceInfo?["Description"] ?? (string)deviceInfo?["description"] ?? "";
      var tags = AsObject(deviceInfo?["tags"]);

      var facts = new PartFacts {
        LcscCode = (string)product["number"],
        Mpn = (string)product["mpn"],
        Manufacturer = (string)product["manufacturer"],
        Package = (string)product["package"],
        Category = (string)tags?["parent_tag"]?["name"],
        SubCategory = (string)tags?["child_tag"]?["name"],
        Description = description,
        PartClass = (string)product["JLCPCB Part Class"],
      };
      foreach (var kvp in attributes) {
        facts.Attributes[kvp.Key] = kvp.Value;
      }
      facts.PartClass ??= facts.Attr("JLCPCB Part Class");

      return new PartInfo {
        Name = facts.Mpn,
        Part = facts.LcscCode,
        Description = description,
        Info = ProductFromAttributes(attributes, description),
        Facts = facts,
        HasSymbol = deviceInfo?["symbol_info"] != null,
        HasFootprint = deviceInfo?["footprint_info"] != null,
        Has3d = AsObject(deviceInfo?["footprint_info"])?["model_3d"] != null ||
                attributes.ContainsKey("3D Model"),
        Stock = ParseInt(product["stock"]),
      };
    }

    /// <summary>Some fields arrive as JSON objects and some as JSON-encoded strings.</summary>
    private static JObject AsObject(JToken token) {
      if (token is JObject obj) {
        return obj;
      }
      if (token?.Type == JTokenType.String) {
        string text = (string)token;
        if (text.TrimStart().StartsWith("{")) {
          return JObject.Parse(text);
        }
      }
      return null;
    }

    private static int ParseInt(JToken token) {
      if (token == null) {
        return 0;
      }
      return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                          out int value) ? value : 0;
    }
  }
}
