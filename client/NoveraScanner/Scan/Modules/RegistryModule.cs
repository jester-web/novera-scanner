using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>Execution traces in the registry: BAM, UserAssist, MUICache, Compatibility Assistant, driver services.</summary>
    internal sealed class RegistryModule : ScanModule
    {
        public override string Id => "registry";
        public override string Name => "Kayıt defteri taraması";
        public override string StatusText => "Inspecting registry…";
        public override double Weight => 10;

        private const string M = "Kayıt defteri";
        private static readonly Regex UserSid = new Regex(@"^S-1-5-21-[\d-]+$");

        private static readonly Dictionary<string, string> KnownFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.GetFolderPath(Environment.SpecialFolder.System),
            ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
        };

        public override void Run(ScanContext ctx)
        {
            var notes = new List<string>();
            void Step(string what, Action a)
            {
                try { a(); }
                catch (Exception ex) { notes.Add(what + ": " + (ex is System.Security.SecurityException || ex is UnauthorizedAccessException ? "erişim reddedildi" : ex.Message)); }
            }

            Step("BAM", () => Bam(ctx));
            ctx.Progress(0.3);
            var sids = Registry.Users.GetSubKeyNames().Where(s => UserSid.IsMatch(s)).ToList();
            foreach (var sid in sids)
            {
                Step("UserAssist", () => UserAssist(ctx, sid));
                Step("MUICache", () => MuiCache(ctx, sid));
                Step("Compatibility Store", () => CompatStore(ctx, sid));
            }
            ctx.Progress(0.75);
            Step("Servisler", () => Services(ctx));
            if (notes.Count > 0) Note = string.Join(" · ", notes.Distinct());
            ctx.Progress(1);
        }

        private void Bam(ScanContext ctx)
        {
            var recent = DateTime.UtcNow.AddDays(-7);
            foreach (var root in new[] { @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings", @"SYSTEM\CurrentControlSet\Services\bam\UserSettings" })
            {
                using (var k = Registry.LocalMachine.OpenSubKey(root))
                {
                    if (k == null) continue;
                    foreach (var sid in k.GetSubKeyNames())
                    {
                        using (var sk = k.OpenSubKey(sid))
                        {
                            if (sk == null) continue;
                            foreach (var name in sk.GetValueNames())
                            {
                                if (!name.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) continue;
                                var data = sk.GetValue(name) as byte[];
                                long ft = data != null && data.Length >= 8 ? BitConverter.ToInt64(data, 0) : 0;
                                var time = Json.IsoFileTime(ft);
                                var path = Paths.FromDevice(name);
                                bool exists = Paths.Exists(path);
                                ctx.AddRow("bam", new Dictionary<string, object> { ["path"] = path, ["lastRun"] = time, ["exists"] = exists, ["sid"] = sid }, 1500);
                                ctx.CheckText(M, path, "BAM (son çalıştırılanlar)", path, time);
                                Items++;

                                if (!exists && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && ft > 0 &&
                                    DateTime.FromFileTimeUtc(ft) > recent && Paths.RiskyLocation(path) != null)
                                    ctx.Add(M, "low", "Çalıştırılıp sonra silinmiş program",
                                        $"Son 7 gün içinde {Paths.RiskyLocation(path)} konumundan çalıştırılmış, artık diskte yok.", path, time);
                            }
                        }
                    }
                }
            }
            SortByTime(ctx.Artifact("bam"), "lastRun");
        }

        private void UserAssist(ScanContext ctx, string sid)
        {
            using (var ua = Registry.Users.OpenSubKey(sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist"))
            {
                if (ua == null) return;
                foreach (var guid in ua.GetSubKeyNames())
                {
                    using (var count = ua.OpenSubKey(guid + @"\Count"))
                    {
                        if (count == null) continue;
                        foreach (var enc in count.GetValueNames())
                        {
                            var name = Rot13(enc);
                            if (name.StartsWith("UEME_", StringComparison.Ordinal)) continue;
                            foreach (var kv in KnownFolders)
                                if (name.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) { name = kv.Value + name.Substring(kv.Key.Length); break; }
                            var data = count.GetValue(enc) as byte[];
                            int runs = data != null && data.Length >= 8 ? BitConverter.ToInt32(data, 4) : 0;
                            string time = data != null && data.Length >= 68 ? Json.IsoFileTime(BitConverter.ToInt64(data, 60)) : null;
                            ctx.AddRow("userAssist", new Dictionary<string, object> { ["path"] = name, ["runCount"] = runs, ["lastRun"] = time }, 1500);
                            ctx.CheckText(M, name, "UserAssist (Explorer'dan çalıştırılanlar)", name, time);
                            Items++;
                        }
                    }
                }
            }
            SortByTime(ctx.Artifact("userAssist"), "lastRun");
        }

        private void MuiCache(ScanContext ctx, string sid)
        {
            using (var k = Registry.Users.OpenSubKey(sid + @"_Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache"))
            {
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    int dot = name.LastIndexOf(".FriendlyAppName", StringComparison.OrdinalIgnoreCase);
                    if (dot < 0) dot = name.LastIndexOf(".ApplicationCompany", StringComparison.OrdinalIgnoreCase);
                    if (dot < 0) continue;
                    var path = name.Substring(0, dot);
                    var friendly = k.GetValue(name) as string;
                    ctx.AddRow("muiCache", new Dictionary<string, object> { ["path"] = path, ["name"] = friendly, ["exists"] = Paths.Exists(path) }, 1500);
                    ctx.CheckText(M, path + " " + friendly, "MUICache", path);
                    Items++;
                }
            }
        }

        private void CompatStore(ScanContext ctx, string sid)
        {
            using (var k = Registry.Users.OpenSubKey(sid + @"\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store"))
            {
                if (k == null) return;
                foreach (var path in k.GetValueNames())
                {
                    ctx.AddRow("compatStore", new Dictionary<string, object> { ["path"] = path, ["exists"] = Paths.Exists(path) }, 1500);
                    ctx.CheckText(M, path, "Compatibility Assistant", path);
                    Items++;
                }
            }
        }

        private void Services(ScanContext ctx)
        {
            using (var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (svc == null) return;
                foreach (var name in svc.GetSubKeyNames())
                {
                    try
                    {
                        using (var s = svc.OpenSubKey(name))
                        {
                            var type = s?.GetValue("Type");
                            var image = s?.GetValue("ImagePath") as string;
                            if (type == null || image == null) continue;
                            int t = Convert.ToInt32(type);
                            if (t != 1 && t != 2) continue; // kernel / file-system drivers
                            var path = Paths.NormalizeDriver(Environment.ExpandEnvironmentVariables(image.Trim('"')));
                            ctx.CheckText(M, name + " " + path, "Sürücü servisi", path);
                            var loc = Paths.RiskyLocation(path) ?? (path.IndexOf(@"\AppData\", StringComparison.OrdinalIgnoreCase) >= 0 ? "AppData" : null);
                            if (loc != null)
                                SuspiciousDriver(ctx, M, path, "Kullanıcı klasörüne işaret eden sürücü servisi",
                                    $"\"{name}\" servisi {loc} konumundaki bir sürücüyü yüklüyor.", null);
                        }
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// A kernel driver outside System32 is high severity when unsigned. A validly signed one (e.g. WinDivert used by
        /// GoodbyeDPI/SplitWire) is reported as low so the admin still sees it without it looking like a cheat.
        /// </summary>
        internal static void SuspiciousDriver(ScanContext ctx, string module, string path, string title, string detail, string time)
        {
            bool exists = Paths.Exists(path);
            bool signed = exists && Trust.IsSigned(path);
            if (signed)
                ctx.Add(module, "low", title + " (imzalı)", detail + " Dosya geçerli dijital imzaya sahip; DPI atlatma/VPN araçları da bunu yapar.", path, time);
            else
                ctx.Add(module, "high", title, detail + (exists ? " Dosya dijital olarak imzalanmamış." : " Dosya artık diskte yok."), path, time);
        }

        private static string Rot13(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (c >= 'a' && c <= 'z') sb.Append((char)('a' + (c - 'a' + 13) % 26));
                else if (c >= 'A' && c <= 'Z') sb.Append((char)('A' + (c - 'A' + 13) % 26));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        internal static void SortByTime(List<Dictionary<string, object>> rows, string key)
        {
            lock (rows) rows.Sort((a, b) => string.CompareOrdinal(b.Str(key) ?? "", a.Str(key) ?? ""));
        }
    }
}
