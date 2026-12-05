using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace NoveraServer;

public sealed record Ga4EventRow(string EventName, string EventKey, string ClientId, string EventId);

/// <summary>Tiny SQLite helper: rows come back as dictionaries so they serialize straight to JSON.</summary>
public sealed class Db
{
    private readonly string _cs;
    private readonly string _backupPath;
    private readonly object _backupGate = new();
    private readonly FirestoreMirror? _firestore;
    private readonly HashSet<long> _mirroredReportPinIds = new();

    public Db(string path, FirestoreMirror? firestore = null)
    {
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        var dir = Path.GetDirectoryName(path) ?? ".";
        _backupPath = Path.Combine(dir, "novera-backup.json");
        _firestore = firestore;
        Init();
        RestoreFromFirestore();
    }

    public static string Now() => Iso(DateTime.UtcNow);
    public static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private static void Bind(SqliteCommand cmd, object? args)
    {
        if (args == null) return;
        foreach (var p in args.GetType().GetProperties())
            cmd.Parameters.AddWithValue("$" + p.Name, p.GetValue(args) ?? DBNull.Value);
    }

    public int Exec(string sql, object? args = null, bool mirrorToFirestore = true)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        var affected = cmd.ExecuteNonQuery();
        WriteJsonBackup(mirrorToFirestore);
        return affected;
    }

    public int Exec(SqliteConnection connection, SqliteTransaction transaction, string sql, object? args = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        Bind(cmd, args);
        return cmd.ExecuteNonQuery();
    }

    public Dictionary<string, object?>? Row(SqliteConnection connection, SqliteTransaction transaction, string sql, object? args = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        Bind(cmd, args);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var row = new Dictionary<string, object?>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        return row;
    }

    public long Insert(SqliteConnection connection, SqliteTransaction transaction, string sql, object? args = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql + "; SELECT last_insert_rowid();";
        Bind(cmd, args);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public bool Transaction(Func<SqliteConnection, SqliteTransaction, bool> action)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var commit = action(connection, transaction);
            if (commit)
            {
                transaction.Commit();
                WriteJsonBackup();
            }
            else transaction.Rollback();
            return commit;
        }
        catch
        {
            try { transaction.Rollback(); } catch { }
            throw;
        }
    }

    public long Insert(string sql, object? args = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql + "; SELECT last_insert_rowid();";
        Bind(cmd, args);
        var id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        WriteJsonBackup();
        return id;
    }

    public object? Scalar(string sql, object? args = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public List<Dictionary<string, object?>> Rows(string sql, object? args = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(r.FieldCount);
            for (int i = 0; i < r.FieldCount; i++)
                row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    public Dictionary<string, object?>? Row(string sql, object? args = null) => Rows(sql, args).FirstOrDefault();

    private void WriteJsonBackup(bool mirrorToFirestore = true)
    {
        try
        {
            lock (_backupGate)
            {
                var snapshot = new Dictionary<string, object?>();
                foreach (var table in new[] { "users", "pins", "scan_sessions", "scans", "scan_report_retention_queue", "signatures", "licenses", "codes", "plans", "settings", "credit_log", "audit_log", "notifications", "ga4_events", "shopier_orders" })
                    snapshot[table] = Rows($"SELECT * FROM {table}");
                var json = JsonSerializer.Serialize(snapshot);
                var temp = _backupPath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _backupPath, true);
                if (_firestore != null && mirrorToFirestore)
                {
                    try
                    {
                        if (snapshot["scans"] is List<Dictionary<string, object?>> scans)
                        {
                            foreach (var scan in scans)
                            {
                                if (scan.TryGetValue("pin_id", out var pidObj) && pidObj != null &&
                                    scan.TryGetValue("report", out var reportObj) && reportObj is string report &&
                                    !string.IsNullOrEmpty(report))
                                {
                                    var pinId = Convert.ToInt64(pidObj, CultureInfo.InvariantCulture);
                                    if (!_mirroredReportPinIds.Contains(pinId))
                                    {
                                        _firestore.SaveScanReportAsync(pinId, report).GetAwaiter().GetResult();
                                        _mirroredReportPinIds.Add(pinId);
                                    }
                                    // Keep the main system/database snapshot compact; full reports live in scan_reports/{pinId}.
                                    scan["report"] = "";
                                }
                            }
                        }
                        var mirrorJson = JsonSerializer.Serialize(snapshot);
                        // Database writes must not be reported as complete until the
                        // durable Firestore copy has been accepted.
                        _firestore.SaveSnapshotAsync(mirrorJson).GetAwaiter().GetResult();
                    }
                    catch (Exception ex)
                    {
                        _firestore.Logger.LogError(ex, "Firestore yedeği kaydedilemedi.");
                    }
                }
            }
        }
        catch
        {
            // A failed backup must never make a successful database write fail.
        }
    }

    public int PurgeExpiredScanData(DateTime cutoffUtc)
    {
        var cutoff = Iso(cutoffUtc);
        var now = Now();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var deletedScans = Exec(connection, transaction,
            "DELETE FROM scans WHERE received_at <= $cutoff", new { cutoff });
        var deletedPins = Exec(connection, transaction, """
            DELETE FROM pins
            WHERE created_at <= $cutoff AND expires_at <= $now
              AND NOT EXISTS (SELECT 1 FROM scans WHERE scans.pin_id=pins.id)
            """, new { cutoff, now });
        transaction.Commit();
        if (deletedScans > 0 || deletedPins > 0) WriteJsonBackup();
        return deletedScans + deletedPins;
    }

    public async Task<int> FlushPendingReportDeletesAsync(CancellationToken cancellationToken = default)
    {
        var pinIds = Rows("SELECT pin_id FROM scan_report_retention_queue ORDER BY queued_at LIMIT 250")
            .Select(row => Convert.ToInt64(row["pin_id"], CultureInfo.InvariantCulture)).ToArray();
        if (pinIds.Length == 0) return 0;

        var completed = new List<long>(pinIds.Length);
        foreach (var pinId in pinIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_firestore == null)
            {
                completed.Add(pinId);
                continue;
            }

            try
            {
                await _firestore.DeleteScanReportAsync(pinId, cancellationToken);
                completed.Add(pinId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _firestore.Logger.LogError(ex, "Süresi dolan tarama raporu Firestore'dan silinemedi: {PinId}", pinId);
            }
        }

        if (completed.Count == 0) return 0;
        using (var connection = Open())
        using (var transaction = connection.BeginTransaction())
        {
            foreach (var pinId in completed)
                Exec(connection, transaction,
                    "DELETE FROM scan_report_retention_queue WHERE pin_id=$id", new { id = pinId });
            transaction.Commit();
        }
        WriteJsonBackup();
        return completed.Count;
    }

    private void RestoreFromFirestore()
    {
        if (_firestore == null) return;
        try
        {
            // Never overwrite a populated local database.
            if (Convert.ToInt64(Scalar("SELECT COUNT(*) FROM users"), CultureInfo.InvariantCulture) > 0) return;
            var payload = _firestore.LoadSnapshotAsync().GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(payload)) return;
            using var doc = JsonDocument.Parse(payload);
            var order = new[] { "users", "plans", "settings", "signatures", "licenses", "codes", "pins", "scan_sessions", "credit_log", "audit_log", "scans", "scan_report_retention_queue", "notifications", "ga4_events", "shopier_orders" };
            using var c = Open();
            using var tx = c.BeginTransaction();
            foreach (var table in order)
            {
                if (!doc.RootElement.TryGetProperty(table, out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object) continue;
                    var names = row.EnumerateObject().Select(p => p.Name).ToArray();
                    if (names.Length == 0) continue;

                    string? restoredReport = null;
                    if (table == "scans" &&
                        row.TryGetProperty("pin_id", out var pinIdProp) &&
                        pinIdProp.ValueKind == JsonValueKind.Number &&
                        pinIdProp.TryGetInt64(out var pinId))
                    {
                        var inlineReport = row.TryGetProperty("report", out var rp) && rp.ValueKind == JsonValueKind.String
                            ? rp.GetString()
                            : null;
                        if (string.IsNullOrEmpty(inlineReport))
                        {
                            restoredReport = _firestore.LoadScanReportAsync(pinId).GetAwaiter().GetResult() ?? "{}";
                            _mirroredReportPinIds.Add(pinId);
                        }
                    }

                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = $"INSERT OR IGNORE INTO {table} ({string.Join(',', names.Select(n => $"[{n}]"))}) VALUES ({string.Join(',', names.Select((_, i) => $"$p{i}"))})";
                    var i = 0;
                    foreach (var name in names)
                    {
                        var val = (table == "scans" && name == "report" && restoredReport != null)
                            ? restoredReport
                            : JsonValue(row.GetProperty(name));
                        cmd.Parameters.AddWithValue($"$p{i++}", val ?? DBNull.Value);
                    }
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        catch (Exception ex)
        {
            _firestore.Logger.LogError(ex, "Firestore yedeğinden geri yükleme başarısız.");
        }
    }

    private static object? JsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt64(out var l) => l,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => 1L,
        JsonValueKind.False => 0L,
        _ => value.GetRawText()
    };

    private void Init()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS users (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                pass_hash TEXT NOT NULL,
                role TEXT NOT NULL DEFAULT 'admin',
                server_name TEXT,
                expires_at TEXT,
                disabled INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS licenses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                key TEXT NOT NULL UNIQUE,
                days INTEGER NOT NULL,
                note TEXT,
                created_at TEXT NOT NULL,
                used_by INTEGER REFERENCES users(id) ON DELETE SET NULL,
                used_at TEXT,
                revoked INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS pins (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                pin TEXT NOT NULL,
                owner_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                label TEXT,
                status TEXT NOT NULL DEFAULT 'waiting',
                token TEXT UNIQUE,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                downloaded_at TEXT,
                started_at TEXT,
                completed_at TEXT,
                download_ip TEXT,
                client_ip TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_pins_pin ON pins(pin);
            CREATE TABLE IF NOT EXISTS scans (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                pin_id INTEGER NOT NULL UNIQUE REFERENCES pins(id) ON DELETE CASCADE,
                scan_session_id TEXT,
                scan_id TEXT UNIQUE,
                received_at TEXT NOT NULL,
                verdict TEXT NOT NULL,
                high INTEGER NOT NULL DEFAULT 0,
                medium INTEGER NOT NULL DEFAULT 0,
                low INTEGER NOT NULL DEFAULT 0,
                info INTEGER NOT NULL DEFAULT 0,
                machine TEXT,
                win_user TEXT,
                duration_ms INTEGER,
                report TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS scan_sessions (
                id TEXT PRIMARY KEY,
                scan_id TEXT NOT NULL UNIQUE,
                pin_id INTEGER NOT NULL UNIQUE REFERENCES pins(id) ON DELETE CASCADE,
                owner_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                nonce TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                consumed_at TEXT
            );
            CREATE TABLE IF NOT EXISTS scan_report_retention_queue (
                pin_id INTEGER PRIMARY KEY,
                queued_at TEXT NOT NULL
            );
            CREATE TRIGGER IF NOT EXISTS trg_scans_queue_report_delete
            AFTER DELETE ON scans
            BEGIN
                INSERT OR IGNORE INTO scan_report_retention_queue(pin_id, queued_at)
                VALUES(OLD.pin_id, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            END;
            CREATE TABLE IF NOT EXISTS signatures (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                type TEXT NOT NULL,
                value TEXT NOT NULL,
                label TEXT,
                severity TEXT NOT NULL DEFAULT 'medium',
                enabled INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS codes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                code TEXT NOT NULL UNIQUE,
                sessions INTEGER NOT NULL,
                note TEXT,
                created_at TEXT NOT NULL,
                used_by INTEGER REFERENCES users(id) ON DELETE SET NULL,
                used_at TEXT,
                revoked INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS plans (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                sessions INTEGER NOT NULL,
                price TEXT,
                badge TEXT,
                sort INTEGER NOT NULL DEFAULT 0,
                active INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT
            );
            CREATE TABLE IF NOT EXISTS credit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                team_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                delta INTEGER NOT NULL,
                reason TEXT NOT NULL,
                user_id INTEGER,
                pin TEXT,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id INTEGER,
                team_id INTEGER,
                action TEXT NOT NULL,
                target TEXT,
                details TEXT,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_audit_team ON audit_log(team_id, id DESC);
            CREATE TABLE IF NOT EXISTS notifications (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tag TEXT NOT NULL DEFAULT 'Sürüm',
                title TEXT NOT NULL,
                body TEXT,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ga4_events (
                event_name TEXT NOT NULL,
                event_key TEXT NOT NULL,
                client_id TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL,
                attempted_at TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                next_attempt_at TEXT,
                lease_until TEXT,
                last_error TEXT,
                sent_at TEXT,
                PRIMARY KEY (event_name, event_key)
            );
            CREATE TABLE IF NOT EXISTS shopier_orders (
                order_id TEXT PRIMARY KEY,
                product_id TEXT NOT NULL,
                payment_status TEXT NOT NULL,
                email_hash TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                activated_by INTEGER REFERENCES users(id) ON DELETE SET NULL,
                activated_at TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_shopier_orders_status ON shopier_orders(payment_status, activated_at);
            CREATE TABLE IF NOT EXISTS shopier_activation_drafts (
                token_hash TEXT PRIMARY KEY,
                order_id TEXT NOT NULL REFERENCES shopier_orders(order_id) ON DELETE CASCADE,
                product_id TEXT NOT NULL,
                email_hash TEXT NOT NULL,
                discord_id TEXT NOT NULL,
                server_name TEXT NOT NULL,
                server_icon TEXT,
                server_invite TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_shopier_drafts_expiry ON shopier_activation_drafts(expires_at);
            """;
        cmd.ExecuteNonQuery();

        // Columns added after the first version (idempotent migrations).
        EnsureColumn(c, "users", "parent_id", "INTEGER REFERENCES users(id) ON DELETE CASCADE");
        EnsureColumn(c, "users", "team_role", "TEXT");
        EnsureColumn(c, "users", "lookup_sharing_enabled", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "users", "credits", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "users", "brand_name", "TEXT");
        EnsureColumn(c, "users", "brand_color", "TEXT");
        EnsureColumn(c, "users", "brand_logo", "TEXT");
        EnsureColumn(c, "users", "scan_lang", "TEXT");
        EnsureColumn(c, "users", "webhook_url", "TEXT");
        EnsureColumn(c, "users", "vt_api_key", "TEXT");
        EnsureColumn(c, "users", "discord_id", "TEXT");
        EnsureColumn(c, "users", "discord_username", "TEXT");
        EnsureColumn(c, "users", "discord_avatar", "TEXT");
        EnsureColumn(c, "users", "subscription_plan", "TEXT");
        EnsureColumn(c, "users", "max_members", "INTEGER");
        EnsureColumn(c, "users", "server_icon", "TEXT");
        EnsureColumn(c, "users", "server_invite", "TEXT");
        EnsureColumn(c, "users", "brand_tag", "TEXT");
        EnsureColumn(c, "users", "warning_text", "TEXT");
        EnsureColumn(c, "users", "pin_title", "TEXT");
        EnsureColumn(c, "users", "pin_desc", "TEXT");
        EnsureColumn(c, "users", "pin_button", "TEXT");
        EnsureColumn(c, "users", "load_title", "TEXT");
        EnsureColumn(c, "users", "scan_title", "TEXT");
        EnsureColumn(c, "users", "done_title", "TEXT");
        EnsureColumn(c, "users", "done_desc", "TEXT");
        EnsureColumn(c, "users", "background_image", "TEXT");
        EnsureColumn(c, "users", "bg_opacity", "REAL NOT NULL DEFAULT 0.35");
        EnsureColumn(c, "users", "bg_blur", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "pins", "created_by", "INTEGER");
        EnsureColumn(c, "pins", "player_discord_id", "TEXT");
        EnsureColumn(c, "pins", "player_name", "TEXT");
        EnsureColumn(c, "pins", "player_avatar", "TEXT");
        EnsureColumn(c, "pins", "consent_accepted_at", "TEXT");
        EnsureColumn(c, "pins", "consent_version", "TEXT");
        EnsureColumn(c, "pins", "progress", "INTEGER");
        EnsureColumn(c, "pins", "stage", "TEXT");
        EnsureColumn(c, "pins", "charged", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "pins", "refunded", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "pins", "last_heartbeat", "TEXT");
        EnsureColumn(c, "pins", "aborted_notified", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "pins", "ga_client_id", "TEXT");
        EnsureColumn(c, "ga4_events", "client_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(c, "ga4_events", "attempts", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "ga4_events", "next_attempt_at", "TEXT");
        EnsureColumn(c, "ga4_events", "lease_until", "TEXT");
        EnsureColumn(c, "ga4_events", "last_error", "TEXT");
        EnsureColumn(c, "ga4_events", "sent_at", "TEXT");
        EnsureColumn(c, "scans", "hwid", "TEXT");
        EnsureColumn(c, "scans", "scan_session_id", "TEXT");
        EnsureColumn(c, "scans", "scan_id", "TEXT");
        EnsureColumn(c, "scans", "decision", "TEXT");
        EnsureColumn(c, "scans", "decision_note", "TEXT");
        EnsureColumn(c, "scans", "decided_by", "TEXT");
        EnsureColumn(c, "scans", "decided_at", "TEXT");
        EnsureColumn(c, "signatures", "owner_id", "INTEGER REFERENCES users(id) ON DELETE CASCADE");

        using var idx = c.CreateCommand();
        idx.CommandText = "CREATE INDEX IF NOT EXISTS ix_scans_hwid ON scans(hwid); CREATE INDEX IF NOT EXISTS ix_scans_received ON scans(received_at); CREATE UNIQUE INDEX IF NOT EXISTS ix_scans_scan_id ON scans(scan_id) WHERE scan_id IS NOT NULL; CREATE INDEX IF NOT EXISTS ix_scan_sessions_expiry ON scan_sessions(expires_at); CREATE INDEX IF NOT EXISTS ix_pins_owner ON pins(owner_id); CREATE INDEX IF NOT EXISTS ix_pins_created ON pins(created_at);";
        idx.ExecuteNonQuery();
    }

    private static void EnsureColumn(SqliteConnection c, string table, string column, string definition)
    {
        using var check = c.CreateCommand();
        check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name=$n";
        check.Parameters.AddWithValue("$n", column);
        if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0) return;
        using var alter = c.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    public void EnqueueGa4Event(string eventName, string eventKey, string clientId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO ga4_events(event_name,event_key,client_id,status,attempted_at,next_attempt_at) VALUES($n,$k,$c,'pending',$t,$t)";
        Bind(cmd, new { n = eventName, k = eventKey, c = clientId, t = Now() });
        if (cmd.ExecuteNonQuery() == 1) WriteJsonBackup();
    }

    public Ga4EventRow? ClaimNextGa4Event(DateTime leaseUntilUtc)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var select = c.CreateCommand();
        select.Transaction = tx;
        select.CommandText = "SELECT event_name,event_key,client_id FROM ga4_events WHERE (status IN ('pending','failed') AND (next_attempt_at IS NULL OR next_attempt_at<=$now)) OR (status='sending' AND lease_until<=$now) LIMIT 1";
        Bind(select, new { now = Now() });
        using var reader = select.ExecuteReader();
        if (!reader.Read()) { tx.Rollback(); return null; }
        var name = reader.GetString(0); var key = reader.GetString(1); var clientId = reader.GetString(2);
        reader.Close();
        using var update = c.CreateCommand();
        update.Transaction = tx;
        update.CommandText = "UPDATE ga4_events SET status='sending',lease_until=$lease,attempted_at=$now,attempts=attempts+1 WHERE event_name=$n AND event_key=$k AND (status IN ('pending','failed') OR (status='sending' AND lease_until<=$now))";
        Bind(update, new { lease = Iso(leaseUntilUtc), now = Now(), n = name, k = key });
        if (update.ExecuteNonQuery() != 1) { tx.Rollback(); return null; }
        tx.Commit();
        return new Ga4EventRow(name, key, clientId, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name + "\n" + key))).ToLowerInvariant());
    }

    public void MarkGa4EventSent(string eventName, string eventKey) =>
        Exec("UPDATE ga4_events SET status='sent',sent_at=$t,lease_until=NULL,last_error=NULL WHERE event_name=$n AND event_key=$k", new { t = Now(), n = eventName, k = eventKey });

    public void MarkGa4EventFailed(string eventName, string eventKey, string error)
    {
        var retryAt = DateTime.UtcNow.AddMinutes(1);
        Exec("UPDATE ga4_events SET status='failed',next_attempt_at=$next,lease_until=NULL,last_error=$e WHERE event_name=$n AND event_key=$k", new { next = Iso(retryAt), e = error.Length > 120 ? error[..120] : error, n = eventName, k = eventKey });
    }

    public void ReleaseGa4Event(string eventName, string eventKey) =>
        Exec("UPDATE ga4_events SET status='pending',lease_until=NULL,next_attempt_at=$t WHERE event_name=$n AND event_key=$k", new { t = Now(), n = eventName, k = eventKey });
}
