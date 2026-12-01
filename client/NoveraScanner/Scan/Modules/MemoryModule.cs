using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NoveraScanner.Native;

namespace NoveraScanner.Scan.Modules
{
    /// <summary>
    /// Read-only analysis of the FiveM / GTA processes: loaded modules, executable private memory
    /// (manual-map traces), inline hooks on common APIs and signature strings in private memory.
    /// </summary>
    internal sealed class MemoryModule : ScanModule
    {
        public override string Id => "memory";
        public override string Name => "Bellek analizi (FiveM)";
        public override string StatusText => "Scanning process memory traces…";
        public override double Weight => 25;

        private const string M = "Bellek";
        private const long RegionCap = 64L * 1024 * 1024;
        private const long TotalCap = 1024L * 1024 * 1024;
        private const int Chunk = 4 * 1024 * 1024;

        private static readonly string[][] HookTargets =
        {
            new[] { "ntdll.dll", "NtReadVirtualMemory" }, new[] { "ntdll.dll", "NtWriteVirtualMemory" },
            new[] { "ntdll.dll", "NtProtectVirtualMemory" }, new[] { "ntdll.dll", "NtQueryVirtualMemory" },
            new[] { "ntdll.dll", "NtCreateThreadEx" }, new[] { "ntdll.dll", "LdrLoadDll" },
            new[] { "kernelbase.dll", "LoadLibraryExW" }, new[] { "kernelbase.dll", "VirtualProtect" },
            new[] { "user32.dll", "GetAsyncKeyState" }, new[] { "user32.dll", "SetCursorPos" }, new[] { "user32.dll", "GetCursorPos" },
            new[] { "dxgi.dll", "CreateDXGIFactory1" }, new[] { "d3d11.dll", "D3D11CreateDevice" },
        };

        public override void Run(ScanContext ctx)
        {
            var targets = Process.GetProcesses().Where(p =>
                p.ProcessName.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase) ||
                p.ProcessName.StartsWith("GTA5", StringComparison.OrdinalIgnoreCase)).ToList();

            if (targets.Count == 0)
            {
                Note = "FiveM çalışmıyordu; bellek analizi yapılmadı.";
                ctx.Add(M, "info", "FiveM tarama sırasında çalışmıyordu", "Bellek analizi için oyuncudan FiveM açıkken taramayı başlatmasını iste.");
                return;
            }

