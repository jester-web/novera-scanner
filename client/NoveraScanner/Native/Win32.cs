using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NoveraScanner.Native
{
    internal static class Win32
    {
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_VM_READ = 0x0010;

        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_PRIVATE = 0x20000;
        public const uint MEM_IMAGE = 0x1000000;
        public const uint PAGE_NOACCESS = 0x01;
        public const uint PAGE_GUARD = 0x100;
        public const uint PAGE_EXECUTE_READWRITE = 0x40;
        public const uint PAGE_EXECUTE_ANY = 0x10 | 0x20 | 0x40 | 0x80;

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public uint Alignment1;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
            public uint Alignment2;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MODULEINFO
        {
            public IntPtr lpBaseOfDll;
            public uint SizeOfImage;
            public IntPtr EntryPoint;
        }

        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        [DllImport("kernel32", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MEMORY_BASIC_INFORMATION mbi, IntPtr len);

        [DllImport("kernel32", SetLastError = true)]
        public static extern bool IsWow64Process(IntPtr h, out bool wow64);

        [DllImport("kernel32")]
        public static extern ulong GetTickCount64();

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint QueryDosDevice(string device, StringBuilder target, int max);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("psapi", SetLastError = true)]
        public static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] modules, int cb, out int needed, uint filter);

        [DllImport("psapi", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetModuleFileNameEx(IntPtr h, IntPtr module, StringBuilder sb, int size);

        [DllImport("psapi", SetLastError = true)]
        public static extern bool GetModuleInformation(IntPtr h, IntPtr module, out MODULEINFO info, int cb);

        [DllImport("psapi", SetLastError = true)]
        public static extern bool EnumDeviceDrivers([Out] IntPtr[] drivers, int cb, out int needed);

        [DllImport("psapi", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetDeviceDriverFileName(IntPtr imageBase, StringBuilder sb, int size);

        [DllImport("shell32", CharSet = CharSet.Unicode)]
        public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("ntdll")]
        public static extern uint RtlGetCompressionWorkSpaceSize(ushort format, out uint bufferWorkspace, out uint fragmentWorkspace);

        [DllImport("ntdll")]
        public static extern uint RtlDecompressBufferEx(ushort format, byte[] output, int outputSize, byte[] input, int inputSize, out int finalSize, byte[] workspace);

        [DllImport("advapi32", CharSet = CharSet.Unicode)]
        public static extern int RegLoadAppKey(string file, out IntPtr hkey, int samDesired, int options, int reserved);

        public static string ProcessPath(int pid)
        {
            var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        public static string KnownFolder(Guid id)
        {
            try
            {
                if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            catch { return null; }
        }

        public static readonly Guid FolderDownloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        public static readonly Guid FolderDesktop = new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        public static readonly Guid FolderDocuments = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7");

        public sealed class ModuleEntry
        {
            public long Base;
            public long Size;
            public string Path;
            public string Name => System.IO.Path.GetFileName(Path ?? "");
            public bool Contains(long addr) => addr >= Base && addr < Base + Size;
        }

        public static List<ModuleEntry> EnumModules(IntPtr h)
        {
            var list = new List<ModuleEntry>();
            var mods = new IntPtr[2048];
            if (!EnumProcessModulesEx(h, mods, mods.Length * IntPtr.Size, out int needed, 3)) return list;
            int count = Math.Min(needed / IntPtr.Size, mods.Length);
            var sb = new StringBuilder(1024);
            for (int i = 0; i < count; i++)
            {
                sb.Length = 0;
                if (GetModuleFileNameEx(h, mods[i], sb, sb.Capacity) == 0) continue;
                GetModuleInformation(h, mods[i], out var info, Marshal.SizeOf(typeof(MODULEINFO)));
                list.Add(new ModuleEntry { Base = mods[i].ToInt64(), Size = info.SizeOfImage, Path = sb.ToString() });
            }
            return list;
        }

        public static byte[] Read(IntPtr h, long addr, int size)
        {
            var buf = new byte[size];
            if (!ReadProcessMemory(h, new IntPtr(addr), buf, new IntPtr(size), out var read)) return null;
            if (read.ToInt64() != size) Array.Resize(ref buf, (int)read.ToInt64());
            return buf;
        }
    }

    /// <summary>Path helpers: device paths → drive letters, driver path normalization, "user-writable" location checks.</summary>
    internal static class Paths
    {
        private static Dictionary<string, string> _devices;
        public static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        public static readonly string SystemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');

        private static Dictionary<string, string> Devices()
        {
            if (_devices != null) return _devices;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder(512);
            for (char c = 'A'; c <= 'Z'; c++)
            {
                sb.Length = 0;
                if (Win32.QueryDosDevice(c + ":", sb, sb.Capacity) > 0) map[sb.ToString()] = c + ":";
            }
            return _devices = map;
        }

        /// <summary>\Device\HarddiskVolume3\Windows\x.exe → C:\Windows\x.exe</summary>
        public static string FromDevice(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) return path;
            foreach (var kv in Devices())
                if (path.StartsWith(kv.Key + "\\", StringComparison.OrdinalIgnoreCase))
                    return kv.Value + path.Substring(kv.Key.Length);
            return path;
        }

        public static string NormalizeDriver(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return WinDir + p.Substring(11);
            if (p.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase)) return p.Substring(4);
            if (p.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase)) return SystemDrive + p;
            if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) return WinDir + "\\" + p;
            if (p.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) return FromDevice(p);
            return p;
        }

        public static string FileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return i >= 0 ? path.Substring(i + 1) : path;
        }

        public static bool IsUnderWindows(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith(WinDir + "\\", StringComparison.OrdinalIgnoreCase) &&
            path.IndexOf(@"\Temp\", StringComparison.OrdinalIgnoreCase) < 0;

        public static bool IsUnderProgramFiles(string path) =>
            !string.IsNullOrEmpty(path) &&
            (path.IndexOf(@":\Program Files\", StringComparison.OrdinalIgnoreCase) == 1 ||
             path.IndexOf(@":\Program Files (x86)\", StringComparison.OrdinalIgnoreCase) == 1 ||
             path.IndexOf(@":\ProgramData\Microsoft\Windows Defender\", StringComparison.OrdinalIgnoreCase) == 1);

        public static bool IsFiveM(string path) =>
            !string.IsNullOrEmpty(path) && path.IndexOf(@"\FiveM.app\", StringComparison.OrdinalIgnoreCase) >= 0 &&
            path.IndexOf(@"\FiveM.app\plugins\", StringComparison.OrdinalIgnoreCase) < 0;

        /// <summary>Returns a short label when the path is in a place where downloaded/dropped tools usually live.</summary>
        public static string RiskyLocation(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var p = path.ToLowerInvariant();
            if (p.Contains(@"\appdata\local\temp\") || p.Contains(@"\windows\temp\")) return "Temp";
            if (p.Contains(@"\downloads\")) return "Downloads";
            if (p.Contains(@"\desktop\")) return "Desktop";
            if (p.Contains(@"\users\public\")) return "Public";
            if (p.Contains(@"\$recycle.bin\")) return "Recycle Bin";
            return null;
        }

        public static bool Exists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path); } catch { return false; }
        }
    }
}
