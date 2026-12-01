using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NoveraScanner.Native
{
    /// <summary>Minimal PE reader: section names and imported functions, enough for static API analysis.</summary>
    internal sealed class PeInfo
    {
        public bool Is64;
        public bool IsDll;
        public readonly List<string> Sections = new List<string>();
        public readonly HashSet<string> Imports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Dlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static PeInfo FromFile(string path, int maxBytes = 48 * 1024 * 1024)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 512 || fi.Length > maxBytes) return null;
                byte[] b;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    b = new byte[fs.Length];
                    int off = 0;
                    while (off < b.Length) { int n = fs.Read(b, off, b.Length - off); if (n <= 0) break; off += n; }
                }
                return Parse(b);
            }
            catch { return null; }
        }

        public static PeInfo Parse(byte[] b)
        {
            if (b.Length < 0x40 || b[0] != 'M' || b[1] != 'Z') return null;
            int e = BitConverter.ToInt32(b, 0x3C);
            if (e <= 0 || e + 24 > b.Length || BitConverter.ToUInt32(b, e) != 0x4550) return null;

            var pe = new PeInfo();
            int fh = e + 4;
            ushort nsec = BitConverter.ToUInt16(b, fh + 2);
            ushort optSize = BitConverter.ToUInt16(b, fh + 16);
            ushort chars = BitConverter.ToUInt16(b, fh + 18);
            pe.IsDll = (chars & 0x2000) != 0;
            int opt = fh + 20;
            if (opt + 2 > b.Length) return pe;
            pe.Is64 = BitConverter.ToUInt16(b, opt) == 0x20B;
            int dd = opt + (pe.Is64 ? 112 : 96);
            int secOff = opt + optSize;

            var secs = new List<(uint va, uint vs, uint raw, uint ptr)>();
            try
            {
                for (int i = 0; i < nsec && i < 96; i++)
                {
                    int s = secOff + i * 40;
                    if (s + 40 > b.Length) break;
                    pe.Sections.Add(Encoding.ASCII.GetString(b, s, 8).TrimEnd('\0'));
                    secs.Add((BitConverter.ToUInt32(b, s + 12), BitConverter.ToUInt32(b, s + 8), BitConverter.ToUInt32(b, s + 16), BitConverter.ToUInt32(b, s + 20)));
                }

                long Off(uint rva)
                {
                    foreach (var s in secs)
                        if (rva >= s.va && rva < s.va + Math.Max(s.vs, s.raw)) return rva - s.va + s.ptr;
                    return -1;
                }

                if (dd + 16 > b.Length) return pe;
                uint impRva = BitConverter.ToUInt32(b, dd + 8);
                if (impRva == 0) return pe;
                long d = Off(impRva);
                for (int n = 0; d >= 0 && d + 20 <= b.Length && n < 512; n++, d += 20)
                {
                    uint oft = BitConverter.ToUInt32(b, (int)d);
                    uint nameRva = BitConverter.ToUInt32(b, (int)d + 12);
                    uint ft = BitConverter.ToUInt32(b, (int)d + 16);
                    if (oft == 0 && nameRva == 0 && ft == 0) break;
                    var dll = Ascii(b, Off(nameRva));
                    if (!string.IsNullOrEmpty(dll)) pe.Dlls.Add(dll);
                    long t = Off(oft != 0 ? oft : ft);
                    int step = pe.Is64 ? 8 : 4;
                    for (int k = 0; t >= 0 && t + step <= b.Length && k < 4096; k++, t += step)
                    {
                        ulong v = pe.Is64 ? BitConverter.ToUInt64(b, (int)t) : BitConverter.ToUInt32(b, (int)t);
                        if (v == 0) break;
                        bool ordinal = pe.Is64 ? (v & 0x8000000000000000UL) != 0 : (v & 0x80000000UL) != 0;
                        if (ordinal) continue;
                        long hn = Off((uint)(v & 0x7FFFFFFF));
                        var fn = hn >= 0 ? Ascii(b, hn + 2) : null;
                        if (!string.IsNullOrEmpty(fn)) pe.Imports.Add(fn);
                    }
                }
            }
            catch { /* partial info is fine */ }
            return pe;
        }

        private static string Ascii(byte[] b, long off)
        {
            if (off < 0 || off >= b.Length) return null;
            int end = (int)off;
            while (end < b.Length && b[end] != 0 && end - off < 256) end++;
            return Encoding.ASCII.GetString(b, (int)off, end - (int)off);
        }
    }
}