            // Biggest first: the game process (FiveM_GTAProcess / FiveM_bXXXX_GTAProcess) carries the most memory.
            var ordered = targets.OrderByDescending(p => { try { return p.PrivateMemorySize64; } catch { return 0L; } }).ToList();
            var search = new MultiSearch(ctx.Sigs.MemStrings);
            for (int i = 0; i < ordered.Count; i++)
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                var p = ordered[i];
                try { ScanProcess(ctx, p, search, i, ordered.Count); }
                catch (Exception ex) { Note = ex.Message; }
                finally { p.Dispose(); }
                Items++;
                ctx.Progress((i + 1.0) / ordered.Count);
            }
            foreach (var p in targets) p.Dispose();
        }

        private void ScanProcess(ScanContext ctx, Process p, MultiSearch search, int index, int count)
        {
            string pname = p.ProcessName + ".exe";
            var h = Win32.OpenProcess(Win32.PROCESS_QUERY_INFORMATION | Win32.PROCESS_VM_READ, false, p.Id);
            if (h == IntPtr.Zero)
            {
                ctx.Add(M, "info", "İşlem belleği açılamadı", $"{pname} (PID {p.Id}) — Win32 hata {Marshal.GetLastWin32Error()}. Tarayıcı yönetici olarak çalışmamış olabilir.");
                return;
            }
            try
            {
                if (Win32.IsWow64Process(h, out bool wow) && wow) return; // FiveM is 64-bit; skip helper 32-bit processes

                var modules = Win32.EnumModules(h);
                foreach (var m in modules)
                {
                    bool system = Paths.IsUnderWindows(m.Path);
                    bool fivem = Paths.IsFiveM(m.Path);
                    var loc = Paths.RiskyLocation(m.Path);
                    ctx.AddRow("fivemModules", new Dictionary<string, object>
                    {
                        ["process"] = pname, ["module"] = m.Name, ["path"] = m.Path, ["base"] = "0x" + m.Base.ToString("X"),
                        ["size"] = m.Size, ["location"] = system ? "Windows" : fivem ? "FiveM" : loc ?? "Diğer"
                    }, 3000);
                    ctx.CheckText(M, m.Path, pname + " içine yüklenmiş modül", m.Path);
                    if (!system && !fivem)
                    {
                        ctx.CheckHash(M, m.Path, pname + " modülü");
                        ctx.AddCandidate(m.Path);
                        if (loc != null || m.Path.IndexOf(@"\AppData\Roaming\", StringComparison.OrdinalIgnoreCase) >= 0)
                            ctx.Add(M, "medium", "FiveM işlemine şüpheli konumdan DLL yüklenmiş",
                                $"{m.Name}, {pname} içine {(loc ?? "AppData\\Roaming")} konumundan yüklenmiş.", m.Path);
                        if (m.Path.IndexOf(@"\FiveM.app\plugins\", StringComparison.OrdinalIgnoreCase) >= 0)
                            ctx.Add(M, "low", "FiveM plugins klasöründen yüklenen DLL", $"{m.Name} plugins klasöründen yüklenmiş (ReShade gibi meşru araçlar da burayı kullanır).", m.Path);
                    }
                }
                ctx.Progress((index + 0.15) / count);

                CheckHooks(ctx, h, pname, modules);
                ctx.Progress((index + 0.25) / count);

                WalkMemory(ctx, h, pname, modules, search, index, count);
            }
            finally { Win32.CloseHandle(h); }
        }

        private static void WalkMemory(ScanContext ctx, IntPtr h, string pname, List<Win32.ModuleEntry> modules, MultiSearch search, int index, int count)
        {
            long addr = 0, scanned = 0;
            int execPrivate = 0, rwx = 0, peImages = 0;
            var hits = new HashSet<int>();
            var mbiSize = new IntPtr(Marshal.SizeOf(typeof(Win32.MEMORY_BASIC_INFORMATION)));
            var buf = new byte[Chunk + 512];

            while (Win32.VirtualQueryEx(h, new IntPtr(addr), out var mbi, mbiSize) != IntPtr.Zero)
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                long size = mbi.RegionSize.ToInt64();
                long next = mbi.BaseAddress.ToInt64() + size;
                if (size <= 0 || next <= addr) break;

                bool committed = mbi.State == Win32.MEM_COMMIT;
                bool priv = mbi.Type == Win32.MEM_PRIVATE;
                bool guard = (mbi.Protect & Win32.PAGE_GUARD) != 0 || mbi.Protect == Win32.PAGE_NOACCESS || mbi.Protect == 0;
                if (committed && priv && !guard)
                {
                    long b = mbi.BaseAddress.ToInt64();
                    if ((mbi.Protect & Win32.PAGE_EXECUTE_ANY) != 0)
                    {
                        execPrivate++;
                        if (mbi.Protect == Win32.PAGE_EXECUTE_READWRITE) rwx++;
                        var head = Win32.Read(h, b, 0x400);
                        if (head != null && head.Length >= 0x40 && head[0] == 'M' && head[1] == 'Z')
                        {
                            int e = BitConverter.ToInt32(head, 0x3C);
                            if (e > 0 && e + 4 <= head.Length && head[e] == 'P' && head[e + 1] == 'E')
                            {
                                peImages++;
                                ctx.AddRow("memoryRegions", new Dictionary<string, object>
                                { ["process"] = pname, ["address"] = "0x" + b.ToString("X"), ["size"] = size, ["protect"] = "0x" + mbi.Protect.ToString("X"), ["kind"] = "PE başlığı (modül listesinde yok)" }, 500);
                                ctx.Add(M, "medium", "Modül listesinde olmayan çalıştırılabilir PE görüntüsü",
                                    $"{pname} belleğinde 0x{b:X} adresinde {size / 1024} KB'lık özel, çalıştırılabilir bir bölgede PE başlığı var. Manual-map ile enjekte edilmiş DLL izi olabilir.");
                            }
                        }
                    }

                    if (search.Any && scanned < TotalCap && size <= RegionCap)
                    {
                        for (long off = 0; off < size && scanned < TotalCap; off += Chunk)
                        {
                            int len = (int)Math.Min(Chunk + search.MaxBytes, size - off);
                            if (!Win32.ReadProcessMemory(h, new IntPtr(b + off), buf, new IntPtr(len), out var read)) break;
                            int n = (int)read.ToInt64();
                            scanned += n;
                            search.Find(buf, n, (k, wide) =>
                            {
                                if (!hits.Add(k)) return;
                                var s = search.Signatures[k];
                                ctx.Add(M, s.Severity, s.Display,
                                    $"{pname} belleğinde imza metni bulundu: \"{s.Value}\" ({(wide ? "UTF-16" : "ASCII")}, 0x{b + off:X} civarı).", null, null, s.Tag);
                            });
                        }
                    }
                }
                addr = next;
                if ((execPrivate + 1) % 64 == 0) ctx.Progress((index + 0.25 + 0.75 * Math.Min(1.0, scanned / (double)TotalCap)) / count);
            }

            ctx.AddRow("memoryRegions", new Dictionary<string, object>
            {
                ["process"] = pname, ["address"] = "—", ["size"] = scanned, ["protect"] = "—",
                ["kind"] = $"Özet: {execPrivate} özel çalıştırılabilir bölge, {rwx} RWX, {peImages} PE başlıklı, {scanned / (1024 * 1024)} MB metin taraması"
            }, 500);
        }

        // ---------------- inline hook check ----------------

        private static void CheckHooks(ScanContext ctx, IntPtr h, string pname, List<Win32.ModuleEntry> modules)
        {
            foreach (var t in HookTargets)
            {
                try
                {
                    var theirs = modules.FirstOrDefault(m => string.Equals(m.Name, t[0], StringComparison.OrdinalIgnoreCase));
                    if (theirs == null) continue;
                    var ourMod = Win32.GetModuleHandle(t[0]);
                    if (ourMod == IntPtr.Zero) ourMod = Win32.LoadLibraryEx(t[0], IntPtr.Zero, 0);
                    if (ourMod == IntPtr.Zero) continue;
                    var ourFn = Win32.GetProcAddress(ourMod, t[1]);
                    if (ourFn == IntPtr.Zero) continue;
                    long rva = ourFn.ToInt64() - ourMod.ToInt64();
                    long fnAddr = theirs.Base + rva;

                    var mine = new byte[16];
                    Marshal.Copy(ourFn, mine, 0, 16);
                    var remote = Win32.Read(h, fnAddr, 16);
                    if (remote == null || remote.Length < 16 || remote.SequenceEqual(mine)) continue;

                    long target = Decode(remote, fnAddr, h);
                    string owner = "bilinmiyor", ownerPath = null;
                    if (target != 0)
                    {
                        // MinHook-style relays live in private memory next to the module: follow up to two hops.
                        long hop = target;
                        Win32.ModuleEntry mod = null;
                        for (int i = 0; i < 3; i++)
                        {
                            mod = modules.FirstOrDefault(m => m.Contains(hop));
                            if (mod != null) break;
                            var bytes = Win32.Read(h, hop, 16);
                            long n = bytes != null && bytes.Length >= 14 ? Decode(bytes, hop, h) : 0;
                            if (n == 0) break;
                            hop = n;
                        }
                        if (mod != null) { owner = mod.Name; ownerPath = mod.Path; }
                        else owner = "modülsüz bellek";
                    }

                    ctx.AddRow("hooks", new Dictionary<string, object>
                    {
                        ["process"] = pname, ["function"] = t[0] + "!" + t[1], ["target"] = target == 0 ? "çözülemedi" : "0x" + target.ToString("X"),
                        ["owner"] = owner, ["ownerPath"] = ownerPath
                    }, 500);

                    if (target == 0) continue;
                    if (ownerPath == null)
                        ctx.Add(M, "medium", "Modülsüz koda yönlenen API hook'u",
                            $"{pname} içinde {t[0]}!{t[1]} değiştirilmiş ve hedefi hiçbir yüklü modüle ait değil. Enjekte edilmiş kod izi olabilir.");
                    else if (!Paths.IsUnderWindows(ownerPath) && !Paths.IsFiveM(ownerPath) && !Paths.IsUnderProgramFiles(ownerPath))
                        ctx.Add(M, "low", "API hook'u: " + owner,
                            $"{pname} içinde {t[0]}!{t[1]} fonksiyonu {owner} modülüne yönlendirilmiş. (Discord/OBS gibi overlay'ler de hook kullanır.)", ownerPath);
                }
                catch { }
            }
        }

        /// <summary>Decodes common x64 detour prologues and returns the jump destination (0 if not a jump).</summary>
        private static long Decode(byte[] b, long at, IntPtr h)
        {
            if (b[0] == 0xE9) return at + 5 + BitConverter.ToInt32(b, 1);
            if (b[0] == 0xEB) return at + 2 + (sbyte)b[1];
            if (b[0] == 0xFF && b[1] == 0x25)
            {
                long ptr = at + 6 + BitConverter.ToInt32(b, 2);
                var p = Win32.Read(h, ptr, 8);
                return p != null && p.Length == 8 ? BitConverter.ToInt64(p, 0) : 0;
            }
            if (b[0] == 0x48 && b[1] == 0xB8 && b[10] == 0xFF && b[11] == 0xE0) return BitConverter.ToInt64(b, 2);      // mov rax, imm64; jmp rax
            if (b[0] == 0x49 && b[1] == 0xBB && b[10] == 0x41 && b[11] == 0xFF && b[12] == 0xE3) return BitConverter.ToInt64(b, 2); // mov r11, imm64; jmp r11
            if (b[0] == 0x68 && b[5] == 0xC7 && b[6] == 0x44 && b[7] == 0x24 && b[8] == 0x04 && b[13] == 0xC3)             // push lo; mov [rsp+4], hi; ret
                return (long)((ulong)BitConverter.ToUInt32(b, 1) | ((ulong)BitConverter.ToUInt32(b, 9) << 32));
            return 0;
        }
    }

    /// <summary>Single-pass, case-insensitive search for several ASCII / UTF-16LE strings.</summary>
    internal sealed class MultiSearch
    {
        public readonly List<Signature> Signatures;
        private readonly byte[][] _patterns;
        private readonly bool[] _first = new bool[256];
        public readonly int MaxBytes;
        public bool Any => _patterns.Length > 0;

        public MultiSearch(List<Signature> sigs)
        {
            Signatures = sigs.Where(s => s.Lower.Length >= 3 && s.Lower.All(c => c < 128)).ToList();
            _patterns = Signatures.Select(s => Encoding.ASCII.GetBytes(s.Lower)).ToArray();
            foreach (var p in _patterns)
            {
                _first[p[0]] = true;
                if (p[0] >= 'a' && p[0] <= 'z') _first[p[0] - 32] = true;
            }
            MaxBytes = _patterns.Length == 0 ? 0 : _patterns.Max(p => p.Length) * 2;
        }

        private static byte Low(byte c) => c >= 'A' && c <= 'Z' ? (byte)(c + 32) : c;

        public void Find(byte[] buf, int len, Action<int, bool> hit)
        {
            for (int i = 0; i < len; i++)
            {
                if (!_first[buf[i]]) continue;
                byte c = Low(buf[i]);
                for (int k = 0; k < _patterns.Length; k++)
                {
                    var p = _patterns[k];
                    if (p[0] != c) continue;
                    int j;
                    if (i + p.Length <= len)
                    {
                        for (j = 1; j < p.Length && Low(buf[i + j]) == p[j]; j++) { }
                        if (j == p.Length) { hit(k, false); continue; }
                    }
                    if (i + p.Length * 2 <= len)
                    {
                        for (j = 1; j < p.Length && buf[i + 2 * j - 1] == 0 && Low(buf[i + 2 * j]) == p[j]; j++) { }
                        if (j == p.Length) hit(k, true);
                    }
                }
            }
        }
    }
}
