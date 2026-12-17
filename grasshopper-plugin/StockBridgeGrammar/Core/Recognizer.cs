using System;
using System.Collections.Generic;
using System.Linq;
using Rhino.Geometry;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    // Converts each curve to one graph member and merges endpoints by tolerance.
    // Preserves 3-D coordinates without inferring member roles or bays.
    // Supports are marked only from explicitly supplied support points.
    public static class Recognizer
    {
        public class Options
        {
            public double Tolerance         = 0.01;
            public Vector3d SpanDirection   = new Vector3d(1, 0, 0); // retained for downstream rules that may want a hint
            public IEnumerable<Point3d> SupportPoints;
            public IEnumerable<string> SupportRestraints;
        }

        // Curve access is confined to the adapter below. The recognizer and
        // analysis mapping operate on these managed endpoint/length records.
        public readonly struct EdgeData
        {
            public EdgeData(Point3d start, Point3d end, double length)
            { Start = start; End = end; Length = length; }
            public Point3d Start { get; }
            public Point3d End { get; }
            public double Length { get; }
        }

        public static BridgeGraph Recognize(IEnumerable<Curve> curves, Options opts)
            => RecognizeEdges((curves ?? Enumerable.Empty<Curve>()).Select(ReadEdge).ToList(), opts);

        private static BridgeGraph RecognizeEdges(IList<EdgeData> edges, Options opts)
        {
            opts = opts ?? new Options();
            var report   = new List<string>();
            var warnings = new List<string>();

            // 1. Collect curve endpoints.
            var segments = new List<EdgeData>();
            // Each curve = ONE member, regardless of how many internal vertices
            // it has. A polyline's interior vertices are just its drawn shape,
            // NOT structural nodes — only its two endpoints become graph nodes.
            foreach (var edge in edges)
            {
                if (!edge.Start.IsValid || !edge.End.IsValid)
                {
                    warnings.Add("skipped a curve with no endpoints");
                    continue;
                }
                segments.Add(edge);
            }
            if (segments.Count == 0)
            {
                warnings.Add("no usable curves provided");
                return new BridgeGraph { Warnings = warnings, Report = report };
            }

            // 2. Merge endpoints by tolerance.
            var raw = new List<Point3d>(segments.Count * 2);
            foreach (var s in segments) { raw.Add(s.Start); raw.Add(s.End); }
            var merged = MergeNearbyPoints(raw, opts.Tolerance, out var idxFor);
            report.Add($"merged {raw.Count} endpoints to {merged.Count} nodes (tol={opts.Tolerance})");

            // 3. Build nodes.
            var nodes = new List<BridgeNode>(merged.Count);
            for (int i = 0; i < merged.Count; i++)
            {
                nodes.Add(new BridgeNode
                {
                    Id = $"N{i}",
                    X  = Math.Round(merged[i].X, 4),
                    Y  = Math.Round(merged[i].Y, 4),
                    Z  = Math.Round(merged[i].Z, 4),
                });
            }

            // 4. Build members (no Role).
            var members = new List<BridgeMember>(segments.Count);
            for (int k = 0; k < segments.Count; k++)
            {
                int aIdx = idxFor[2 * k];
                int bIdx = idxFor[2 * k + 1];
                if (aIdx == bIdx)
                {
                    warnings.Add("skipped zero-length member after merge");
                    continue;
                }
                var a = merged[aIdx];
                var b = merged[bIdx];
                // Length = the curve's TRUE length (handles bent polylines so
                // stock matching uses the real material length), falling back
                // to the straight endpoint distance if the curve is unavailable.
                double len = segments[k].Length;
                if (double.IsNaN(len) || double.IsInfinity(len) || len <= 0) len = a.DistanceTo(b);
                var mergedA = nodes[aIdx];
                var mergedB = nodes[bIdx];
                double mergedChord = new Point3d(mergedA.X, mergedA.Y, mergedA.Z)
                    .DistanceTo(new Point3d(mergedB.X, mergedB.Y, mergedB.Z));
                if (mergedChord > len + 1e-8)
                    report.Add($"member M{k}: material demand increased from {len:G8} to {mergedChord:G8} to span merged endpoints");
                // Snapping can lengthen a member. Preserve a bent curve's true
                // length, but never demand less material than the graph spans.
                len = Math.Max(len, mergedChord);
                members.Add(new BridgeMember
                {
                    Id     = $"M{k}",
                    From   = $"N{aIdx}",
                    To     = $"N{bIdx}",
                    Length = Math.Round(len, 4),
                });
            }
            report.Add($"built {members.Count} members");

            // 5. Supports: only what the caller provided. No auto inference.
            ApplyUserSupports(nodes, opts, report, warnings);

            return new BridgeGraph
            {
                Source   = "rhinoRecognized",
                Nodes    = nodes,
                Members  = members,
                Report   = report,
                Warnings = warnings,
            };
        }

        // Import one ordered set of analysed edges. Re-analysis updates a copy
        // of the previous graph rather than rebuilding node/member identities.
        public static BridgeGraph ImportAnalysis(IList<Curve> curves, Options opts,
            IList<string> edgeIds, IList<double> forces, BridgeGraph existing = null,
            IList<Point3d> loadPoints = null, IList<Vector3d> loadVectors = null)
            => ImportAnalysisEdges(curves?.Select(ReadEdge).ToList(), opts, edgeIds, forces, existing, loadPoints, loadVectors);

        public static BridgeGraph ImportAnalysisEdges(IList<EdgeData> edges, Options opts,
            IList<string> edgeIds, IList<double> forces, BridgeGraph existing = null,
            IList<Point3d> loadPoints = null, IList<Vector3d> loadVectors = null)
        {
            opts = opts ?? new Options();
            if (double.IsNaN(opts.Tolerance) || double.IsInfinity(opts.Tolerance) || opts.Tolerance <= 0)
                throw new ArgumentException("Tolerance must be finite and greater than zero.");
            if (edges == null || edges.Count == 0)
                throw new ArgumentException("Supply at least one EdgeLn.");
            if ((loadPoints != null && loadPoints.Any(pt => !pt.IsValid)) ||
                (loadVectors != null && (loadVectors.Any(v => !v.IsValid) ||
                    (loadVectors.Count > 0 && (loadPoints == null || loadVectors.Count != loadPoints.Count)))))
                throw new ArgumentException("Load Points must be valid; Load Vectors, when supplied, must contain one valid vector per point.");
            bool hasIds = edgeIds != null && edgeIds.Count > 0;
            bool hasForces = forces != null && forces.Count > 0;
            if (hasIds && (edgeIds.Count != edges.Count || edgeIds.Any(string.IsNullOrWhiteSpace) ||
                edgeIds.Distinct(StringComparer.Ordinal).Count() != edgeIds.Count))
                throw new ArgumentException("EdgeID must contain one unique, non-empty ID per EdgeLn, in the same order.");
            if (hasForces && (forces.Count != edges.Count || forces.Any(f => double.IsNaN(f) || double.IsInfinity(f))))
                throw new ArgumentException("EdgeMag must contain one finite signed axial force per EdgeLn, in the same order. Missing forces are not zero.");
            if ((hasIds || hasForces || existing != null) && edges.Any(e =>
                !e.Start.IsValid || !e.End.IsValid || e.Start.DistanceTo(e.End) <= opts.Tolerance ||
                double.IsNaN(e.Length) || double.IsInfinity(e.Length) || e.Length <= 0))
                throw new ArgumentException("Analysed edges must have distinct valid endpoints; skipped edges would misalign IDs and forces.");

            BridgeGraph graph;
            List<BridgeMember> ordered;
            if (existing == null)
            {
                graph = RecognizeEdges(edges, opts);
                if ((hasIds || hasForces) && graph.Members.Count != edges.Count)
                    throw new ArgumentException("Recognition removed an edge after node merging. Reduce Tolerance before importing aligned IDs/forces.");
                ordered = graph.Members;
                if (hasIds)
                    for (int i = 0; i < ordered.Count; i++) ordered[i].Id = edgeIds[i];
            }
            else
            {
                graph = JsonIO.DeserializeGraph(JsonIO.Serialize(existing));
                if (graph.Nodes == null || graph.Members == null || graph.Members.Count != edges.Count ||
                    graph.Nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id)) ||
                    graph.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != graph.Nodes.Count ||
                    graph.Members.Any(m => m == null || string.IsNullOrWhiteSpace(m.Id)) ||
                    graph.Members.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != graph.Members.Count)
                    throw new ArgumentException("Existing Graph must have unique node/member IDs and exactly one member per EdgeLn.");
                var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
                var used = new HashSet<string>(StringComparer.Ordinal);
                ordered = new List<BridgeMember>();
                for (int i = 0; i < edges.Count; i++)
                {
                    var a = edges[i].Start;
                    var b = edges[i].End;
                    bool SameGeometry(BridgeMember m)
                    {
                        if (!nodes.TryGetValue(m.From, out var from) || !nodes.TryGetValue(m.To, out var to)) return false;
                        var x = new Point3d(from.X, from.Y, from.Z);
                        var y = new Point3d(to.X, to.Y, to.Z);
                        return ((a.DistanceTo(x) <= opts.Tolerance && b.DistanceTo(y) <= opts.Tolerance) ||
                                (a.DistanceTo(y) <= opts.Tolerance && b.DistanceTo(x) <= opts.Tolerance)) &&
                               Math.Abs(edges[i].Length - m.Length) <= opts.Tolerance;
                    }
                    var matches = graph.Members.Where(m => (!hasIds || m.Id == edgeIds[i]) && SameGeometry(m)).ToList();
                    if (matches.Count != 1 || !used.Add(matches[0].Id))
                        throw new ArgumentException($"EdgeLn {i + 1} does not uniquely match Existing Graph geometry and IDs. Keep the latest graph and its complete edge set together.");
                    ordered.Add(matches[0]);
                }
                if (graph.Report == null) graph.Report = new List<string>();
                graph.Report.Add($"updated analysis on {ordered.Count} existing members; IDs, stock allocations and history preserved");
                if ((opts.SupportPoints != null && opts.SupportPoints.Any()) || opts.SupportRestraints != null)
                {
                    var oldSupports = graph.Nodes.Where(n => n.IsSupport == true)
                        .ToDictionary(n => n.Id, n => n.Restraints, StringComparer.Ordinal);
                    foreach (var node in graph.Nodes) { node.IsSupport = null; node.Restraints = null; }
                    if (graph.Warnings == null) graph.Warnings = new List<string>();
                    ApplyUserSupports(graph.Nodes, opts, graph.Report, graph.Warnings, oldSupports);
                    var currentSupports = graph.Nodes.Where(n => n.IsSupport == true).ToList();
                    if (oldSupports.Count != currentSupports.Count ||
                        currentSupports.Any(n => !oldSupports.TryGetValue(n.Id, out var old) || old != n.Restraints))
                    {
                        graph.Revision++;
                        GraphWorkflow.InvalidateAnalysis(graph);
                    }
                }
            }
            if (hasForces)
            {
                GraphWorkflow.InvalidateAnalysis(graph);
                for (int i = 0; i < ordered.Count; i++) ordered[i].Force = forces[i];
            }
            if (loadPoints != null && loadPoints.Count > 0)
                ImportLoads(graph, loadPoints, loadVectors, opts.Tolerance, existing != null, hasForces);
            if (hasForces)
            {
                graph.AnalysisState = "current";
                graph.AnalysisRevision = graph.Revision;
            }
            return graph;
        }

        // ------------------------- helpers ----------------------------

        private static void ImportLoads(BridgeGraph graph, IList<Point3d> points, IList<Vector3d> vectors,
            double tolerance, bool existingGraph, bool freshForces)
        {
            // Normalize the old set before matching, including loads attached
            // to nodes and coincident applications that represent one location.
            var previousLoadNotes = new HashSet<string>(
                GraphWorkflow.InitializeLoads(graph, null, tolerance), StringComparer.Ordinal);
            if (graph.Warnings == null) graph.Warnings = new List<string>();
            // G0 carries diagnostics from its previous load set. Recompute only
            // those exact diagnostics after replacing the loads, so a repaired
            // vector does not keep its old "unknown" warning indefinitely.
            graph.Warnings.RemoveAll(note => previousLoadNotes.Contains(note));
            var old = graph.Loads;
            string Signature(IEnumerable<BridgeLoad> loads) => JsonIO.Serialize(loads.OrderBy(l => l?.Id, StringComparer.Ordinal));
            string oldSignature = Signature(old);
            var reservedIds = new HashSet<string>(old.Where(l => l != null && !string.IsNullOrWhiteSpace(l.Id)).Select(l => l.Id), StringComparer.Ordinal);
            var loads = new List<BridgeLoad>();
            bool suppliedVectors = vectors != null && vectors.Count > 0;
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                var nodes = graph.Nodes.Where(n => point.DistanceTo(new Point3d(n.X, n.Y, n.Z)) <= tolerance).ToList();
                string nodeId = nodes.Count == 1 ? nodes[0].Id : null;
                if (nodeId != null) point = new Point3d(nodes[0].X, nodes[0].Y, nodes[0].Z);
                bool SameLocation(BridgeLoad load) => load != null &&
                    ((nodeId != null && load.NodeId == nodeId) || point.DistanceTo(new Point3d(load.X, load.Y, load.Z)) <= tolerance);
                // A point-only list names locations, not repeated new forces.
                if (!suppliedVectors && loads.Any(SameLocation)) continue;
                var matches = old.Where(SameLocation).ToList();
                var previous = matches.Count == 1 ? matches[0] : null;
                string id = previous?.Id;
                if (string.IsNullOrWhiteSpace(id))
                {
                    string seed = "L" + i;
                    id = seed;
                    for (int suffix = 2; !reservedIds.Add(id); suffix++) id = seed + "." + suffix;
                }
                loads.Add(new BridgeLoad
                {
                    Id = id, NodeId = nodeId, X = point.X, Y = point.Y, Z = point.Z,
                    Fx = suppliedVectors ? (double?)vectors[i].X : previous?.Fx,
                    Fy = suppliedVectors ? (double?)vectors[i].Y : previous?.Fy,
                    Fz = suppliedVectors ? (double?)vectors[i].Z : previous?.Fz,
                });
            }
            var notes = GraphWorkflow.InitializeLoads(graph, loads, tolerance);
            graph.Warnings.AddRange(notes.Distinct());
            if (existingGraph && oldSignature != Signature(graph.Loads))
            {
                graph.Revision++;
                if (!freshForces) GraphWorkflow.InvalidateAnalysis(graph);
            }
        }

        private static EdgeData ReadEdge(Curve curve)
        {
            if (!TryEndpoints(curve, out var start, out var end))
                return new EdgeData(Point3d.Unset, Point3d.Unset, 0);
            double length;
            try { length = curve.GetLength(); }
            catch { length = start.DistanceTo(end); }
            if (length <= 0) length = start.DistanceTo(end);
            return new EdgeData(start, end, length);
        }

        private static bool TryEndpoints(Curve c, out Point3d a, out Point3d b)
        {
            if (c == null) { a = Point3d.Unset; b = Point3d.Unset; return false; }
            a = c.PointAtStart;
            b = c.PointAtEnd;
            return a.IsValid && b.IsValid;
        }

        public static List<Point3d> MergeNearbyPoints(
            List<Point3d> pts, double tol, out int[] indexFor)
        {
            var merged = new List<Point3d>();
            indexFor = new int[pts.Count];
            double tol2 = tol * tol;
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                int match = -1;
                for (int j = 0; j < merged.Count; j++)
                {
                    var q = merged[j];
                    double dx = p.X - q.X, dy = p.Y - q.Y, dz = p.Z - q.Z;
                    if (dx * dx + dy * dy + dz * dz <= tol2)
                    {
                        match = j;
                        break;
                    }
                }
                if (match < 0)
                {
                    merged.Add(p);
                    indexFor[i] = merged.Count - 1;
                }
                else
                {
                    var q = merged[match];
                    merged[match] = new Point3d(
                        (q.X + p.X) * 0.5,
                        (q.Y + p.Y) * 0.5,
                        (q.Z + p.Z) * 0.5);
                    indexFor[i] = match;
                }
            }
            return merged;
        }

        private static void ApplyUserSupports(
            List<BridgeNode> nodes, Options opts,
            List<string> report, List<string> warnings, IDictionary<string, string> previous = null)
        {
            var points = opts.SupportPoints?.ToList() ?? new List<Point3d>();
            var directions = new List<string>();
            if (opts.SupportRestraints != null)
            {
                foreach (string item in opts.SupportRestraints)
                {
                    if (string.IsNullOrWhiteSpace(item) ||
                        item.Split(',', ';', '，', '；').Any(string.IsNullOrWhiteSpace))
                        throw new ArgumentException("Fix cannot contain an empty entry. Use one axis code per point in S.");
                    foreach (string token in item.Split(new[] { ',', ';', ' ', '\r', '\n', '\t', '，', '；' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string axes = token.ToUpperInvariant();
                        if (axes.Any(c => !"XYZ".Contains(c)) || axes.Distinct().Count() != axes.Length)
                            throw new ArgumentException($"Invalid Fix entry '{token}'. Use X, Y, Z, XY, XZ, YZ or XYZ.");
                        directions.Add(new string(axes.OrderBy(c => c).ToArray()));
                    }
                }
                if (points.Count == 0 || directions.Count != points.Count)
                    throw new ArgumentException($"Fix requires one restraint per support in S order. Received {directions.Count} entries for {points.Count} points.");
            }
            var marked = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < points.Count; i++)
            {
                var sp = points[i];
                if (!sp.IsValid) throw new ArgumentException($"Support point S[{i}] is invalid.");
                var nearest = nodes.Select(n => new { Node = n, Distance = sp.DistanceTo(new Point3d(n.X, n.Y, n.Z)) })
                    .OrderBy(x => x.Distance).Take(2).ToArray();
                bool unique = nearest.Length > 0 && nearest[0].Distance <= opts.Tolerance &&
                    (nearest.Length == 1 || nearest[1].Distance > opts.Tolerance);
                if (directions.Count > 0 && !unique)
                    throw new ArgumentException($"S[{i}] with Fix must match exactly one node within Tol. Check support placement and tolerance.");
                if (nearest.Length == 0) continue;
                var match = nearest[0].Node;
                if (!marked.Add(match.Id) && directions.Count > 0)
                    throw new ArgumentException($"Multiple S entries resolve to {match.Id}. Supply that support once with its combined Fix axes.");
                match.IsSupport = true;
                // Marker-only legacy input keeps the old nearest-node behaviour.
                // Never transfer stored restraints by list index or distant snaps.
                if (directions.Count > 0) match.Restraints = directions[i];
                else if (unique && previous != null && previous.TryGetValue(match.Id, out var saved))
                    match.Restraints = saved;
            }
            if (marked.Count > 0) report.Add($"user-provided supports: {marked.Count}");
        }
    }
}
