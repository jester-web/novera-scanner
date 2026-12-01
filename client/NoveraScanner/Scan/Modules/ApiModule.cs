using System;
using System.Collections.Generic;
using System.Linq;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>
    /// Static API analysis: reads the import table of unsigned executables found in user folders, running
    /// processes and FiveM modules, and flags import combinations typical for injectors, external cheats and driver mappers.
    /// </summary>
    internal sealed class ApiModule : ScanModule
    {
        public override string Id => "api";
        public override string Name => "API çağrı analizi";
        public override string StatusText => "Analyzing API usage…";
        public override double Weight => 8;

        private const string M = "API analizi";

        private static readonly string[] Open = { "OpenProcess", "NtOpenProcess", "ZwOpenProcess" };
        private static readonly string[] Alloc = { "VirtualAllocEx", "VirtualAllocExNuma", "NtAllocateVirtualMemory", "ZwAllocateVirtualMemory" };
        private static readonly string[] Write = { "WriteProcessMemory", "NtWriteVirtualMemory", "ZwWriteVirtualMemory" };
        private static readonly string[] Read = { "ReadProcessMemory", "NtReadVirtualMemory", "ZwReadVirtualMemory" };
        private static readonly string[] Thread = { "CreateRemoteThread", "CreateRemoteThreadEx", "NtCreateThreadEx", "ZwCreateThreadEx", "RtlCreateUserThread", "QueueUserAPC", "NtQueueApcThread", "SetThreadContext", "NtSetContextThread" };
        private static readonly string[] Hook = { "SetWindowsHookExA", "SetWindowsHookExW" };
        private static readonly string[] Driver = { "NtLoadDriver", "ZwLoadDriver" };
        private static readonly string[] Input = { "SendInput", "mouse_event", "keybd_event" };
        private static readonly string[] Overlay = { "SetLayeredWindowAttributes", "DwmExtendFrameIntoClientArea", "UpdateLayeredWindow" };

        public override void Run(ScanContext ctx)
        {
            List<string> files;
            lock (ctx.Candidates) files = ctx.Candidates.Take(400).ToList();
            for (int i = 0; i < files.Count; i++)
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                Analyze(ctx, files[i]);
                if (i % 10 == 0) ctx.Progress((double)i / files.Count);
            }
            Items = files.Count;
            ctx.Progress(1);
        }

        private static bool Has(PeInfo pe, string[] names) => names.Any(pe.Imports.Contains);

        private void Analyze(ScanContext ctx, string path)
        {
            var pe = PeInfo.FromFile(path);
            if (pe == null) return;

            var rules = new List<(string sev, string title, string detail)>();
            bool open = Has(pe, Open);
            if (open && Has(pe, Alloc) && Has(pe, Write) && Has(pe, Thread))
                rules.Add(("medium", "Injector davranışı (uzak işleme kod yazma + thread)", "OpenProcess + bellek ayırma + WriteProcessMemory + uzak thread/APC importları birlikte var. Klasik DLL injector deseni."));
            else if (open && Has(pe, Write) && Has(pe, Hook))
                rules.Add(("medium", "Injector davranışı (SetWindowsHookEx)", "Başka işleme yazma ve global hook importları birlikte var."));
            if (Has(pe, Driver))
                rules.Add(("medium", "Sürücü yükleme API'si", "NtLoadDriver importu var. Sürücü eşleyiciler (kdmapper vb.) bu API'yi kullanır."));
            if (open && Has(pe, Read) && Has(pe, Input))
                rules.Add(("medium", "Harici okuma + girdi simülasyonu", "Başka işlemin belleğini okuyup fare/klavye girdisi üretebiliyor. Harici aimbot/triggerbot deseni."));
            else if (open && Has(pe, Read) && Has(pe, Write) && Has(pe, Overlay))
                rules.Add(("low", "Harici bellek okuma/yazma + overlay", "Başka işlemin belleğine erişip şeffaf pencere çizebiliyor. Harici ESP deseni."));

            var packer = pe.Sections.FirstOrDefault(s =>
                s.StartsWith(".vmp", StringComparison.OrdinalIgnoreCase) || s.StartsWith(".themida", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith(".enigma", StringComparison.OrdinalIgnoreCase) || s.StartsWith("UPX", StringComparison.OrdinalIgnoreCase) ||
                s.Equals(".winlice", StringComparison.OrdinalIgnoreCase));
            if (packer != null && Paths.RiskyLocation(path) != null)
                rules.Add(("low", "Korumalı/paketlenmiş çalıştırılabilir (" + packer + ")", "VMProtect/Themida/UPX gibi paketleyiciler hilelerde sık kullanılır, ancak meşru yazılımlarda da görülür."));

            if (rules.Count == 0) return;

            bool signed = Trust.IsSigned(path);
            foreach (var r in rules)
            {
                // A valid Authenticode signature (e.g. Process Hacker, game launchers) lowers the weight to info.
                var sev = signed ? "info" : r.sev;
                ctx.Add(M, sev, r.title, r.detail + (signed ? " Dosya geçerli dijital imzaya sahip." : " Dosya dijital olarak imzalanmamış."), path);
            }
            ctx.AddRow("apiAnalysis", new Dictionary<string, object>
            {
                ["path"] = path, ["signed"] = signed, ["rules"] = string.Join(" | ", rules.Select(r => r.title)),
                ["imports"] = pe.Imports.Count, ["dlls"] = string.Join(", ", pe.Dlls.Take(12))
            }, 600);
        }
    }
}
