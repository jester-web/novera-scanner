using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>Windows forensic artifacts: Prefetch, Shimcache (AppCompatCache), Amcache, Recycle Bin.</summary>
    internal sealed class ForensicModule : ScanModule
    {
        public override string Id => "forensic";
        public override string Name => "Adli kayıtlar (Prefetch, Shimcache, Amcache)";
        public override string StatusText => "Reading forensic artifacts…";
        public override double Weight => 20;

        private const string M = "Adli kayıt";

        public override void Run(ScanContext ctx)
        {
            var notes = new List<string>();
            void Step(string what, Action a)
            {
                try { a(); } catch (Exception ex) { notes.Add(what + ": " + ex.Message); }
            }
            Step("Prefetch", () => Prefetch(ctx));
            ctx.Progress(0.45);
            Step("Shimcache", () => Shimcache(ctx));
            ctx.Progress(0.6);
            Step("Amcache", () => Amcache(ctx, notes));
            ctx.Progress(0.9);
            Step("Çöp kutusu", () => RecycleBin(ctx));
            notes.Add("SRUM bu sürümde okunmuyor.");
            Note = string.Join(" · ", notes);
            ctx.Progress(1);
        }

        // ---------------- Prefetch ----------------

        private void Prefetch(ScanContext ctx)
        {
            var dir = Path.Combine(Paths.WinDir, "Prefetch");
            FileInfo[] files;
            try { files = new DirectoryInfo(dir).GetFiles("*.pf"); }
            catch (UnauthorizedAccessException) { throw new Exception("erişim reddedildi (yönetici izni gerekli)"); }

            if (files.Length < 15 && "Açık".Equals(ctx.System.Str("prefetch")))
                ctx.Add(M, "medium", "Prefetch klasörü neredeyse boş",
                    $"Prefetch açık ama yalnızca {files.Length} kayıt var. Klasör yakın zamanda temizlenmiş olabilir.", dir);
            else if (files.Length > 0)
            {
                var oldest = files.Min(f => f.CreationTimeUtc);
                if (DateTime.UtcNow - oldest < TimeSpan.FromHours(24) && files.Length < 60)
                    ctx.Add(M, "medium", "Prefetch kayıtlarının hepsi son 24 saatte oluşmuş",
                        "En eski Prefetch kaydı 24 saatten yeni. Klasör temizlenmiş olabilir.", dir, Json.Iso(oldest));
            }

            int i = 0;
            foreach (var f in files.OrderByDescending(x => x.LastWriteTimeUtc))
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                var exe = f.Name.Contains("-") ? f.Name.Substring(0, f.Name.LastIndexOf('-')) : Path.GetFileNameWithoutExtension(f.Name);
                var lastRun = Json.Iso(f.LastWriteTimeUtc);
                string fullPath = null;
                var runs = new List<string>();
                int refs = 0;
                try
                {
                    var data = Decompress(File.ReadAllBytes(f.FullName));
                    if (data != null && data.Length > 0x100 && Encoding.ASCII.GetString(data, 4, 4) == "SCCA")
                    {
                        int version = BitConverter.ToInt32(data, 0);
                        if (version >= 26)
                            for (int r = 0; r < 8; r++)
                            {
                                var t = Json.IsoFileTime(BitConverter.ToInt64(data, 0x80 + r * 8));
                                if (t != null) runs.Add(t);
                            }
                        int strOff = BitConverter.ToInt32(data, 100), strLen = BitConverter.ToInt32(data, 104);
                        if (strOff > 0 && strLen > 0 && strOff + strLen <= data.Length)
                        {
                            foreach (var s in Encoding.Unicode.GetString(data, strOff, strLen).Split('\0'))
                            {
                                if (s.Length == 0) continue;
                                refs++;
                                if (fullPath == null && Paths.FileName(s).Equals(exe, StringComparison.OrdinalIgnoreCase)) fullPath = s;
                                // referenced DLLs / files loaded by this program
                                if (s.EndsWith(".DLL", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".SYS", StringComparison.OrdinalIgnoreCase) ||
                                    s.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".LUA", StringComparison.OrdinalIgnoreCase))
                                    ctx.CheckText(M, s, "Prefetch (" + exe + " tarafından yüklenen dosya)", StripVolume(s), lastRun);
                            }
                        }
                    }
                }
                catch { }

                var shown = fullPath != null ? StripVolume(fullPath) : exe;
                ctx.AddRow("prefetch", new Dictionary<string, object>
                {
                    ["exe"] = exe, ["path"] = shown, ["lastRun"] = runs.FirstOrDefault() ?? lastRun, ["previousRuns"] = runs.Skip(1).ToArray(),
                    ["created"] = Json.Iso(f.CreationTimeUtc), ["files"] = refs
                }, 1500);
                ctx.CheckText(M, shown, "Prefetch", shown, lastRun);
                Items++;
                if (++i % 25 == 0) ctx.Progress(0.45 * i / files.Length);
            }
        }

        private static string StripVolume(string p)
        {
            // \VOLUME{01d7...-abcd}\USERS\X\DOWNLOADS\A.EXE → \USERS\X\DOWNLOADS\A.EXE
            if (p.StartsWith(@"\VOLUME{", StringComparison.OrdinalIgnoreCase))
            {
                int i = p.IndexOf('}');
                if (i > 0) return p.Substring(i + 1);
            }
            return Paths.FromDevice(p);
        }

        private static byte[] Decompress(byte[] raw)
        {
            if (raw.Length < 8) return null;
            if (!(raw[0] == 'M' && raw[1] == 'A' && raw[2] == 'M')) return raw; // older, uncompressed format
            int size = BitConverter.ToInt32(raw, 4);
            if (size <= 0 || size > 64 * 1024 * 1024) return null;
            const ushort XpressHuff = 4;
            if (Win32.RtlGetCompressionWorkSpaceSize(XpressHuff, out uint ws, out _) != 0) return null;
            var output = new byte[size];
            var input = new byte[raw.Length - 8];
            Buffer.BlockCopy(raw, 8, input, 0, input.Length);
            return Win32.RtlDecompressBufferEx(XpressHuff, output, size, input, input.Length, out _, new byte[ws]) == 0 ? output : null;
        }

        // ---------------- Shimcache ----------------

        private void Shimcache(ScanContext ctx)
        {
            byte[] b;
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\AppCompatCache"))
                b = k?.GetValue("AppCompatCache") as byte[];
            if (b == null || b.Length < 0x40) return;

            int off = BitConverter.ToInt32(b, 0); // header size: 0x30 / 0x34 on Windows 10/11
            if (off < 0x30 || off > 0x80) return;
            int order = 0;
            while (off + 12 <= b.Length && order < 2048)
            {
                if (b[off] != '1' || b[off + 1] != '0' || b[off + 2] != 't' || b[off + 3] != 's') break;
                int entrySize = BitConverter.ToInt32(b, off + 8);
                int p = off + 12;
                int pathLen = BitConverter.ToUInt16(b, p);
                if (p + 2 + pathLen + 12 > b.Length) break;
                var path = Encoding.Unicode.GetString(b, p + 2, pathLen);
                long ft = BitConverter.ToInt64(b, p + 2 + pathLen);
                var time = Json.IsoFileTime(ft);
                path = path.StartsWith(@"\??\") ? path.Substring(4) : path;
                ctx.AddRow("shimcache", new Dictionary<string, object> { ["order"] = order, ["path"] = path, ["modified"] = time, ["exists"] = Paths.Exists(path) }, 1500);
                ctx.CheckText(M, path, "Shimcache", path, time);
                Items++;
                order++;
                off += 12 + entrySize;
            }
        }

        // ---------------- Amcache ----------------

        private void Amcache(ScanContext ctx, List<string> notes)
        {
            var src = Path.Combine(Paths.WinDir, @"appcompat\Programs\Amcache.hve");
            if (!File.Exists(src)) { notes.Add(ctx.Elevated ? "Amcache bulunamadı" : "Amcache okunamadı (yönetici izni gerekli)"); return; }
            var tmp = Path.Combine(Path.GetTempPath(), "novera_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".hve");
            try
            {
                if (!CopyLocked(src, tmp)) { notes.Add("Amcache kopyalanamadı (yönetici izni / VSS gerekli)"); return; }
                const int KEY_READ = 0x20019;
                int rc = Win32.RegLoadAppKey(tmp, out var hkey, KEY_READ, 0, 0);
                if (rc != 0) { notes.Add("Amcache açılamadı (" + rc + ")"); return; }
                using (var root = RegistryKey.FromHandle(new SafeRegistryHandle(hkey, true)))
                using (var inv = root.OpenSubKey(@"Root\InventoryApplicationFile"))
                {
                    if (inv == null) { notes.Add("Amcache InventoryApplicationFile yok"); return; }
                    foreach (var id in inv.GetSubKeyNames())
                    {
                        using (var e = inv.OpenSubKey(id))
                        {
                            if (e == null) continue;
                            var path = e.GetValue("LowerCaseLongPath") as string;
                            var fileId = e.GetValue("FileId") as string;
                            var sha1 = fileId != null && fileId.Length == 44 ? fileId.Substring(4).ToLowerInvariant() : null;
                            var link = e.GetValue("LinkDate") as string;
                            var publisher = e.GetValue("Publisher") as string;
                            ctx.AddRow("amcache", new Dictionary<string, object>
                            { ["path"] = path, ["sha1"] = sha1, ["publisher"] = publisher, ["linkDate"] = link, ["exists"] = Paths.Exists(path) }, 2500);
                            ctx.CheckText(M, path, "Amcache", path);
                            if (sha1 != null && ctx.Sigs.Sha1.TryGetValue(sha1, out var sig))
                                ctx.Add(M, sig.Severity, sig.Display, "Amcache: dosyanın SHA-1 özeti bilinen imzayla eşleşti (dosya silinmiş olsa bile kayıt kalır).", path, null, sig.Tag);
                            Items++;
                        }
                    }
                }
            }
            finally
            {
                foreach (var f in new[] { tmp, tmp + ".LOG1", tmp + ".LOG2" })
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
        }

        /// <summary>Copies a file held open by Windows via a shadow copy (esentutl ships with Windows).</summary>
        private static bool CopyLocked(string src, string dst)
        {
            try { File.Copy(src, dst, true); return true; } catch { }
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Paths.WinDir, @"System32\esentutl.exe"), $"/y \"{src}\" /vss /d \"{dst}\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(45000)) { try { p.Kill(); } catch { } return false; }
                }
                return File.Exists(dst);
            }
            catch { return false; }
        }

        // ---------------- Recycle Bin ----------------

        private void RecycleBin(ScanContext ctx)
        {
            var root = Path.Combine(Paths.SystemDrive + "\\", "$Recycle.Bin");
            string[] sids;
            try { sids = Directory.GetDirectories(root); } catch { return; }
            foreach (var sidDir in sids)
            {
                string[] infos;
                try { infos = Directory.GetFiles(sidDir, "$I*"); } catch { continue; }
                foreach (var f in infos.Take(2000))
                {
                    try
                    {
                        var b = File.ReadAllBytes(f);
                        if (b.Length < 28) continue;
                        long version = BitConverter.ToInt64(b, 0);
                        long size = BitConverter.ToInt64(b, 8);
                        var deleted = Json.IsoFileTime(BitConverter.ToInt64(b, 16));
                        string original = version == 2
                            ? Encoding.Unicode.GetString(b, 28, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28))
                            : Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
                        original = original.TrimEnd('\0');
                        ctx.AddRow("recycleBin", new Dictionary<string, object> { ["path"] = original, ["size"] = size, ["deleted"] = deleted }, 1500);
                        ctx.CheckText(M, original, "Çöp kutusu (silinmiş dosya)", original, deleted);
                        Items++;
                    }
                    catch { }
                }
            }
            RegistryModule.SortByTime(ctx.Artifact("recycleBin"), "deleted");
        }
    }
}
