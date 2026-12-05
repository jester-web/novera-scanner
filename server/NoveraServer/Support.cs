using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace NoveraServer;

public sealed class NoveraOptions
{
    public string PublicUrl { get; set; } = "";
    public string ClientExePath { get; set; } = "client-bin/NoveraScanner.exe";
    public string DataDir { get; set; } = "data";
    // Unused PINs expire after one hour. A downloaded scan keeps its own run window.
    public int PinTtlMinutes { get; set; } = 60;
    public int RunWindowMinutes { get; set; } = 1440;
    public string[] TrustedProxyIps { get; set; } = [];
    public string[] TrustedProxyNetworks { get; set; } = [];
    public string SuperAdminUser { get; set; } = "superadmin";
    public string DiscordClientId { get; set; } = "";
    public string DiscordClientSecret { get; set; } = "";
    public string DiscordRedirectUri { get; set; } = "";
    public string DiscordBotToken { get; set; } = "";
    public string DiscordSuperAdminIds { get; set; } = "485731561598353418";
    /// <summary>Requests on this local port are served the admin panel (dev). In production use PanelHosts.</summary>
    public int PanelPort { get; set; } = 5081;
    public string[] PanelHosts { get; set; } = ["panel.noverascanner.com"];
    /// <summary>Public URL of the panel, used in Discord messages. Empty = http://localhost:{PanelPort}.</summary>
    public string PanelUrl { get; set; } = "";
    public int MaxTeamMembers { get; set; } = 15;
}

public sealed record MaxRequestBodySizeMetadata(long MaxBytes);

public sealed record UserCtx(long Id, string Username, long TeamId, string TeamRole, bool IsSuper, bool OwnerIsSuper, string? SubscriptionExpiresAt, string? SubscriptionPlan)
{
    public bool HasSubscription => IsSuper || OwnerIsSuper || (!string.IsNullOrWhiteSpace(SubscriptionExpiresAt) && string.CompareOrdinal(SubscriptionExpiresAt, Db.Now()) > 0);
    public bool IsUnlimitedSubscription => IsSuper || OwnerIsSuper || (!string.IsNullOrWhiteSpace(SubscriptionExpiresAt) && SubscriptionExpiresAt.StartsWith("9999-", StringComparison.Ordinal));
    public bool CanOperate => HasSubscription && (IsSuper || TeamRole is "owner" or "staff");
    public bool CanManage => IsSuper || TeamRole == "owner";
    public bool Unlimited => HasSubscription && (IsSuper || TeamRole is "owner" or "staff");
    public bool CanCustomize => HasSubscription && (IsSuper || TeamRole == "owner");
}

public static class Passwords
{
    private const int Iterations = 120_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        if (password == null || password.Length > 256 || string.IsNullOrEmpty(stored)) return false;
        try
        {
            var parts = stored.Split('$');
            if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var it) || it is < 10_000 or > 1_000_000) return false;
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (salt.Length < 16 || expected.Length != 32) return false;
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, it, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}

public static class Keys
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string Pin() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static string License() => Code();

    public static string Code()
    {
        var sb = new StringBuilder("NVR");
        for (int g = 0; g < 4; g++)
        {
            sb.Append('-');
            for (int i = 0; i < 4; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }
        return sb.ToString();
    }

    public static string Password(int len = 14)
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var sb = new StringBuilder();
        for (int i = 0; i < len; i++) sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        return sb.ToString();
    }
}

public static class UserExt
{
    public static long Id(this ClaimsPrincipal u) => long.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static bool IsSuper(this ClaimsPrincipal u) => u.IsInRole("super");
}

/// <summary>Serves the scanner EXE with the PIN, server URL and run token appended as an overlay.</summary>
public sealed class ClientTemplate(string path)
{
    private static readonly byte[] Magic = "NOVCFG01"u8.ToArray();
    private byte[]? _bytes;
    private DateTime _stamp;
    private readonly object _lock = new();

    public string Path => path;

    public byte[]? Build(string json)
    {
        byte[]? tpl;
        lock (_lock)
        {
            if (!File.Exists(path)) return null;
            var t = File.GetLastWriteTimeUtc(path);
            if (_bytes == null || t != _stamp) { _bytes = File.ReadAllBytes(path); _stamp = t; }
            tpl = _bytes;
        }
        var payload = Encoding.UTF8.GetBytes(json);
        var output = new byte[tpl.Length + payload.Length + 4 + Magic.Length];
        Buffer.BlockCopy(tpl, 0, output, 0, tpl.Length);
        Buffer.BlockCopy(payload, 0, output, tpl.Length, payload.Length);
        BitConverter.GetBytes(payload.Length).CopyTo(output, tpl.Length + payload.Length);
        Magic.CopyTo(output, tpl.Length + payload.Length + 4);
        return output;
    }
}

