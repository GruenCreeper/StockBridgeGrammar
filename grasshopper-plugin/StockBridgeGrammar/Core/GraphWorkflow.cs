using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    // Shared lifecycle for recognizer/checker/apply components. Geometry rules
    // may mutate their graph argument; capture Snapshot before calling one.
    public static class GraphWorkflow
    {
        public static BridgeGraph Snapshot(BridgeGraph graph)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            return JsonConvert.DeserializeObject<BridgeGraph>(JsonConvert.SerializeObject(graph));
        }

        public static List<string> InitializeLoads(BridgeGraph graph,
            IEnumerable<BridgeLoad> loads = null, double tolerance = 1e-4)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (!Finite(tolerance) || tolerance < 0)
                throw new ArgumentOutOfRangeException(nameof(tolerance));
            var diagnostics = new List<string>();
            if (loads != null) graph.Loads = loads.Select(CloneLoad).ToList();
            if (graph.Loads == null) graph.Loads = new List<BridgeLoad>();
            var nodes = graph.Nodes ?? new List<BridgeNode>();
            var usedIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < graph.Loads.Count; i++)
            {
                var load = graph.Loads[i];
                if (load == null)
                {
                    diagnostics.Add($"Load entry {i} is null; supply a location and external force vector.");
                    continue;
                }
                string seed = string.IsNullOrWhiteSpace(load.Id) ? "L" + i : load.Id.Trim();
                string id = seed;
                for (int suffix = 2; !usedIds.Add(id); suffix++) id = seed + "." + suffix;
                load.Id = id;
                var match = string.IsNullOrWhiteSpace(load.NodeId) ? null : nodes.FirstOrDefault(n => n.Id == load.NodeId);
                if (match != null)
                {
                    load.X = match.X; load.Y = match.Y; load.Z = match.Z;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(load.NodeId))
                        diagnostics.Add($"Load {load.Id}: node {load.NodeId} no longer exists; its world position and force are retained. Reconnect this load before analysis.");
                    load.NodeId = null;
                    if (Finite(load.X) && Finite(load.Y) && Finite(load.Z))
                    {
                        var matches = nodes.Where(n => DistanceSquared(n, load) <= tolerance * tolerance).ToList();
                        if (matches.Count == 1)
                        {
                            match = matches[0]; load.NodeId = match.Id;
                            load.X = match.X; load.Y = match.Y; load.Z = match.Z;
                        }
                        else diagnostics.Add(matches.Count == 0
                            ? $"Load {load.Id} is not attached to a graph node; its world position and force are retained."
                            : $"Load {load.Id} matches multiple nodes; specify its NodeId before analysis.");
                    }
                    else diagnostics.Add($"Load {load.Id} has non-finite coordinates; supply a valid load location.");
                }
                if (load.Fx.HasValue && !Finite(load.Fx.Value)) load.Fx = null;
                if (load.Fy.HasValue && !Finite(load.Fy.Value)) load.Fy = null;
                if (load.Fz.HasValue && !Finite(load.Fz.Value)) load.Fz = null;
                if (!KnownVector(load))
                    diagnostics.Add($"Load {load.Id} has an unknown or invalid external force vector; no zero force is assumed.");
            }
            graph.Loads = MergeCoincidentLoads(graph.Loads, tolerance, diagnostics);
            return diagnostics;
        }

        // Redistribute only when every source vector is known. totalSource lets
        // a rule add an unknown new point, then share the original total over
        // the enlarged set. A missing source is never treated as a zero load.
        public static bool RedistributeLoads(BridgeGraph graph, out string diagnostic,
            IEnumerable<BridgeLoad> totalSource = null)
        {
            return RedistributeLoads(graph, out diagnostic, totalSource, out _);
        }

        private static bool RedistributeLoads(BridgeGraph graph, out string diagnostic,
            IEnumerable<BridgeLoad> totalSource, out bool mixedDirections)
        {
            mixedDirections = false;
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            var notes = new List<string>();
            var destinations = MergeCoincidentLoads((graph.Loads ?? new List<BridgeLoad>()).Select(CloneLoad).ToList(), 1e-4, notes);
            var source = (totalSource ?? graph.Loads ?? new List<BridgeLoad>()).ToList();
            if (destinations.Count == 0 || destinations.Any(l => l == null))
            {
                diagnostic = "Average Load requires valid load points; no load vectors were changed.";
                return false;
            }
            if (HasMixedLoadDirections(source))
            {
                mixedDirections = true;
                diagnostic = "Average Load could not be calculated: the original nonzero external loads have mixed directions. " +
                    "Global vector averaging can cancel or rotate these loads, even when every original vector is known. " +
                    "The original force vectors were retained; no global redistribution was applied. " +
                    "Use Keep original, or supply a separate set of loads acting in the same direction for averaging. " +
                    "Check whether the supplied external forces include support reactions; no forces are automatically removed or reversed.";
                return false;
            }
            if (!TryTotal(source, out var tx, out var ty, out var tz))
            {
                string detail;
                if (source.Count == 0)
                    detail = "The input Graph contains 0 original load points. Connect VGS Extract Form Diagram.ExtForceLn to Recognize.LV, then pass that Graph into the iteration.";
                else
                {
                    var unknown = source.Where(l => !KnownVector(l)).ToList();
                    var labels = unknown.Take(6).Select(l => l == null ? "<null load>" :
                        (string.IsNullOrWhiteSpace(l.Id) ? "<unnamed load>" : l.Id) +
                        (string.IsNullOrWhiteSpace(l.NodeId) ? "" : " (node " + l.NodeId + ")"));
                    detail = unknown.Count > 0
                        ? $"The input Graph has {source.Count} original load points; {unknown.Count} have unknown force vectors: {string.Join(", ", labels)}{(unknown.Count > 6 ? ", ..." : "")}. Re-import complete original external loads through Recognize.LV."
                        : $"The sum of {source.Count} original force vectors exceeds the finite numeric range. Check the input magnitudes and units.";
                }
                diagnostic = "Average Load could not be calculated: the original total external load is missing or incomplete. " +
                    detail + " EdgeMag contains member axial forces only; unknown forces are not treated as zero.";
                return false;
            }
            double fx = tx / destinations.Count, fy = ty / destinations.Count, fz = tz / destinations.Count;
            // Check the proposed total before committing any vector changes.
            if (!SameTotal(tx, fx * destinations.Count) || !SameTotal(ty, fy * destinations.Count) ||
                !SameTotal(tz, fz * destinations.Count))
            {
                diagnostic = "Average Load failed its total-force conservation check; original vectors were retained.";
                return false;
            }
            foreach (var load in destinations) { load.Fx = fx; load.Fy = fy; load.Fz = fz; }
            if (!TryTotal(destinations, out var ax, out var ay, out var az) ||
                !SameTotal(tx, ax) || !SameTotal(ty, ay) || !SameTotal(tz, az))
            {
                diagnostic = "Average Load failed its total-force conservation check; original vectors were retained.";
                return false;
            }
            graph.Loads = destinations;
            diagnostic = string.Join(" ", notes.Concat(new[] { $"Average Load: original total external force shared equally over {destinations.Count} unique load points; vector sum preserved. This changes the load distribution and requires a new analysis." }));
            return true;
        }

        public static void InvalidateAnalysis(BridgeGraph graph)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            graph.AnalysisState = "stale";
            graph.AnalysisRevision = null;
            foreach (var member in graph.Members ?? new List<BridgeMember>())
            {
                member.Force = null;
                member.Utilization = null;
                member.Status = null;
                member.CheckStatus = null;
                member.StressRatio = null;
                member.BucklingRatio = null;
                member.CheckRevision = null;
            }
        }

        // Candidate scoring and the committed operation must use the same
        // node attachments, averaging checks, and mixed-direction behavior.
        internal static void PrepareRuleLoads(BridgeGraph before, GrammarRuleResult result,
            string ruleId, bool averageLoad, bool geometryChanged)
        {
            var graph = result.Graph;
            // Rules own geometry; workflow owns external loads and accumulated history.
            graph.Loads = (before.Loads ?? new List<BridgeLoad>()).Select(CloneLoad).ToList();
            // A mixed-direction refusal must preserve the original entries as
            // well as their vectors, including separate coincident applications.
            if (averageLoad && !HasMixedLoadDirections(graph.Loads))
                graph.Loads = MergeCoincidentLoads(graph.Loads, 1e-4, result.Warnings);
            string autoAddedLoadId = null;
            if (geometryChanged)
            {
                foreach (var load in graph.Loads.Where(l => l != null))
                {
                    if (string.IsNullOrWhiteSpace(load.NodeId)) continue;
                    var node = graph.Nodes.FirstOrDefault(n => n.Id == load.NodeId);
                    if (node == null)
                    {
                        result.Warnings.Add($"Load {load.Id}: its node {load.NodeId} was removed. The load remains at its previous world position with its force retained; reconnect it before analysis.");
                        load.NodeId = null;
                    }
                    else { load.X = node.X; load.Y = node.Y; load.Z = node.Z; }
                }
                if (averageLoad && (ruleId == "addNodeToStock" || ruleId == "splitEdgeToPoint") &&
                    result.Step?.AddedNodeIds?.Count > 0)
                {
                    // Addnode and Splitedge put the main new node first; later
                    // IDs can be support anchors and must not become load points.
                    string addedId = result.Step.AddedNodeIds[0];
                    var node = graph.Nodes.FirstOrDefault(n => n.Id == addedId);
                    if (node != null && node.IsSupport != true && !before.Nodes.Any(n => n.Id == addedId) &&
                        !graph.Loads.Any(l => l != null && l.NodeId == addedId))
                    {
                        var used = new HashSet<string>(graph.Loads.Where(l => l != null).Select(l => l.Id));
                        string id = "L:" + addedId;
                        for (int i = 2; used.Contains(id); i++) id = "L:" + addedId + "." + i;
                        graph.Loads.Add(new BridgeLoad { Id = id, NodeId = node.Id, X = node.X, Y = node.Y, Z = node.Z });
                        autoAddedLoadId = id;
                    }
                }
            }
            if (averageLoad && graph.Loads.Count > 0)
            {
                RedistributeLoads(graph, out var loadDiagnostic, before.Loads ?? new List<BridgeLoad>(), out var mixedDirections);
                if (mixedDirections && autoAddedLoadId != null)
                {
                    graph.Loads.RemoveAll(load => load != null && load.Id == autoAddedLoadId);
                    loadDiagnostic += " Original load points were retained; the main new node remains unloaded.";
                }
                result.Warnings.Add(loadDiagnostic);
            }
        }

        public static bool ApplySuccessfulRule(BridgeGraph before, GrammarRuleResult result,
            string ruleId, string targetId, string effectiveParamsJson, bool averageLoad)
        {
            if (before == null) throw new ArgumentNullException(nameof(before));
            if (result?.Graph == null) return false;
            if (ReferenceEquals(before, result.Graph))
                throw new ArgumentException("Capture GraphWorkflow.Snapshot before applying a mutating grammar rule.", nameof(before));
            if (result.Warnings == null) result.Warnings = new List<string>();
            ruleId = CanonicalWorkflowId(ruleId);
            var graph = result.Graph;
            bool geometryChanged = !SameGeometry(before, graph);
            bool allocationsChanged = !SameAllocations(before, graph);
            PrepareRuleLoads(before, result, ruleId, averageLoad, geometryChanged);
            bool loadsChanged = !SameLoads(before.Loads, graph.Loads);
            graph.Revision = before.Revision;
            graph.AnalysisState = before.AnalysisState;
            graph.AnalysisRevision = before.AnalysisRevision;
            graph.History = (before.History ?? new List<GrammarRuleHistoryStep>()).Select(CloneStep).ToList();
            if (!geometryChanged && !loadsChanged && !allocationsChanged) return false;

            graph.Revision = checked(before.Revision + 1);
            InvalidateAnalysis(graph);
            var step = result.Step ?? new GrammarRuleHistoryStep { RuleId = ruleId, RuleName = ruleId, TargetId = targetId };
            step.RuleId = CanonicalWorkflowId(string.IsNullOrWhiteSpace(step.RuleId) ? ruleId : step.RuleId);
            if (step.RuleId == "addNodeToStock") step.RuleName = "Addnode";
            else if (step.RuleId == "splitEdgeToPoint") step.RuleName = "Splitedge";
            step.Index = graph.History.Count == 0 ? 1 : graph.History.Max(s => s?.Index ?? 0) + 1;
            step.Revision = graph.Revision;
            step.ParamsJson = effectiveParamsJson;
            step.RemovedNodeIds = before.Nodes.Select(n => n.Id).Except(graph.Nodes.Select(n => n.Id), StringComparer.Ordinal).ToList();
            result.Step = step;
            graph.History.Add(CloneStep(step));
            return true;
        }

        // This lifecycle helper also runs independently of the geometry engine.
        // Keep its two public aliases readable without a GrammarRules dependency.
        private static string CanonicalWorkflowId(string ruleId)
        {
            string id = (ruleId ?? "").Trim();
            if (string.Equals(id, "Addnode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, "addNodeToStock", StringComparison.OrdinalIgnoreCase)) return "addNodeToStock";
            if (string.Equals(id, "Splitedge", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, "splitEdgeToPoint", StringComparison.OrdinalIgnoreCase)) return "splitEdgeToPoint";
            return id;
        }

        private static bool SameAllocations(BridgeGraph a, BridgeGraph b)
        {
            if (a.Members == null || b.Members == null || a.Members.Count != b.Members.Count) return false;
            var first = a.Members.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
            var second = b.Members.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
            for (int i = 0; i < first.Count; i++)
                if (first[i].Id != second[i].Id || first[i].AssignedStockId != second[i].AssignedStockId ||
                    first[i].AssignedStockPieceId != second[i].AssignedStockPieceId ||
                    (first[i].AssignedStockStart ?? 0) != (second[i].AssignedStockStart ?? 0) || first[i].Waste != second[i].Waste) return false;
            return true;
        }

        private static bool SameGeometry(BridgeGraph a, BridgeGraph b)
        {
            if (a.Nodes == null || b.Nodes == null || a.Members == null || b.Members == null ||
                a.Nodes.Count != b.Nodes.Count || a.Members.Count != b.Members.Count) return false;
            var an = a.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            var bn = b.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            for (int i = 0; i < an.Count; i++)
                if (an[i].Id != bn[i].Id || an[i].X != bn[i].X || an[i].Y != bn[i].Y || an[i].Z != bn[i].Z ||
                    (an[i].IsSupport == true) != (bn[i].IsSupport == true) ||
                    an[i].Restraints != bn[i].Restraints) return false;
            var am = a.Members.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
            var bm = b.Members.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
            for (int i = 0; i < am.Count; i++)
                if (am[i].Id != bm[i].Id || am[i].From != bm[i].From || am[i].To != bm[i].To || am[i].Length != bm[i].Length) return false;
            return true;
        }

        private static bool SameLoads(List<BridgeLoad> a, List<BridgeLoad> b) =>
            JsonConvert.SerializeObject(a ?? new List<BridgeLoad>()) == JsonConvert.SerializeObject(b ?? new List<BridgeLoad>());

        private static BridgeLoad CloneLoad(BridgeLoad load) => load == null ? null : new BridgeLoad
        {
            Id = load.Id, NodeId = load.NodeId, X = load.X, Y = load.Y, Z = load.Z,
            Fx = load.Fx, Fy = load.Fy, Fz = load.Fz
        };

        private static List<BridgeLoad> MergeCoincidentLoads(List<BridgeLoad> loads, double tolerance, List<string> diagnostics)
        {
            var unique = new List<BridgeLoad>();
            foreach (var load in loads)
            {
                if (load == null) { unique.Add(null); continue; }
                var existing = unique.FirstOrDefault(l => l != null &&
                    ((!string.IsNullOrWhiteSpace(l.NodeId) && l.NodeId == load.NodeId) ||
                    (Finite(l.X) && Finite(l.Y) && Finite(l.Z) && Finite(load.X) && Finite(load.Y) && Finite(load.Z) &&
                    Squared(l.X - load.X) + Squared(l.Y - load.Y) + Squared(l.Z - load.Z) <= tolerance * tolerance)));
                if (existing == null) { unique.Add(load); continue; }
                if (KnownVector(existing) && KnownVector(load) &&
                    Finite(existing.Fx.Value + load.Fx.Value) && Finite(existing.Fy.Value + load.Fy.Value) && Finite(existing.Fz.Value + load.Fz.Value))
                {
                    existing.Fx += load.Fx; existing.Fy += load.Fy; existing.Fz += load.Fz;
                    diagnostics.Add($"Coincident load points {existing.Id} and {load.Id} were merged; their external force vectors were added.");
                }
                else
                {
                    existing.Fx = existing.Fy = existing.Fz = null;
                    diagnostics.Add($"Coincident load points {existing.Id} and {load.Id} were merged, but their combined force is unknown because an input vector is incomplete or invalid.");
                }
                if (string.IsNullOrWhiteSpace(existing.NodeId)) existing.NodeId = load.NodeId;
                else if (!string.IsNullOrWhiteSpace(load.NodeId) && existing.NodeId != load.NodeId)
                {
                    existing.NodeId = null;
                    diagnostics.Add($"Merged load {existing.Id} coincides with distinct nodes; specify its attachment before analysis.");
                }
            }
            return unique;
        }

        private static GrammarRuleHistoryStep CloneStep(GrammarRuleHistoryStep step) => step == null ? null :
            JsonConvert.DeserializeObject<GrammarRuleHistoryStep>(JsonConvert.SerializeObject(step));

        private static bool TryTotal(List<BridgeLoad> loads, out double x, out double y, out double z)
        {
            x = y = z = 0;
            if (loads.Count == 0 || loads.Any(l => !KnownVector(l))) return false;
            // Compensated sums preserve small contributions beside large ones.
            double cx = 0, cy = 0, cz = 0;
            foreach (var load in loads)
            {
                Add(load.Fx.Value, ref x, ref cx); Add(load.Fy.Value, ref y, ref cy); Add(load.Fz.Value, ref z, ref cz);
            }
            return Finite(x) && Finite(y) && Finite(z);
        }

        private static void Add(double value, ref double total, ref double correction)
        {
            double adjusted = value - correction;
            double next = total + adjusted;
            correction = (next - total) - adjusted;
            total = next;
        }

        // Averaging a resultant across every point is meaningful here only for
        // a single force direction. Normalize with scaled components so finite
        // forces near double.MaxValue or double.Epsilon are not misclassified.
        private static bool HasMixedLoadDirections(IList<BridgeLoad> loads)
        {
            if (loads == null || loads.Any(load => !KnownVector(load))) return false;
            bool hasDirection = false;
            double rx = 0, ry = 0, rz = 0;
            const double directionTolerance = 1e-8;
            foreach (var load in loads)
            {
                double scale = Math.Max(Math.Abs(load.Fx.Value), Math.Max(Math.Abs(load.Fy.Value), Math.Abs(load.Fz.Value)));
                if (scale == 0) continue; // A known zero force has no direction.
                double x = load.Fx.Value / scale, y = load.Fy.Value / scale, z = load.Fz.Value / scale;
                double length = Math.Sqrt(x * x + y * y + z * z);
                x /= length; y /= length; z /= length;
                if (!hasDirection)
                {
                    rx = x; ry = y; rz = z; hasDirection = true;
                    continue;
                }
                double dx = x - rx, dy = y - ry, dz = z - rz;
                if (dx * dx + dy * dy + dz * dz > directionTolerance * directionTolerance)
                    return true;
            }
            return false;
        }

        private static bool KnownVector(BridgeLoad load) => load != null && load.HasVector &&
            Finite(load.Fx.Value) && Finite(load.Fy.Value) && Finite(load.Fz.Value);
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static double Squared(double value) => value * value;
        private static bool SameTotal(double expected, double actual) => Finite(actual) &&
            Math.Abs(expected - actual) <= 1e-9 * Math.Max(1, Math.Abs(expected));
        private static double DistanceSquared(BridgeNode node, BridgeLoad load) =>
            (node.X - load.X) * (node.X - load.X) + (node.Y - load.Y) * (node.Y - load.Y) + (node.Z - load.Z) * (node.Z - load.Z);
    }
}
