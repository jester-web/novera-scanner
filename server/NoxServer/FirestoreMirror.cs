using Google.Apis.Auth.OAuth2;
using Google.Cloud.Firestore;

namespace NoxServer;

/// <summary>
/// Keeps the existing SQLite data layer compatible while persisting one complete,
/// server-side snapshot in Firestore. The service account is read only from the
/// server environment and is never exposed to the browser.
/// </summary>
public sealed class FirestoreMirror
{
    private readonly FirestoreDb _db;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private FirestoreMirror(FirestoreDb db) => _db = db;

    public static FirestoreMirror? TryCreate(IConfiguration configuration, ILogger logger)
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
            return new FirestoreMirror(db);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Firestore bağlantısı kurulamadı; yerel SQLite kullanılacak.");
            return null;
        }
    }

    public async Task<string?> LoadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _db.Collection("system").Document("database").GetSnapshotAsync(cancellationToken);
        return snapshot.Exists && snapshot.TryGetValue<string>("payload", out var payload) ? payload : null;
    }

    public async Task SaveSnapshotAsync(string payload, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await _db.Collection("system").Document("database").SetAsync(new Dictionary<string, object>
            {
                ["payload"] = payload,
                ["updatedAt"] = Timestamp.GetCurrentTimestamp()
            }, SetOptions.MergeAll, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> TestAsync(CancellationToken cancellationToken = default)
    {
        await _db.Collection("system").Document("health").SetAsync(new Dictionary<string, object>
        {
            ["service"] = "nox-scanner",
            ["checkedAt"] = Timestamp.GetCurrentTimestamp()
        }, SetOptions.MergeAll, cancellationToken);
        return true;
    }
}
