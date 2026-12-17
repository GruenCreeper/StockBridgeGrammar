using System.Collections.Generic;
using System.Linq;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    // Proposed cutting-stock assignment. One physical parent may supply
    // several non-overlapping member cuts. Prefer reusable offcuts, then use
    // bounded backtracking when greedy packing cannot fit the full demand.
    //
    // Conceptual model — not an engineering structural check.
    public static class Assigner
    {
        // Default thresholds (callers can override).
        public const double DefaultWasteThreshold       = 0.30;   // 30% waste → tooMuchWaste
        public const double DefaultUtilizationLimit     = 1.0;    // demand / capacity
        public const double DefaultShallowAngleDeg      = 18.0;
        public const int    DefaultDenseJointDegree     = 6;

        public static (BridgeGraph graph, AssignmentResult assignment,
                       List<GrammarMismatch> mismatches, List<string> warnings)
            Assign(BridgeGraph graph, List<StockItem> stock,
                   double wasteThreshold = DefaultWasteThreshold,
                   double utilizationLimit = DefaultUtilizationLimit)
        {
            var warnings = new List<string>();
            graph = graph ?? new BridgeGraph();
            stock = stock ?? new List<StockItem>();

            var plan = StockCutPlanner.Plan(graph.Members, stock);
            plan.ApplyTo(graph.Members);
            warnings.AddRange(plan.Warnings);
            var result = new AssignmentResult();
            foreach (var member in graph.Members.OrderByDescending(m => m.Length).ThenBy(m => m.Id, System.StringComparer.Ordinal))
            {
                bool matched = plan.Allocations.TryGetValue(member.Id, out var allocation);
                member.Status = matched ? "ok" : "unresolved";
                if (!matched) result.UnresolvedIds.Add(member.Id);
                result.Assignments.Add(new MemberAssignment
                {
                    MemberId = member.Id,
                    AssignedStockId = matched ? allocation.StockId : null,
                    AssignedStockPieceId = matched ? allocation.PieceId : null,
                    AssignedStockStart = matched ? (double?)allocation.Start : null,
                    MemberLength = member.Length,
                    StockLength = matched ? allocation.Stock.Length : 0,
                    Waste = member.Waste ?? 0,
                    Status = member.Status,
                });
            }
            result.TotalMemberLength = graph.Members.Sum(m => m.Length);
            result.TotalMatchedMemberLength = plan.Allocations.Values.Sum(a => a.Length);
            result.TotalStockUsed = plan.TotalStockUsed;
            result.MaterialUsageRate = result.TotalStockUsed > 0 ? result.TotalMatchedMemberLength / result.TotalStockUsed : 0;
            // Count each original physical parent only once, even when several
            // members use disjoint cuts from it.
            result.AvgWaste = plan.Allocations.Values.GroupBy(a => a.PieceId, System.StringComparer.Ordinal)
                .Select(g => System.Math.Max(0, g.First().Stock.Length - g.Sum(a => a.Length))).DefaultIfEmpty(0).Average();
            result.StockFitRate = (double)(graph.Members.Count - result.UnresolvedIds.Count) / System.Math.Max(1, graph.Members.Count);
            // --- mismatch detection ---
            var mismatches = DetectMismatches(graph, stock, result, wasteThreshold);
            return (graph, result, mismatches, warnings);
        }

        public static List<GrammarMismatch> DetectMismatches(
            BridgeGraph graph, List<StockItem> stock,
            AssignmentResult assignment, double wasteThreshold)
        {
            var ms = new List<GrammarMismatch>();
            int seq = 0;
            double maxStockLen = stock.Count == 0 ? 0 : stock.Max(s => s.Length);

            // tooLong — unresolved + length > max stock.
            foreach (var id in assignment.UnresolvedIds)
            {
                var m = graph.Members.FirstOrDefault(x => x.Id == id);
                if (m == null) continue;
                if (m.Length > maxStockLen + 1e-6)
                {
                    ms.Add(new GrammarMismatch
                    {
                        Id         = $"MM{seq++}",
                        TargetId   = m.Id,
                        TargetType = "member",
                        Reason     = "tooLong",
                        Severity   = maxStockLen > 0
                            ? System.Math.Min(1.5, 0.4 + (m.Length - maxStockLen) / maxStockLen)
                            : 1,
                        Message    = $"{m.Id}: longer than any usable stock ({m.Length:F2}m > {maxStockLen:F2}m)",
                        SuggestedRuleIds = new List<string>
                        {
                            "splitMemberByStockLength",
                            "addConnectionPoint",
                        },
                    });
                }
                else
                {
                    // A sufficiently long stock type exists, but all physical
                    // pieces have already been assigned.
                    ms.Add(new GrammarMismatch
                    {
                        Id         = $"MM{seq++}",
                        TargetId   = m.Id,
                        TargetType = "member",
                        Reason     = "insufficientInventory",
                        Severity   = 0.8,
                        Message    = $"{m.Id}: sufficiently long stock exists, but no remaining continuous stock interval fits the cutting plan",
                        SuggestedRuleIds = new List<string>
                        {
                            "triangulateBay",
                            "densifyWithShortStock",
                        },
                    });
                }
            }

            // Count a shared parent's final offcut once, rather than warning
            // separately for every member cut from that same raw piece.
            foreach (var a in assignment.Assignments.Where(x => x.AssignedStockId != null)
                .GroupBy(x => x.AssignedStockPieceId ?? x.MemberId)
                .Select(g => g.OrderByDescending(x => x.MemberLength).First()))
            {
                if (a.AssignedStockId == null) continue;
                if (a.StockLength <= 0) continue;
                double ratio = a.Waste / a.StockLength;
                if (ratio >= wasteThreshold)
                {
                    ms.Add(new GrammarMismatch
                    {
                        Id         = $"MM{seq++}",
                        TargetId   = a.MemberId,
                        TargetType = "member",
                        Reason     = "tooMuchWaste",
                        Severity   = System.Math.Min(1, ratio),
                        Message    = $"{a.MemberId}: {ratio:P0} waste from stock {a.AssignedStockId}",
                        SuggestedRuleIds = new List<string>
                        {
                            "shiftNodeToMatchStock",
                            "removeRedundantMember",
                        },
                    });
                }
            }

            // angleTooShallow — flag any non-horizontal-band member with a
            // shallow rise/run ratio. Skips members that are nearly horizontal
            // overall (low Δ-elevation against length) since on irregular
            // graphs "horizontal" doesn't imply chord any more.
            var byId = graph.Nodes.ToDictionary(n => n.Id);
            foreach (var m in graph.Members)
            {
                if (!byId.TryGetValue(m.From, out var a)) continue;
                if (!byId.TryGetValue(m.To, out var b))   continue;
                double dx = System.Math.Abs(b.X - a.X);
                double dy = System.Math.Abs(b.Y - a.Y);
                double dz = System.Math.Abs(b.Z - a.Z);
                double horiz = System.Math.Max(1e-6, System.Math.Sqrt(dx * dx + dy * dy));
                double angleDeg = System.Math.Atan2(dz, horiz) * 180.0 / System.Math.PI;
                // Skip near-horizontal members entirely (they read as chord-like).
                if (angleDeg < 2.0) continue;
                if (angleDeg < DefaultShallowAngleDeg && m.Length > 0.3)
                {
                    ms.Add(new GrammarMismatch
                    {
                        Id         = $"MM{seq++}",
                        TargetId   = m.Id,
                        TargetType = "member",
                        Reason     = "angleTooShallow",
                        Severity   = (DefaultShallowAngleDeg - angleDeg) / DefaultShallowAngleDeg,
                        Message    = $"{m.Id}: angle {angleDeg:F0}° below {DefaultShallowAngleDeg:F0}°",
                        SuggestedRuleIds = new List<string>
                        {
                            "triangulateBay",
                            "fanOutLoadPath",
                        },
                    });
                }
            }

            // jointTooDense — node degree > threshold.
            var degree = new Dictionary<string, int>();
            foreach (var m in graph.Members)
            {
                degree[m.From] = degree.TryGetValue(m.From, out var d1) ? d1 + 1 : 1;
                degree[m.To]   = degree.TryGetValue(m.To,   out var d2) ? d2 + 1 : 1;
            }
            foreach (var kv in degree)
            {
                if (kv.Value > DefaultDenseJointDegree)
                {
                    ms.Add(new GrammarMismatch
                    {
                        Id         = $"MM{seq++}",
                        TargetId   = kv.Key,
                        TargetType = "node",
                        Reason     = "jointTooDense",
                        Severity   = System.Math.Min(1.0, (kv.Value - DefaultDenseJointDegree) / 4.0),
                        Message    = $"{kv.Key}: {kv.Value} members meet here",
                        SuggestedRuleIds = new List<string>
                        {
                            "removeConnectionPoint",
                            "removeRedundantMember",
                        },
                    });
                }
            }

            // spatialFlatness — system-level proxy: low Z range.
            double zRange = graph.Nodes.Count == 0
                ? 0
                : graph.Nodes.Max(n => n.Z) - graph.Nodes.Min(n => n.Z);
            double yRange = graph.Nodes.Count == 0
                ? 0
                : graph.Nodes.Max(n => n.Y) - graph.Nodes.Min(n => n.Y);
            double articulation = System.Math.Max(zRange, yRange);
            if (articulation < 1.0)   // very flat truss
            {
                ms.Add(new GrammarMismatch
                {
                    Id         = $"MM{seq++}",
                    TargetId   = "system",
                    TargetType = "system",
                    Reason     = "spatialFlatness",
                    Severity   = 0.4,
                    Message    = $"structure articulation only {articulation:F2}m — quite planar",
                    SuggestedRuleIds = new List<string>
                    {
                        "addConnectionPoint",
                        "fanOutLoadPath",
                    },
                });
            }
            return ms;
        }

    }
}
