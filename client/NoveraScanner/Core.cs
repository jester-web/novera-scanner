using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NoveraScanner
{
    internal static class Json
    {
        private static JavaScriptSerializer S() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        public static string Serialize(object o) => S().Serialize(o);
        public static object Parse(string s) => S().DeserializeObject(s);

        public static string Str(this IDictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

        public static string Iso(DateTime t) =>
            t == DateTime.MinValue ? null : t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        public static string IsoFileTime(long ft)
        {
            if (ft <= 0 || ft > DateTime.MaxValue.ToFileTimeUtc()) return null;
            try
            {
                var t = DateTime.FromFileTimeUtc(ft);
                return t.Year < 2000 ? null : Iso(t);
            }
            catch { return null; }
        }
    }

    /// <summary>PIN, server and run token. The server appends them to the EXE when the player downloads it.</summary>
    internal sealed class LaunchConfig
    {
        public string Pin;
        public string Server;
        public string Token;
        // Server branding set in the panel (all optional).
        public string BrandName = "";
        public string BrandColor = "";
        public string Lang = "en";
        public byte[] BrandLogo;
        public byte[] BackgroundImage; public double BackgroundOpacity = .35; public int BackgroundBlur;
        public string BrandTag = "", Warning = "", PinTitle = "", PinDesc = "", PinButton = "", LoadTitle = "", ScanTitle = "", DoneTitle = "", DoneDesc = "";

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("NOVCFG01");

        public static LaunchConfig Load(string[] args)
        {
            var c = FromOverlay() ?? FromArgs(args);
            if (c == null) return null;
            bool ok = Regex.IsMatch(c.Pin ?? "", "^[0-9]{6}$") &&
                      Uri.TryCreate(c.Server, UriKind.Absolute, out var u) &&
                      (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)) &&
                      Regex.IsMatch(c.Token ?? "", "^[0-9a-f]{64}$");
            return ok ? c : null;
        }

        private static LaunchConfig FromOverlay()
        {
            try
            {
                var path = Process.GetCurrentProcess().MainModule.FileName;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < 12) return null;
                    var tail = new byte[12];
                    fs.Seek(-12, SeekOrigin.End);
                    if (fs.Read(tail, 0, 12) != 12 || !tail.Skip(4).SequenceEqual(Magic)) return null;
                    int len = BitConverter.ToInt32(tail, 0);
                    if (len <= 0 || len > 2 * 1024 * 1024 || len > fs.Length - 12) return null;
                    var buf = new byte[len];
                    fs.Seek(-12 - len, SeekOrigin.End);
                    int off = 0;
                    while (off < len) { int n = fs.Read(buf, off, len - off); if (n <= 0) return null; off += n; }
                    var d = Json.Parse(Encoding.UTF8.GetString(buf)) as Dictionary<string, object>;
                    var c = new LaunchConfig { Pin = d.Str("pin"), Server = d.Str("server"), Token = d.Str("token") };
                    if (d != null && d.TryGetValue("brand", out var b) && b is Dictionary<string, object> brand)
                    {
                        c.BrandName = brand.Str("name") ?? "";
                        c.BrandTag = brand.Str("tag") ?? ""; c.Warning = brand.Str("warning") ?? "";
                        c.PinTitle = brand.Str("pinTitle") ?? ""; c.PinDesc = brand.Str("pinDesc") ?? ""; c.PinButton = brand.Str("pinButton") ?? "";
                        c.LoadTitle = brand.Str("loadTitle") ?? ""; c.ScanTitle = brand.Str("scanTitle") ?? ""; c.DoneTitle = brand.Str("doneTitle") ?? ""; c.DoneDesc = brand.Str("doneDesc") ?? "";
                        c.BrandColor = brand.Str("color") ?? "";
                        c.Lang = brand.Str("lang") == "tr" ? "tr" : "en";
                        var logo = brand.Str("logo");
                        if (!string.IsNullOrEmpty(logo)) { try { c.BrandLogo = Convert.FromBase64String(logo); } catch { } }
                        var bg = brand.Str("background");
                        if (!string.IsNullOrEmpty(bg)) { try { c.BackgroundImage = Convert.FromBase64String(bg); } catch { } }
                        if (brand.TryGetValue("bgOpacity", out var bo)) double.TryParse(Convert.ToString(bo, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out c.BackgroundOpacity);
                        if (brand.TryGetValue("bgBlur", out var bb)) int.TryParse(Convert.ToString(bb, CultureInfo.InvariantCulture), out c.BackgroundBlur);
                    }
                    return c;
                }
            }
            catch { return null; }
        }

        // Developer fallback: NoveraScanner.exe --pin 123456 --server http://localhost:5080 --token <64 hex>
        private static LaunchConfig FromArgs(string[] args)
        {
            string Arg(string name)
            {
                int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }
            var pin = Arg("--pin");
            return pin == null ? null : new LaunchConfig
            {
                Pin = pin, Server = Arg("--server"), Token = Arg("--token"),
                Lang = Arg("--lang") == "tr" ? "tr" : "en", BrandName = Arg("--name") ?? "", BrandColor = Arg("--color") ?? ""
            };
        }
    }

    internal sealed class ApiRejectedException : Exception
    {
        public readonly string Reason;
        public ApiRejectedException(string reason) : base(reason) { Reason = reason; }
    }

    internal sealed class ApiClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _token;
        private string _sessionId;
        private string _scanId;
        private string _nonce;

        public ApiClient(LaunchConfig cfg)
        {
            _token = cfg.Token;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // TLS 1.2 + 1.3
            _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(cfg.Server.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromSeconds(90)
            };
            _http.DefaultRequestHeaders.Add("X-Novera-Token", cfg.Token);
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("NoveraScanner/1.0");
        }

        public async Task<List<Dictionary<string, object>>> HelloAsync(string consentVersion)
        {
            var hello = string.IsNullOrWhiteSpace(consentVersion) ? "{}" : Json.Serialize(new Dictionary<string, object>
            {
                ["consentAccepted"] = true, ["consentVersion"] = consentVersion
            });
            using (var res = await _http.PostAsync("api/client/hello", new StringContent(hello, Encoding.UTF8, "application/json")).ConfigureAwait(false))
            {
                var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (res.StatusCode == HttpStatusCode.Unauthorized || (int)res.StatusCode == 410)
                    throw new ApiRejectedException(ErrorOf(body) ?? "rejected");
                res.EnsureSuccessStatusCode();
                var d = Json.Parse(body) as Dictionary<string, object>;
                var list = new List<Dictionary<string, object>>();
                _sessionId = d?.Str("sessionId");
                _scanId = d?.Str("scanId");
                _nonce = d?.Str("nonce");
                if (string.IsNullOrWhiteSpace(_sessionId) || string.IsNullOrWhiteSpace(_scanId) || string.IsNullOrWhiteSpace(_nonce))
                    throw new ApiRejectedException("invalid_challenge");
                if (d != null && d.TryGetValue("signatures", out var s) && s is object[] arr)
                    foreach (var o in arr) if (o is Dictionary<string, object> sig) list.Add(sig);
                return list;
            }
        }

        /// <summary>Live progress for the admin panel. Failures are ignored; the scan never waits on this.</summary>
        public async Task ProgressAsync(int percent, string stage)
        {
            try
            {
                var body = Json.Serialize(new Dictionary<string, object> { ["percent"] = percent, ["stage"] = stage ?? "" });
                using (var res = await _http.PostAsync("api/client/progress", new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false)) { }
            }
            catch { }
        }

        public async Task SendReportAsync(string json)
        {
            if (string.IsNullOrWhiteSpace(_sessionId) || string.IsNullOrWhiteSpace(_scanId) || string.IsNullOrWhiteSpace(_nonce))
                throw new ApiRejectedException("invalid_challenge");
            var report = Json.Parse(json) as Dictionary<string, object> ?? throw new ApiRejectedException("bad_report");
            report["scanSession"] = new Dictionary<string, object>
            {
                ["sessionId"] = _sessionId, ["scanId"] = _scanId, ["nonce"] = _nonce
            };
            json = Json.Serialize(report);
            var bodyBytes = Encoding.UTF8.GetBytes(json);
            var bodyHash = Convert.ToHexString(SHA256.HashData(bodyBytes)).ToLowerInvariant();
            var proofText = $"NoveraScanner/1\n{_sessionId}\n{_scanId}\n{_nonce}\n{bodyHash}";
            using var mac = new HMACSHA256(Encoding.UTF8.GetBytes(_token));
            var signature = BitConverter.ToString(mac.ComputeHash(Encoding.UTF8.GetBytes(proofText))).Replace("-", "").ToLowerInvariant();
            byte[] gz;
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionLevel.Optimal, true))
                {
                    z.Write(bodyBytes, 0, bodyBytes.Length);
                }
                gz = ms.ToArray();
            }
            var content = new ByteArrayContent(gz);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            content.Headers.ContentEncoding.Add("gzip");
            content.Headers.Add("X-Novera-Report-Proof", signature);
            using (var res = await _http.PostAsync("api/client/report", content).ConfigureAwait(false))
            {
                var responseBody = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (res.StatusCode == HttpStatusCode.Conflict && ErrorOf(responseBody) == "report_already_received") return;
                if (res.StatusCode == HttpStatusCode.Unauthorized || (int)res.StatusCode == 410 || res.StatusCode == HttpStatusCode.Conflict)
                    throw new ApiRejectedException(ErrorOf(responseBody) ?? "rejected");
                res.EnsureSuccessStatusCode();
            }
        }

        private static string ErrorOf(string body)
        {
            try { return (Json.Parse(body) as Dictionary<string, object>).Str("error"); } catch { return null; }
        }

        public void Dispose() => _http.Dispose();
    }
}
