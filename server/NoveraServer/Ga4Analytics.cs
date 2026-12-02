using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Http;

namespace NoveraServer;

/// <summary>Persistent, best-effort GA4 Measurement Protocol outbox.</summary>
public sealed class Ga4Analytics : BackgroundService
{
    private const string MeasurementId = "G-747RGMS84E";
    private const string Endpoint = "https://www.google-analytics.com/mp/collect";
    private readonly Db _db;
    private readonly IConfiguration _configuration;
    private readonly HttpClient _http;
    private readonly ILogger<Ga4Analytics> _logger;

    public Ga4Analytics(Db db, IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<Ga4Analytics> logger)
    {
        _db = db;
        _configuration = configuration;
        _http = httpClientFactory.CreateClient(nameof(Ga4Analytics));
        _http.Timeout = TimeSpan.FromSeconds(5);
        _logger = logger;
    }

    public static string NewClientId() => $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()}";

    public string GetOrCreateClientId(HttpContext ctx)
    {
        const string cookieName = "novera_ga4_cid";
        var existing = ctx.Request.Cookies[cookieName];
        if (!string.IsNullOrWhiteSpace(existing) && existing.Length <= 80) return existing;
        var clientId = NewClientId();
        ctx.Response.Cookies.Append(cookieName, clientId, new CookieOptions
        {
            HttpOnly = true,
            Secure = ctx.Request.IsHttps || !ctx.Request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase),
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromDays(395),
            Path = "/"
        });
        return clientId;
    }

    public Task TrackAsync(string eventName, string clientId, string eventKey)
    {
        if (string.IsNullOrWhiteSpace(_configuration["GA4_API_SECRET"]) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(eventKey))
            return Task.CompletedTask;
        try { _db.EnqueueGa4Event(eventName, eventKey, clientId); }
        catch (Exception ex) { _logger.LogWarning(ex, "GA4 outbox kaydı oluşturulamadı: {EventName}", eventName); }
        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "GA4 outbox işleyicisi hata verdi."); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var secret = _configuration["GA4_API_SECRET"];
        if (string.IsNullOrWhiteSpace(secret)) return;
        while (!cancellationToken.IsCancellationRequested)
        {
            var item = _db.ClaimNextGa4Event(DateTime.UtcNow.AddMinutes(1));
            if (item == null) return;
            if (string.IsNullOrWhiteSpace(item.ClientId))
            {
                _db.MarkGa4EventFailed(item.EventName, item.EventKey, "missing_client_id");
                continue;
            }
            try
            {
                var endpoint = $"{Endpoint}?measurement_id={Uri.EscapeDataString(MeasurementId)}&api_secret={Uri.EscapeDataString(secret)}";
                using var response = await _http.PostAsJsonAsync(endpoint, new
                {
                    client_id = item.ClientId,
                    events = new[] { new { name = item.EventName, @params = new { engagement_time_msec = 1, event_id = item.EventId } } }
                }, cancellationToken);
                if (response.IsSuccessStatusCode)
                    _db.MarkGa4EventSent(item.EventName, item.EventKey);
                else
                {
                    _db.MarkGa4EventFailed(item.EventName, item.EventKey, $"HTTP {(int)response.StatusCode}");
                    _logger.LogWarning("GA4 event gönderimi başarısız oldu: {EventName}, HTTP {StatusCode}", item.EventName, (int)response.StatusCode);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _db.ReleaseGa4Event(item.EventName, item.EventKey);
                throw;
            }
            catch (Exception ex)
            {
                _db.MarkGa4EventFailed(item.EventName, item.EventKey, "network_error");
                _logger.LogWarning(ex, "GA4 event gönderimi sırasında ağ hatası: {EventName}", item.EventName);
            }
        }
    }
}
