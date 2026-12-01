using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>Machine identity, boot/integrity state and event-log signals (log cleared, new driver services).</summary>
    internal sealed class SystemModule : ScanModule
    {
        public override string Id => "system";
        public override string Name => "Sistem bilgisi";
        public override string StatusText => "Collecting system information…";
        public override double Weight => 4;

        private const string M = "Sistem";

        public override void Run(ScanContext ctx)
        {
            var sys = ctx.System;
            ctx.Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            if (ctx.Elevated) { try { Process.EnterDebugMode(); } catch { } }

            sys["machineName"] = Environment.MachineName;
            sys["userName"] = Environment.UserName;
            sys["elevated"] = ctx.Elevated;

            using (var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                var product = cv?.GetValue("ProductName") as string;
                var build = cv?.GetValue("CurrentBuild") as string;
                if (int.TryParse(build, out var b) && b >= 22000 && product != null) product = product.Replace("Windows 10", "Windows 11");
                sys["os"] = (product + " " + (cv?.GetValue("DisplayVersion") as string ?? cv?.GetValue("ReleaseId") as string)).Trim();
                sys["build"] = build + "." + cv?.GetValue("UBR");
                try
                {
                    var rawInstall = cv?.GetValue("InstallDate");
                    if (rawInstall != null && long.TryParse(rawInstall.ToString(), out var installSec) && installSec > 0)
                        sys["installDate"] = Json.Iso(DateTimeOffset.FromUnixTimeSeconds(installSec).UtcDateTime);
                }
                catch { }
            }

            var uptime = TimeSpan.FromMilliseconds(Win32.GetTickCount64());
            sys["bootTime"] = Json.Iso(DateTime.UtcNow - uptime);
            sys["uptimeMinutes"] = (long)uptime.TotalMinutes;
            sys["timeZone"] = TimeZoneInfo.Local.Id;
            if (uptime.TotalMinutes < 20)
                ctx.Add(M, "low", "Bilgisayar taramadan kısa süre önce yeniden başlatılmış",
                    $"Açık kalma süresi {(int)uptime.TotalMinutes} dk. Yeniden başlatma bellekteki izleri siler.");

            using (var crypt = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
            {
                var guid = crypt?.GetValue("MachineGuid") as string;
                if (guid != null)
                    using (var sha = SHA256.Create())
                        sys["hwid"] = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(guid)).Take(10).Select(x => x.ToString("x2")));
            }

            using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            {
                var man = bios?.GetValue("SystemManufacturer") as string;
                var model = bios?.GetValue("SystemProductName") as string;
                sys["manufacturer"] = man;
                sys["model"] = model;
                sys["biosVersion"] = bios?.GetValue("BIOSVersion") as string;
                var both = ((man ?? "") + " " + (model ?? "")).ToLowerInvariant();
                var vm = new[] { "vmware", "virtualbox", "qemu", "kvm", "xen", "parallels", "virtual machine", "bochs" }.FirstOrDefault(both.Contains);
                sys["hypervisor"] = vm != null;
                if (vm != null) ctx.Add(M, "low", "Sanal makinede çalışıyor", $"Üretici/model: {man} {model}");
            }

            using (var sb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
            {
                var v = sb?.GetValue("UEFISecureBootEnabled");
                sys["secureBoot"] = v == null ? "Desteklenmiyor / Legacy BIOS" : Convert.ToInt32(v) == 1 ? "Açık" : "Kapalı";
                if (v == null || Convert.ToInt32(v) != 1)
                    ctx.Add(M, "low", "Secure Boot kapalı",
                        "Tek başına hile göstergesi değildir; ancak UEFI/bootkit tabanlı hileler genellikle Secure Boot'un kapalı olmasını gerektirir.");
            }

            using (var ctl = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control"))
            {
                var opts = (ctl?.GetValue("SystemStartOptions") as string ?? "").ToUpperInvariant();
                bool test = opts.Contains("TESTSIGNING");
                bool noInt = opts.Contains("DISABLE_INTEGRITY_CHECKS");
                sys["testSigning"] = test;
                sys["integrityChecks"] = noInt ? "Kapalı" : "Açık";
                if (test) ctx.Add(M, "medium", "Test-signing modu açık", "İmzasız çekirdek sürücülerinin yüklenmesine izin verir. Kernel hileleri bu modu kullanır.", opts.Trim());
                if (noInt) ctx.Add(M, "medium", "Sürücü imza denetimi kapatılmış", "nointegritychecks açık; imzasız sürücü yüklenebilir.", opts.Trim());
            }

            using (var pf = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters"))
            {
                var v = pf?.GetValue("EnablePrefetcher");
                bool on = v == null || Convert.ToInt32(v) != 0;
                sys["prefetch"] = on ? "Açık" : "Kapalı";
                if (!on) ctx.Add(M, "medium", "Prefetch kapatılmış", "Prefetch, çalıştırılan programların izini tutar. Kapatılması iz gizleme amaçlı olabilir.");
            }
            ctx.Progress(0.4);

            EventLogChecks(ctx);
            Items = sys.Count;
        }

        private static void EventLogChecks(ScanContext ctx)
        {
            var since = DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-ddTHH:mm:ss.000Z");
            void Query(string log, string xpath, Action<EventRecord> each)
            {
                try
                {
                    using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true }))
                    {
                        int n = 0;
                        for (var e = reader.ReadEvent(); e != null && n < 300; e = reader.ReadEvent(), n++)
                            using (e) each(e);
                    }
                }
                catch { /* log not accessible without admin */ }
            }

            // Log cleared
            Query("System", $"*[System[(EventID=104) and TimeCreated[@SystemTime>='{since}']]]", e =>
            {
                ctx.AddRow("eventLog", new Dictionary<string, object> { ["time"] = Json.Iso(e.TimeCreated ?? DateTime.MinValue), ["event"] = "104 Günlük temizlendi", ["detail"] = SafeProp(e, 1) });
                ctx.Add(M, "medium", "Windows olay günlüğü temizlenmiş", "Son 30 gün içinde bir olay günlüğü silinmiş (System 104).", null, Json.Iso(e.TimeCreated ?? DateTime.MinValue));
            });
            Query("Security", $"*[System[(EventID=1102) and TimeCreated[@SystemTime>='{since}']]]", e =>
            {
                ctx.AddRow("eventLog", new Dictionary<string, object> { ["time"] = Json.Iso(e.TimeCreated ?? DateTime.MinValue), ["event"] = "1102 Güvenlik günlüğü temizlendi" });
                ctx.Add(M, "medium", "Güvenlik günlüğü temizlenmiş", "Son 30 gün içinde Security günlüğü silinmiş (1102).", null, Json.Iso(e.TimeCreated ?? DateTime.MinValue));
            });
            ctx.Progress(0.7);

            // New services (driver mappers such as kdmapper register a temporary kernel service)
            Query("System", $"*[System[Provider[@Name='Service Control Manager'] and (EventID=7045) and TimeCreated[@SystemTime>='{since}']]]", e =>
            {
                var name = SafeProp(e, 0);
                var file = SafeProp(e, 1);
                var type = SafeProp(e, 2);
                var time = Json.Iso(e.TimeCreated ?? DateTime.MinValue);
                ctx.AddRow("eventLog", new Dictionary<string, object> { ["time"] = time, ["event"] = "7045 Servis kuruldu", ["service"] = name, ["path"] = file, ["type"] = type });
                ctx.CheckText(M, name + " " + file, "Yeni kurulan servis", file, time);
                var norm = Paths.NormalizeDriver((file ?? "").Trim('"'));
                bool kernel = (type ?? "").IndexOf("kernel", StringComparison.OrdinalIgnoreCase) >= 0 || (type ?? "").Contains("çekirdek") || norm.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
                var loc = Paths.RiskyLocation(norm) ?? (norm.IndexOf(@"\AppData\", StringComparison.OrdinalIgnoreCase) >= 0 ? "AppData" : null);
                if (kernel && loc != null)
                    RegistryModule.SuspiciousDriver(ctx, M, norm, "Kullanıcı klasöründen çekirdek sürücüsü servisi kurulmuş",
                        $"Servis \"{name}\" {loc} konumundaki bir .sys dosyasıyla kurulmuş. Sürücü eşleyiciler (kdmapper vb.) bu izi bırakır.", time);
            });
            ctx.Progress(1);
        }

        private static string SafeProp(EventRecord e, int i)
        {
            try { return e.Properties.Count > i ? e.Properties[i].Value?.ToString() : null; } catch { return null; }
        }
    }
}
