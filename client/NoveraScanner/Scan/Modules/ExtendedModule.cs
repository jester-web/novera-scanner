using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NoveraScanner.Scan.Modules
{
    internal sealed class ExtendedModule : ScanModule
    {
        public override string Id => "extended";
        public override string Name => "Ek sistem izleri";
        public override string StatusText => "Checking extended system traces…";
        public override double Weight => 3;
        private const string M = "Ek sistem";

        public override void Run(ScanContext ctx)
        {
            Defender(ctx);
            SecurityEvents(ctx);
            UsbAndPci(ctx);
            Accounts(ctx);
            HVCI(ctx);
            ctx.Progress(1);
        }

        private static void Defender(ScanContext ctx)
        {
            Query(ctx, "Microsoft-Windows-Windows Defender/Operational", "*[System[(EventID=1116 or EventID=1117 or EventID=5007)]]", e =>
            {
                ctx.AddRow("defenderEvents", new System.Collections.Generic.Dictionary<string, object>
                { ["event"] = e.Id, ["time"] = Json.Iso(e.TimeCreated ?? DateTime.MinValue), ["message"] = e.FormatDescription() }, 300);
                if (e.Id == 1116) ctx.Add(M, "medium", "Windows Defender tehdit algıladı", "Defender Operational günlüğünde tehdit algılama kaydı bulundu.", null, Json.Iso(e.TimeCreated ?? DateTime.MinValue));
            });
        }

        private static void SecurityEvents(ScanContext ctx)
        {
            Query(ctx, "Security", "*[System[(EventID=4616)]]", e =>
            {
                ctx.AddRow("eventLog", new System.Collections.Generic.Dictionary<string, object>
                { ["time"] = Json.Iso(e.TimeCreated ?? DateTime.MinValue), ["event"] = "4616 Sistem saati değiştirildi" }, 300);
                ctx.Add(M, "low", "Sistem saati değişikliği kaydı", "Security günlüğünde 4616 saat değişikliği olayı bulundu.", null, Json.Iso(e.TimeCreated ?? DateTime.MinValue));
            });
        }

        private static void UsbAndPci(ScanContext ctx)
        {
            var usb = CountSubKeys(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Enum\USBSTOR");
            ctx.System["usbStorageDevices"] = usb;
            ctx.AddRow("hardware", new System.Collections.Generic.Dictionary<string, object> { ["type"] = "USB storage", ["count"] = usb }, 20);
            var pci = CountSubKeys(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Enum\PCI");
            ctx.System["pciDevices"] = pci;
            ctx.AddRow("hardware", new System.Collections.Generic.Dictionary<string, object> { ["type"] = "PCI", ["count"] = pci }, 20);
        }

        private static void Accounts(ScanContext ctx)
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var steamPath = GetSteamPath();
            var steamUserData = !string.IsNullOrEmpty(steamPath)
                ? Path.Combine(steamPath, "userdata")
                : Path.Combine(profile, @"AppData\Local\Steam\userdata");
            var rockstar = Path.Combine(profile, @"Documents\Rockstar Games");
            var fivem = Path.Combine(profile, @"AppData\Local\FiveM\FiveM.app");
            var rows = new[] { ("Steam", steamUserData), ("Rockstar", rockstar), ("FiveM", fivem) };
            foreach (var (name, path) in rows)
            {
                var exists = Directory.Exists(path);
                ctx.AddRow("accountTraces", new Dictionary<string, object> { ["service"] = name, ["path"] = path, ["present"] = exists }, 20);
            }

            var steamIds = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (Directory.Exists(steamUserData))
                {
                    foreach (var dir in Directory.GetDirectories(steamUserData))
                    {
                        var folder = Path.GetFileName(dir);
                        if (long.TryParse(folder, out var id3) && id3 > 0 && id3 < 10_000_000_000L)
                            steamIds.Add((76561197960265728L + id3).ToString());
                    }
                }
            }
            catch { }
            try
            {
                if (!string.IsNullOrEmpty(steamPath))
                {
                    var loginUsers = Path.Combine(steamPath, "config", "loginusers.vdf");
                    if (File.Exists(loginUsers))
                    {
                        var text = File.ReadAllText(loginUsers);
                        foreach (Match m in Regex.Matches(text, "\"(7656119\\d{10})\""))
                            steamIds.Add(m.Groups[1].Value);
                    }
                }
            }
            catch { }

            if (steamIds.Count > 0)
            {
                var list = steamIds.Take(25).ToList();
                ctx.System["steamIds"] = list;
                foreach (var sid in list)
                    ctx.AddRow("accountTraces", new Dictionary<string, object> { ["service"] = "SteamID64", ["path"] = sid, ["present"] = true }, 40);
            }
        }

        private static string GetSteamPath()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    var p = k?.GetValue("SteamPath") as string;
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) return p.Replace('/', '\\');
                }
            }
            catch { }
            var def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            return Directory.Exists(def) ? def : null;
        }

        private static void HVCI(ScanContext ctx)
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity"))
            {
                var enabled = Convert.ToInt32(k?.GetValue("Enabled", 0) ?? 0) != 0;
                ctx.System["hvciEnabled"] = enabled;
            }
        }

        private static int CountSubKeys(RegistryKey root, string path)
        {
            try { using (var k = root.OpenSubKey(path)) return k?.GetSubKeyNames().Length ?? 0; } catch { return 0; }
        }

        private static void Query(ScanContext ctx, string log, string xpath, Action<EventRecord> use)
        {
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true }))
                {
                    for (int i = 0; i < 300; i++) { using (var e = reader.ReadEvent()) { if (e == null) break; use(e); } }
                }
            }
            catch { }
        }
    }
}