public static class Seed
{
    public static void Run(Db db, NoveraOptions opts, string dataDir, ILogger log)
    {
        if (db.Scalar("SELECT COUNT(*) FROM users WHERE role='super'") is long n && n == 0)
        {
            // Create a dormant bootstrap row; its unguessable password is never
            // written to disk because authentication is Discord-only.
            var pass = Keys.Password(40);
            db.Exec("INSERT INTO users(username,pass_hash,role,server_name,created_at) VALUES($u,$h,'super','Novera',$t)",
                new { u = opts.SuperAdminUser, h = Passwords.Hash(pass), t = Db.Now() });
            log.LogInformation("Süper admin başlangıç kaydı hazır; Discord OAuth ile yapılandırılmış yetkili ID ilk girişte bağlanacak.");
        }

        if (db.Scalar("SELECT COUNT(*) FROM plans") is long pl && pl == 0)
        {
            int sort = 0;
            foreach (var (sessions, badge) in new[] { (1, (string?)null), (3, null), (5, "Popüler"), (7, null) })
                db.Exec("INSERT INTO plans(sessions,price,badge,sort,active) VALUES($s,NULL,$b,$o,1)", new { s = sessions, b = badge, o = sort++ });
        }
        // Accounts created before the team model become team owners.
        db.Exec("UPDATE users SET team_role='owner' WHERE team_role IS NULL AND parent_id IS NULL");
        // Clean up legacy Nox branding stored in existing DB/Firestore rows.
        db.Exec("UPDATE users SET brand_name='Novera Scanner' WHERE LOWER(TRIM(COALESCE(brand_name,''))) IN ('nox','nox scanner')");
        db.Exec("UPDATE users SET server_name='Novera' WHERE LOWER(TRIM(COALESCE(server_name,'')))='nox'");

        if (db.Scalar("SELECT COUNT(*) FROM signatures") is long s && s == 0)
        {
            const string ex = " (örnek imza)";
            var seed = new (string type, string value, string label, string sev)[]
            {
                ("keyword", "eulen", "Eulen menü" + ex, "high"),
                ("keyword", "redengine", "redENGINE executor" + ex, "high"),
                ("keyword", "hammafia", "HamMafia menü" + ex, "high"),
                ("keyword", "skript.gg", "Skript.gg" + ex, "high"),
                ("keyword", "lua executor", "Lua executor" + ex, "high"),
                ("keyword", "luaexecutor", "Lua executor" + ex, "high"),
                ("keyword", "fivem cheat", "FiveM cheat dosya adı" + ex, "high"),
                ("keyword", "fivem_cheat", "FiveM cheat dosya adı" + ex, "high"),
                ("keyword", "aimbot", "Aimbot adı geçen dosya" + ex, "high"),
                ("keyword", "triggerbot", "Triggerbot adı geçen dosya" + ex, "high"),
                ("keyword", "wallhack", "Wallhack adı geçen dosya" + ex, "high"),
                ("keyword", "modmenu", "Mod menü" + ex, "medium"),
                ("keyword", "mod menu", "Mod menü" + ex, "medium"),
                ("keyword", "injector", "DLL injector adı" + ex, "medium"),
                ("keyword", "spoofer", "HWID spoofer (ban atlatma)" + ex, "medium"),
                ("keyword", "ksdumper", "KsDumper" + ex, "medium"),
                ("filename", "kdmapper.exe", "kdmapper (sürücü eşleyici)" + ex, "high"),
                ("filename", "xenos64.exe", "Xenos injector" + ex, "medium"),
                ("filename", "xenos.exe", "Xenos injector" + ex, "medium"),
                ("keyword", "extreme injector", "Extreme Injector" + ex, "medium"),
                ("keyword", "cheatengine", "Cheat Engine" + ex, "medium"),
                ("keyword", "cheat engine", "Cheat Engine" + ex, "medium"),
                ("filename", "dbk64.sys", "Cheat Engine sürücüsü" + ex, "medium"),
                ("filename", "iqvw64e.sys", "Intel sürücüsü (kdmapper tarafından kullanılır)" + ex, "medium"),
                ("filename", "capcom.sys", "Capcom zafiyetli sürücü" + ex, "medium"),
                ("filename", "gdrv.sys", "Gigabyte zafiyetli sürücü" + ex, "low"),
                ("filename", "processhacker.exe", "Process Hacker (meşru araç da olabilir)" + ex, "low"),
                ("filename", "systeminformer.exe", "System Informer (meşru araç da olabilir)" + ex, "low"),
                ("memstring", "eulen", "Eulen bellek izi" + ex, "high"),
                ("memstring", "redENGINE", "redENGINE bellek izi" + ex, "high"),
                ("memstring", "hammafia", "HamMafia bellek izi" + ex, "high"),
            };
            foreach (var (type, value, label, sev) in seed)
                db.Exec("INSERT INTO signatures(type,value,label,severity,enabled,created_at) VALUES($type,$value,$label,$sev,1,$t)",
                    new { type, value, label, sev, t = Db.Now() });
        }

        if (db.Scalar("SELECT COUNT(*) FROM notifications") is long nc && nc == 0)
        {
            var ruleCount = db.Scalar("SELECT COUNT(*) FROM signatures WHERE enabled=1 AND owner_id IS NULL") ?? 0;
            db.Exec("INSERT INTO notifications(tag,title,body,created_at) VALUES($tag,$title,$body,$t)",
                new { tag = "Sürüm", title = "Yeni tarama kuralları yayınlandı", body = $"Aktif kural sayısı: {ruleCount} kural", t = Db.Now() });
            db.Exec("INSERT INTO notifications(tag,title,body,created_at) VALUES($tag,$title,$body,$t)",
                new { tag = "Sürüm", title = "Scanner EXE güncellendi: v1.0.2", body = "SteamID64 iz toplama, tarama kilit koruması ve yarıda kesilme bildirimi eklendi. Güncel EXE otomatik olarak sunulur.", t = Db.Now() });
        }
    }
}
