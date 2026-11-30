using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NoxScanner.Scan.Modules;

namespace NoxScanner.Scan
{
    internal sealed class Scanner
    {
        public const string Version = "1.0.0";

        /// <summary>Runs every module in order and returns the report as plain dictionaries/lists ready for JSON.</summary>
        public Dictionary<string, object> Run(SignatureSet sigs, IProgress<Tuple<double, string>> progress, CancellationToken cancel)
        {
            var modules = new List<ScanModule>
            {
                new SystemModule(),
                new ProcessScanModule(),
                new MemoryModule(),
                new FileModule(),
                new RegistryModule(),
                new ForensicModule(),
                new ApiModule(),
                new ExtendedModule(),
            };

            var ctx = new ScanContext(sigs, cancel);
            var started = DateTime.UtcNow;
            var total = modules.Sum(m => m.Weight);
            double done = 0;
            var moduleRows = new List<Dictionary<string, object>>();

            foreach (var m in modules)
            {
                cancel.ThrowIfCancellationRequested();
                var baseDone = done;
                var module = m;
                ctx.Progress = f => progress.Report(Tuple.Create((baseDone + module.Weight * Math.Max(0, Math.Min(1, f))) / total, module.StatusText));
                ctx.Progress(0);

                var sw = Stopwatch.StartNew();
                string status = "ok";
                try { m.Run(ctx); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    status = "error";
                    m.Note = ex.GetType().Name + ": " + ex.Message;
                }
                sw.Stop();

                var row = new Dictionary<string, object>
                {
                    ["id"] = m.Id, ["name"] = m.Name, ["status"] = status,
                    ["durationMs"] = sw.ElapsedMilliseconds, ["items"] = m.Items
                };
                if (m.Note != null) row["note"] = m.Note;
                moduleRows.Add(row);
                done += m.Weight;
                ctx.Progress(1);
            }

            var finished = DateTime.UtcNow;
            ctx.System["scannerVersion"] = Version;
            var findings = ctx.Findings;
            var high = findings.Count(f => string.Equals(f["severity"]?.ToString(), "high", StringComparison.OrdinalIgnoreCase));
            var medium = findings.Count(f => string.Equals(f["severity"]?.ToString(), "medium", StringComparison.OrdinalIgnoreCase));
            var low = findings.Count(f => string.Equals(f["severity"]?.ToString(), "low", StringComparison.OrdinalIgnoreCase));
            var risk = Math.Min(100, high * 45 + medium * 18 + low * 4);
            var automatic = high > 0 ? "detected" : medium > 0 ? "suspicious" : "clean";
            return new Dictionary<string, object>
            {
                ["version"] = Version,
                ["startedAt"] = Json.Iso(started),
                ["finishedAt"] = Json.Iso(finished),
                ["durationMs"] = (long)(finished - started).TotalMilliseconds,
                ["system"] = ctx.System,
                ["modules"] = moduleRows,
                ["findings"] = findings,
                ["automaticDecision"] = automatic,
                ["riskScore"] = risk,
                ["artifacts"] = ctx.Artifacts,
            };
        }
    }
}
