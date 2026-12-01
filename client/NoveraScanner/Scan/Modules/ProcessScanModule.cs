using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>Running processes and loaded kernel drivers.</summary>
    internal sealed class ProcessScanModule : ScanModule
    {
        public override string Id => "process";
        public override string Name => "İşlem ve sürücü taraması";
        public override string StatusText => "Scanning running processes…";
        public override double Weight => 10;

        private const string M = "İşlem";

        public override void Run(ScanContext ctx)
        {
            var procs = Process.GetProcesses();
            int i = 0;
            bool fivem = false;
            bool discord = false;
            int self = Process.GetCurrentProcess().Id;
            foreach (var p in procs.OrderBy(x => x.ProcessName))
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                using (p)
                {
                    if (p.Id == self) continue;
                    try
                    {
                        string name = p.ProcessName, path = Win32.ProcessPath(p.Id), title = null, started = null;
                        try { title = p.MainWindowTitle; } catch { }
                        try { started = Json.Iso(p.StartTime); } catch { }
                        if (name.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("GTA5", StringComparison.OrdinalIgnoreCase)) fivem = true;
                        if (name.Equals("Discord", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DiscordPTB", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DiscordCanary", StringComparison.OrdinalIgnoreCase)) discord = true;

                        ctx.AddRow("processes", new Dictionary<string, object>
                        {
                            ["pid"] = p.Id, ["name"] = name, ["path"] = path, ["started"] = started, ["window"] = string.IsNullOrEmpty(title) ? null : title
                        }, 1000);

                        ctx.CheckText(M, path ?? name + ".exe", "Çalışan işlem", path ?? name, started);
                        if (!string.IsNullOrEmpty(title)) ctx.CheckText(M, title, "Pencere başlığı (" + name + ")", path ?? name, started);

                        if (path != null && !Paths.IsUnderWindows(path))
                        {
                            ctx.CheckHash(M, path, "Çalışan işlem");
                            if (!Paths.IsUnderProgramFiles(path)) ctx.AddCandidate(path);
                            var loc = Paths.RiskyLocation(path);
                            if (loc != null)
                                ctx.Add(M, "low", "İşlem " + loc + " klasöründen çalışıyor", $"\"{name}\" (PID {p.Id}) indirilen/geçici dosyaların bulunduğu bir konumdan çalışıyor.", path, started);
                        }
                    }
                    catch { }
                }
                Items++;
                if (++i % 20 == 0) ctx.Progress(0.7 * i / procs.Length);
            }
            ctx.System["fivemRunning"] = fivem;
            ctx.System["discordRunning"] = discord;

            Drivers(ctx);
            ctx.Progress(1);
        }

        private void Drivers(ScanContext ctx)
        {
            var bases = new IntPtr[2048];
            if (!Win32.EnumDeviceDrivers(bases, bases.Length * IntPtr.Size, out int needed)) { Note = "Sürücü listesi okunamadı (yönetici izni gerekli)."; return; }
            int count = Math.Min(needed / IntPtr.Size, bases.Length);
            var sb = new StringBuilder(1024);
            var driverStore = Paths.WinDir + @"\System32\DriverStore\";
            var drivers = Paths.WinDir + @"\System32\drivers\";
            for (int i = 0; i < count; i++)
            {
                if (bases[i] == IntPtr.Zero) continue;
                sb.Length = 0;
                if (Win32.GetDeviceDriverFileName(bases[i], sb, sb.Capacity) == 0) continue;
                var raw = sb.ToString();
                var path = Paths.NormalizeDriver(raw);
                bool exists = Paths.Exists(path);
                ctx.AddRow("drivers", new Dictionary<string, object> { ["name"] = Paths.FileName(path), ["path"] = path, ["onDisk"] = exists }, 1000);
                ctx.CheckText(M, path, "Yüklü sürücü", path);

                bool standard = path.StartsWith(drivers, StringComparison.OrdinalIgnoreCase) || path.StartsWith(driverStore, StringComparison.OrdinalIgnoreCase);
                if (!standard) ctx.CheckHash(M, path, "Yüklü sürücü");

                var loc = Paths.RiskyLocation(path) ?? (path.IndexOf(@"\AppData\", StringComparison.OrdinalIgnoreCase) >= 0 ? "AppData" : null);
                if (loc != null)
                    RegistryModule.SuspiciousDriver(ctx, M, path, "Kullanıcı klasöründen yüklenmiş çekirdek sürücüsü",
                        $"Sürücü {loc} konumundan yüklenmiş. Normal donanım sürücüleri System32\\drivers altında olur.", null);
                else if (!exists && path.Contains("\\") && !Paths.FileName(path).StartsWith("dump_", StringComparison.OrdinalIgnoreCase))
                    ctx.Add(M, "medium", "Diskte dosyası olmayan yüklü sürücü", "Sürücü bellekte yüklü ama dosyası silinmiş. Sürücü eşleyiciler bu izi bırakabilir.", path);
                Items++;
            }
        }
    }
}
