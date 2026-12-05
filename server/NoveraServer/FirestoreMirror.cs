using System.Globalization;
using System.IO.Compression;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Firestore;

namespace NoveraServer;

/// <summary>
/// Keeps the existing SQLite data layer compatible while persisting durable
/// snapshots in Firestore without exceeding Firestore's 1 MiB document limit.
/// The service account is read only from the server environment and is never
/// exposed to the browser.
/// </summary>
public sealed class FirestoreMirror
{
    private const int MaxChunkBytes = 500_000;
    private readonly FirestoreDb _db;
    private readonly ILogger<FirestoreMirror> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private FirestoreMirror(FirestoreDb db, ILogger<FirestoreMirror> logger)
    {
        _db = db;
        _logger = logger;
    }

    public ILogger<FirestoreMirror> Logger => _logger;

    public static FirestoreMirror? TryCreate(IConfiguration configuration, ILogger<FirestoreMirror> logger)
    {
        var projectId = configuration["Firebase:ProjectId"];
        var json = configuration["Firebase:ServiceAccountJson"];
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(json))
        {
            logger.LogWarning("Firebase ayarları yok; yerel SQLite kullanılıyor.");
            return null;
        }

        try
        {
            var credential = GoogleCredential.FromJson(json);
            var db = new FirestoreDbBuilder
            {
                ProjectId = projectId,
                Credential = credential
            }.Build();
            logger.LogInformation("Firestore bağlantısı hazır: {ProjectId}", projectId);
            return new FirestoreMirror(db, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Firestore bağlantısı kurulamadı; yerel SQLite kullanılacak.");
            return null;
        }
    }

    public async Task<string?> LoadSnapshotAsync(CancellationToken cancellationToken = default) =>
        await LoadPayloadAsync(_db.Collection("system"), "database", cancellationToken);

    public async Task SaveSnapshotAsync(string payload, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await SavePayloadAsync(_db.Collection("system"), "database", payload, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> LoadScanReportAsync(long pinId, CancellationToken cancellationToken = default) =>
        await LoadPayloadAsync(_db.Collection("scan_reports"), pinId.ToString(CultureInfo.InvariantCulture), cancellationToken);

    public async Task SaveScanReportAsync(long pinId, string reportJson, CancellationToken cancellationToken = default) =>
        await SavePayloadAsync(_db.Collection("scan_reports"), pinId.ToString(CultureInfo.InvariantCulture), reportJson, cancellationToken);

    public async Task DeleteScanReportAsync(long pinId, CancellationToken cancellationToken = default)
    {
        var collection = _db.Collection("scan_reports");
        var document = collection.Document(pinId.ToString(CultureInfo.InvariantCulture));
        var snapshot = await document.GetSnapshotAsync(cancellationToken);
        if (snapshot.Exists && snapshot.TryGetValue<long>("chunkCount", out var oldChunkCount) && oldChunkCount > 0)
            await DeleteChunksAsync(collection, document.Id, 0, (int)Math.Min(oldChunkCount, 4096), cancellationToken);
        await document.DeleteAsync(cancellationToken: cancellationToken);
    }

    public async Task<bool> TestAsync(CancellationToken cancellationToken = default)
    {
        await _db.Collection("system").Document("health").SetAsync(new Dictionary<string, object>
        {
            ["service"] = "novera-scanner",
            ["checkedAt"] = Timestamp.GetCurrentTimestamp()
        }, SetOptions.MergeAll, cancellationToken);
        return true;
    }

    private static async Task SavePayloadAsync(CollectionReference col, string docId, string payload, CancellationToken ct)
    {
        var document = col.Document(docId);
        var previous = await document.GetSnapshotAsync(ct);
        var previousChunkCount = previous.Exists && previous.TryGetValue<long>("chunkCount", out var oldCount) && oldCount > 0
            ? (int)Math.Min(oldCount, 4096)
            : 0;
        var gz = Compress(payload);
        if (gz.Length <= MaxChunkBytes)
        {
            await document.SetAsync(new Dictionary<string, object>
            {
                ["format"] = "gzip-v1",
                ["payloadGzip"] = Convert.ToBase64String(gz),
                ["updatedAt"] = Timestamp.GetCurrentTimestamp()
            }, cancellationToken: ct);
            await DeleteChunksAsync(col, docId, 0, previousChunkCount, ct);
            return;
        }

        var chunkCount = (gz.Length + MaxChunkBytes - 1) / MaxChunkBytes;
        var tasks = new Task[chunkCount];
        for (int i = 0; i < chunkCount; i++)
        {
            var offset = i * MaxChunkBytes;
            var len = Math.Min(MaxChunkBytes, gz.Length - offset);
            var chunk = Convert.ToBase64String(gz, offset, len);
            tasks[i] = col.Document($"{docId}_chunk_{i}").SetAsync(new Dictionary<string, object>
            {
                ["data"] = chunk,
                ["index"] = i
            }, cancellationToken: ct);
        }
        await Task.WhenAll(tasks);

        await document.SetAsync(new Dictionary<string, object>
        {
            ["format"] = "gzip-chunks-v1",
            ["chunkCount"] = chunkCount,
            ["updatedAt"] = Timestamp.GetCurrentTimestamp()
        }, cancellationToken: ct);
        if (previousChunkCount > chunkCount)
            await DeleteChunksAsync(col, docId, chunkCount, previousChunkCount, ct);
    }

    private static async Task DeleteChunksAsync(CollectionReference col, string docId, int start, int end, CancellationToken ct)
    {
        if (end <= start) return;
        var deletes = Enumerable.Range(start, end - start)
            .Select(i => col.Document($"{docId}_chunk_{i}").DeleteAsync(cancellationToken: ct));
        await Task.WhenAll(deletes);
    }

    private static async Task<string?> LoadPayloadAsync(CollectionReference col, string docId, CancellationToken ct)
    {
        var snapshot = await col.Document(docId).GetSnapshotAsync(ct);
        if (!snapshot.Exists) return null;

        if (snapshot.TryGetValue<string>("format", out var format))
        {
            if (format == "gzip-v1" && snapshot.TryGetValue<string>("payloadGzip", out var gzBase64))
                return Decompress(Convert.FromBase64String(gzBase64));

            if (format == "gzip-chunks-v1" && snapshot.TryGetValue<long>("chunkCount", out var chunkCount) && chunkCount > 0)
            {
                var chunkSnaps = await Task.WhenAll(Enumerable.Range(0, (int)chunkCount)
                    .Select(i => col.Document($"{docId}_chunk_{i}").GetSnapshotAsync(ct)));
                using var ms = new MemoryStream();
                foreach (var cs in chunkSnaps)
                {
                    if (!cs.Exists || !cs.TryGetValue<string>("data", out var part)) return null;
                    var bytes = Convert.FromBase64String(part);
                    ms.Write(bytes, 0, bytes.Length);
                }
                return Decompress(ms.ToArray());
            }
        }

        return snapshot.TryGetValue<string>("payload", out var legacyPayload) ? legacyPayload : null;
    }

    private static byte[] Compress(string text)
    {
        var raw = Encoding.UTF8.GetBytes(text);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    private static string Decompress(byte[] gzBytes)
    {
        using var input = new MemoryStream(gzBytes);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gz.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }
}
