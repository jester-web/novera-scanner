using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>
    /// Walks the places where cheat tools usually end up (Desktop, Downloads, Documents, Temp, FiveM plugins/mods,
    /// Recent shortcuts) and checks file names and SHA-256 hashes. File contents are never uploaded.
    /// </summary>
    internal sealed class FileModule : ScanModule
    {
        public override string Id => "files";
        public override string Name => "Dosya özeti (SHA-256) taraması";
        public override string StatusText => "Hashing files…";
        public override double Weight => 20;

        private const string M = "Dosya";
        private const int MaxVisited = 200_000;
        private static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(75);

        private static readonly HashSet<string> Binary = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".sys", ".asi" };
        private static readonly HashSet<string> Scripts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".lua", ".ahk", ".bat", ".cmd", ".ps1", ".vbs" };
        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "node_modules", ".git", "$Recycle.Bin", "WindowsApps", "Packages", "Microsoft", "Google", "Mozilla", "cache", "Cache", "CrashDumps", "steamapps" };

        private int _visited;
        private Stopwatch _clock;

        public override void Run(ScanContext ctx)
        {
            _clock = Stopwatch.StartNew();
            var roots = new List<(string path, int depth, string label)>();
            var cutoff = DateTime.Now.AddDays(-14);

            foreach (var profile in Profiles())
            {
                roots.Add((Path.Combine(profile, "Desktop"), 4, "Masaüstü"));
                roots.Add((Path.Combine(profile, "Downloads"), 4, "İndirilenler"));
                roots.Add((Path.Combine(profile, "Documents"), 3, "Belgeler"));
                roots.Add((Path.Combine(profile, "OneDrive", "Desktop"), 3, "OneDrive Masaüstü"));
                roots.Add((Path.Combine(profile, @"AppData\Local\Temp"), 3, "Temp"));
                roots.Add((Path.Combine(profile, @"AppData\Roaming"), 2, "AppData\\Roaming"));
                roots.Add((Path.Combine(profile, @"AppData\Local"), 1, "AppData\\Local"));
                roots.Add((Path.Combine(profile, @"AppData\Local\FiveM\FiveM.app\plugins"), 6, "FiveM plugins"));
                roots.Add((Path.Combine(profile, @"AppData\Local\FiveM\FiveM.app\mods"), 4, "FiveM mods"));
            }
            foreach (var kf in new[] { Win32.FolderDesktop, Win32.FolderDownloads, Win32.FolderDocuments })
            {
                var p = Win32.KnownFolder(kf);
                if (p != null) roots.Add((p, 4, Path.GetFileName(p)));
            }
            roots.Add((Path.Combine(Paths.WinDir, "Temp"), 2, "Windows\\Temp"));
            roots.Add((Path.Combine(Paths.SystemDrive + "\\", @"Users\Public"), 3, "Public"));

            var unique = roots.Where(r => Directory.Exists(r.path)).GroupBy(r => r.path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(x => x.depth).First()).ToList();
            for (int i = 0; i < unique.Count; i++)
            {
                if (_clock.Elapsed > TimeBudget || _visited > MaxVisited) { Note = "Süre/dosya sınırına ulaşıldı; tarama kısmi."; break; }
                Walk(ctx, unique[i].path, unique[i].depth, unique[i].label, cutoff);
                ctx.Progress(0.85 * (i + 1) / unique.Count);
            }

            FiveM(ctx);
            Recent(ctx);
            Items = _visited;
            ctx.Progress(1);
        }

        private static IEnumerable<string> Profiles()
        {
            var users = Path.Combine(Paths.SystemDrive + "\\", "Users");
            string[] dirs;
            try { dirs = Directory.GetDirectories(users); } catch { yield break; }
            foreach (var d in dirs)
            {
                var n = Path.GetFileName(d);
                if (n.Equals("Public", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Default", StringComparison.OrdinalIgnoreCase) || n.Equals("All Users", StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                yield return d;
            }
        }

        private void Walk(ScanContext ctx, string root, int maxDepth, string label, DateTime cutoff)
        {
            var stack = new Stack<(string dir, int depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                if (_clock.Elapsed > TimeBudget || _visited > MaxVisited) return;
                var (dir, depth) = stack.Pop();

                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir).ToList(); } catch { continue; }
                foreach (var f in files)
                {
                    _visited++;
                    var ext = Path.GetExtension(f);
                    bool bin = Binary.Contains(ext), script = Scripts.Contains(ext);
                    bool nameHit = ctx.CheckText(M, Path.GetFileName(f), label + " klasöründeki dosya", f, ModTime(f));
                    if (!bin && !script && !nameHit) continue;

                    string sha = null;
                    if (bin)
                    {
                        sha = ctx.CheckHash(M, f, label);
                        if (!Paths.IsUnderProgramFiles(f)) ctx.AddCandidate(f);
                    }
                    DateTime mod;
                    try { mod = File.GetLastWriteTime(f); } catch { mod = DateTime.MinValue; }
                    bool recentRisky = (bin || script) && mod > cutoff && (Paths.RiskyLocation(f) != null || label.StartsWith("FiveM"));
                    if (nameHit || recentRisky)
                    {
                        long size = 0;
                        try { size = new FileInfo(f).Length; } catch { }
                        ctx.AddRow("suspiciousFiles", new Dictionary<string, object>
                        {
                            ["path"] = f, ["size"] = size, ["modified"] = Json.Iso(mod), ["sha256"] = sha, ["reason"] = nameHit ? "İmza eşleşmesi" : "Son 14 günde " + label
                        }, 1500);
                    }
                    if (script && ext.Equals(".lua", StringComparison.OrdinalIgnoreCase) && Paths.RiskyLocation(f) != null && mod > cutoff)
                        ctx.Add(M, "low", "Kullanıcı klasöründe Lua betiği", "Lua executor'ları .lua betikleriyle çalışır. Sunucu geliştiricilerinde normal olabilir.", f, Json.Iso(mod));
                }

                if (depth >= maxDepth) continue;
                IEnumerable<string> subdirs;
                try { subdirs = Directory.EnumerateDirectories(dir).ToList(); } catch { continue; }
                foreach (var s in subdirs)
                {
                    var name = Path.GetFileName(s);
                    if (SkipDirs.Contains(name)) continue;
                    try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    ctx.CheckText(M, name, label + " altındaki klasör adı", s);
                    stack.Push((s, depth + 1));
                }
            }
        }

        private static string ModTime(string f)
        {
            try { return Json.Iso(File.GetLastWriteTime(f)); } catch { return null; }
        }

        private void FiveM(ScanContext ctx)
        {
            foreach (var profile in Profiles())
            {
                var app = Path.Combine(profile, @"AppData\Local\FiveM\FiveM.app");
                if (!Directory.Exists(app)) continue;
                ctx.System["fivemPath"] = app;

                foreach (var sub in new[] { "plugins", "mods" })
                {
                    var dir = Path.Combine(app, sub);
                    if (!Directory.Exists(dir)) continue;
                    List<string> files;
                    try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(500).ToList(); } catch { continue; }
                    foreach (var f in files)
                    {
                        long size = 0; try { size = new FileInfo(f).Length; } catch { }
                        ctx.AddRow("fivemFolders", new Dictionary<string, object>
                        { ["folder"] = sub, ["path"] = f, ["size"] = size, ["modified"] = ModTime(f), ["sha256"] = Binary.Contains(Path.GetExtension(f)) ? ctx.Sha256(f) : null }, 1000);
                        if (sub == "mods" && string.Equals(Path.GetExtension(f), ".rpf", StringComparison.OrdinalIgnoreCase))
                            ctx.AddRow("fivemRpf", new Dictionary<string, object>
                            { ["name"] = Path.GetFileName(f), ["path"] = f, ["size"] = size, ["modified"] = ModTime(f) }, 500);
                    }
                    var bins = files.Where(f => Binary.Contains(Path.GetExtension(f))).ToList();
                    if (sub == "plugins" && bins.Count > 0)
                        ctx.Add(M, "low", $"FiveM plugins klasöründe {bins.Count} DLL/ASI dosyası",
                            "ReShade gibi meşru araçlar da bu klasörü kullanır; dosya adlarını Kayıtlar > FiveM klasörleri sekmesinde kontrol et.", dir);
                    if (sub == "mods" && files.Count > 0)
                    {
                        var rpfCount = files.Count(f => string.Equals(Path.GetExtension(f), ".rpf", StringComparison.OrdinalIgnoreCase));
                        ctx.System["fivemModsRpfCount"] = (Convert.ToInt32(ctx.System.TryGetValue("fivemModsRpfCount", out var oldRpf) ? oldRpf : 0) + rpfCount);
                        ctx.AddRow("fivemMods", new Dictionary<string, object> { ["path"] = dir, ["files"] = files.Count, ["rpf"] = rpfCount }, 50);
                        ctx.Add(M, "low", $"FiveM mods klasöründe {files.Count} dosya",
                            "Oyun dosyalarını değiştiren modlar (ör. görüş açısı veya hitbox değişikliği) burada bulunur. Sunucu kurallarına göre değerlendir.", dir);
                    }
                }
            }
        }

        private static void Recent(ScanContext ctx)
        {
            foreach (var profile in Profiles())
            {
                var dir = Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Recent");
                List<FileInfo> items;
                try { items = new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(400).ToList(); } catch { continue; }
                foreach (var f in items)
                {
                    var name = Path.GetFileNameWithoutExtension(f.Name);
                    var time = Json.Iso(f.LastWriteTimeUtc);
                    ctx.AddRow("recent", new Dictionary<string, object> { ["name"] = name, ["opened"] = time, ["user"] = Path.GetFileName(profile) }, 1500);
                    ctx.CheckText(M, name, "Son açılan dosyalar (Recent)", f.FullName, time);
                }
            }
        }
    }
}
