using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using NoveraScanner.Native;

namespace NoveraScanner.Scan
{
    internal sealed class Signature
    {
        public string Type, Value, Label, Severity;
        public string Lower;
        public string Display => string.IsNullOrWhiteSpace(Label) ? Value : Label;
        public string Tag => Type + ":" + Value;
    }

    internal sealed class SignatureSet
    {
        public readonly List<Signature> Keywords = new List<Signature>();
        public readonly Dictionary<string, Signature> FileNames = new Dictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Signature> Sha256 = new Dictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Signature> Sha1 = new Dictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Signature> MemStrings = new List<Signature>();

        public static SignatureSet From(IEnumerable<Dictionary<string, object>> rows)
        {
            var set = new SignatureSet();
            foreach (var r in rows)
            {
                var s = new Signature
                {
                    Type = r.Str("type"), Value = r.Str("value") ?? "", Label = r.Str("label"),
                    Severity = NormalizeSeverity(r.Str("severity"))
                };
                s.Lower = s.Value.ToLowerInvariant();
                if (s.Lower.Length < 3) continue;
                switch (s.Type)
                {
                    case "keyword": set.Keywords.Add(s); break;
                    case "filename": set.FileNames[s.Lower] = s; break;
                    case "sha256": set.Sha256[s.Lower] = s; break;
                    case "sha1": set.Sha1[s.Lower] = s; break;
                    case "memstring": set.MemStrings.Add(s); break;
                }
            }
            return set;
        }

        private static string NormalizeSeverity(string s) => s == "high" || s == "medium" || s == "low" || s == "info" ? s : "medium";

        public IEnumerable<Signature> MatchText(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            var lower = text.ToLowerInvariant();
            foreach (var k in Keywords)
                if (lower.Contains(k.Lower)) yield return k;
            if (FileNames.TryGetValue(Paths.FileName(lower).Trim(), out var f)) yield return f;
        }
    }

    /// <summary>Shared state for one scan: findings, artifacts, signature matching and hashing helpers.</summary>
    internal sealed class ScanContext
    {
        public readonly SignatureSet Sigs;
        public readonly CancellationToken Cancel;
        public readonly Dictionary<string, object> System = new Dictionary<string, object>();
        public readonly Dictionary<string, List<Dictionary<string, object>>> Artifacts = new Dictionary<string, List<Dictionary<string, object>>>();
        public readonly HashSet<string> Candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Elevated;
        public Action<double> Progress = _ => { };

        private readonly List<Dictionary<string, object>> _findings = new List<Dictionary<string, object>>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _hashes = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private long _hashedBytes;
        private int _hashedFiles;

        public const long MaxHashBytesTotal = 1536L * 1024 * 1024;
        public const long MaxHashFileSize = 48L * 1024 * 1024;
        public const int MaxHashFiles = 4000;

        public ScanContext(SignatureSet sigs, CancellationToken cancel)
        {
            Sigs = sigs;
            Cancel = cancel;
        }

        public List<Dictionary<string, object>> Findings { get { lock (_findings) return _findings.ToList(); } }

        public void Add(string module, string severity, string title, string detail = null, string path = null, string time = null, string signature = null)
        {
            var key = module + "|" + title + "|" + (path ?? detail ?? "");
            lock (_findings)
            {
                if (!_seen.Add(key) || _findings.Count >= 3000) return;
                var f = new Dictionary<string, object> { ["module"] = module, ["severity"] = severity, ["title"] = title };
                if (detail != null) f["detail"] = detail;
                if (path != null) f["path"] = path;
                if (time != null) f["time"] = time;
                if (signature != null) f["signature"] = signature;
                _findings.Add(f);
            }
        }

        public List<Dictionary<string, object>> Artifact(string key)
        {
            lock (Artifacts)
            {
                if (!Artifacts.TryGetValue(key, out var list)) Artifacts[key] = list = new List<Dictionary<string, object>>();
                return list;
            }
        }

        public void AddRow(string key, Dictionary<string, object> row, int cap = 2000)
        {
            var list = Artifact(key);
            lock (list) if (list.Count < cap) list.Add(row);
        }

        public void AddCandidate(string path)
        {
            if (string.IsNullOrEmpty(path) || Paths.IsUnderWindows(path)) return;
            lock (Candidates) if (Candidates.Count < 800) Candidates.Add(path);
        }

        /// <summary>Keyword / filename signature check on any text (path, name, title). Returns true on a hit.</summary>
        public bool CheckText(string module, string text, string where, string path = null, string time = null)
        {
            bool hit = false;
            foreach (var s in Sigs.MatchText(text))
            {
                hit = true;
                Add(module, s.Severity, s.Display, where + " içinde imza eşleşmesi: \"" + s.Value + "\"", path ?? text, time, s.Tag);
            }
            return hit;
        }

        /// <summary>SHA-256 a file (with global caps) and compare against hash signatures.</summary>
        public string CheckHash(string module, string path, string where)
        {
            var h = Sha256(path);
            if (h != null && Sigs.Sha256.TryGetValue(h, out var s))
                Add(module, s.Severity, s.Display, where + ": dosya özeti bilinen imzayla eşleşti (SHA-256).", path, null, s.Tag);
            return h;
        }

        public string Sha256(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_hashes.TryGetValue(path, out var cached)) return cached;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length == 0 || fi.Length > MaxHashFileSize) return null;
                if (Interlocked.Add(ref _hashedBytes, fi.Length) > MaxHashBytesTotal || Interlocked.Increment(ref _hashedFiles) > MaxHashFiles) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                using (var sha = SHA256.Create())
                {
                    var hex = string.Concat(sha.ComputeHash(fs).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
                    _hashes[path] = hex;
                    return hex;
                }
            }
            catch { return null; }
        }
    }

    internal abstract class ScanModule
    {
        public abstract string Id { get; }
        /// <summary>Turkish name shown to the admin.</summary>
        public abstract string Name { get; }
        /// <summary>English status line shown to the player while this module runs.</summary>
        public abstract string StatusText { get; }
        public abstract double Weight { get; }
        public int Items;
        public string Note;
        public abstract void Run(ScanContext ctx);
    }
}
