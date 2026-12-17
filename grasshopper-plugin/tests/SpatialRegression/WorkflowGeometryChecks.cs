using Newtonsoft.Json.Linq;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class WorkflowGeometryChecks
{
    internal static void Run(Action<string, Action> test)
    {
        test("inventory scope names unassigned members and truncates only the ID list", () => {
            foreach (int count in new[] { 4, 14 })
            {
                var graph = Anchors();
                graph.Members.Add(new BridgeMember { Id = "already-reserved", From = "A", To = "B", Length = 2,
                    AssignedStockId = "L", AssignedStockPieceId = "L#1" });
                for (int i = 1; i <= count; i++)
                    graph.Members.Add(new BridgeMember { Id = "U" + i.ToString("D2"), From = "A", To = "B", Length = 2 });
                var before = JsonIO.Serialize(graph);
                var result = new GrammarRuleResult();
                Check(SpatialStockNode.Inventory(graph, Stock(3, 4), result, out var groups), "valid recorded assignment could not be reserved");
                var warning = result.Warnings.Single(w => w.StartsWith("Inventory scope:"));
                Check(warning.Contains(count + " unassigned existing member(s)"), "scope count disagreed with the supplied graph");
                Check(!warning.Contains("already-reserved"), "listed an assigned member as unassigned");
                for (int i = 1; i <= Math.Min(count, 12); i++)
                    Check(warning.Contains("U" + i.ToString("D2")), "missing an unassigned member ID");
                Check((count <= 12 && !warning.Contains("...")) ||
                    (count > 12 && warning.Contains("U12, ...") && !warning.Contains("U13") && !warning.Contains("U14")),
                    "ID list was truncated incorrectly");
                Check(warning.Contains("does not establish inventory feasibility for the whole graph"), "scope warning overstated feasibility");
                Check(JsonIO.Serialize(graph) == before, "scope reporting allocated or changed stock");
            }
        });
        test("full-length add-node radius excludes otherwise valid stock solutions", () => {
            var graph = Anchors();
            var before = JsonIO.Serialize(graph);
            var result = GrammarRules.Apply(graph, "addNodeToStock", "", AddParams(1, 1, 4, .5), Stock(2, 3));
            Check(result.Graph == null, "accepted a solution outside the radius");
            Check(result.Warnings.Any(w => w.Contains("searchRadius")), "missing radius diagnostic");
            Check(JsonIO.Serialize(graph) == before, "refusal changed the graph");
        });
        test("zero add-node radius accepts the exact stock intersection", () => {
            var result = GrammarRules.Apply(Anchors(), "addNodeToStock", "", AddParams(1, 1, Math.Sqrt(2), 0), Stock(2, 3));
            Check(result.Graph != null, string.Join("; ", result.Warnings));
            var node = result.Graph.Nodes.Single(n => n.Id == result.Step.AddedNodeIds[0]);
            Check(Distance(node, 1, 1, Math.Sqrt(2)) < 1e-8, "fixed target was moved");
        });
        test("explicit add-node radius requires a target point", () => {
            var p = AddParams(1, 1, 2, .5); p.Remove("targetPoint");
            Check(GrammarRules.Apply(Anchors(), "addNodeToStock", "", p, Stock(2, 3)).Graph == null, "accepted radius without centre");
        });
        test("zero split radius preserves precise P and reserves non-overlapping cuts", () => {
            var graph = SplitGraph();
            var before = JsonIO.Serialize(graph);
            var p = SplitParams(.123456789, .234567891, 1.00000123, 0);
            var result = GrammarRules.Apply(graph, "splitEdgeToPoint", "AB", p, Stock(3, 4));
            Check(result.Graph != null, string.Join("; ", result.Warnings));
            var node = result.Graph.Nodes.Single(n => n.Id == result.Step.AddedNodeIds[0]);
            Check(Distance(node, .123456789, .234567891, 1.00000123) < 1e-10, "fixed P was rounded or moved");
            Check(JsonIO.Serialize(graph) == before, "staged rule mutated the input graph");
            CheckPieces(result.Graph, 4);
            Check(result.Graph.Members.Single(m => m.Id == "CD").AssignedStockPieceId == "L#2", "changed an unaffected assignment");
            Check(result.Graph.Members.Any(m => m.AssignedStockPieceId == "L#1"), "did not release the removed member's piece");
        });
        test("split radius bounds every search pass around the original P", () => {
            var result = GrammarRules.Apply(SplitGraph(), "splitEdgeToPoint", "AB", SplitParams(0, 0, 1, .3), Stock(3, 4));
            Check(result.Graph != null, string.Join("; ", result.Warnings));
            var node = result.Graph.Nodes.Single(n => n.Id == result.Step.AddedNodeIds[0]);
            Check(Distance(node, 0, 0, 1) <= .3 + 1e-8, "search escaped the original spherical radius");
            CheckPieces(result.Graph, 4);
        });
        test("a two-brace split actively searches from a feasible six-metre edge midpoint", () => {
            var graph = new BridgeGraph {
                Nodes = new() {
                    new() { Id = "A" }, new() { Id = "B", X = -6 },
                    new() { Id = "C", Y = 2 }, new() { Id = "D", X = -3, Y = 1, Z = 2 }
                },
                Members = new() { new() { Id = "AB", From = "A", To = "B", Length = 6 } }
            };
            var before = JsonIO.Serialize(graph);
            GrammarRuleResult Split(double radius)
            {
                var p = SplitParams(-3, 0, 0, radius);
                p["to"] = new JArray("C", "D");
                var result = GrammarRules.Apply(graph, "Splitedge", "AB", p, Stock(4, 35));
                Check(result.Graph != null, string.Join("; ", result.Warnings));
                Check(result.Graph.Members.Count == 4, "the two edge halves or either brace were dropped");
                CheckPieces(result.Graph, 35, 4);
                return result;
            }
            var baseline = Split(0);
            var best = Split(.5);
            var node = best.Graph.Nodes.Single(n => n.Id == best.Step.AddedNodeIds[0]);
            double move = Distance(node, -3, 0, 0);
            Check(move > 1e-8 && move <= .5 + 1e-8, "feasible midpoint bypassed radius optimization");
            Check(best.Graph.Members.Sum(m => m.Length) < baseline.Graph.Members.Sum(m => m.Length) - 1e-6,
                "the optimized placement failed to reduce cutting demand");
            Check(JsonIO.Serialize(graph) == before, "trial cuts changed the original graph");
        });
        test("split refuses when total cut demand exceeds physical inventory", () => {
            var graph = SplitGraph();
            var before = JsonIO.Serialize(graph);
            var result = GrammarRules.Apply(graph, "splitEdgeToPoint", "AB", SplitParams(0, 0, 1, 0), Stock(3, 1));
            Check(result.Graph == null, "accepted cuts whose total demand exceeds current inventory");
            Check(JsonIO.Serialize(graph) == before, "inventory refusal mutated the input");
        });
        test("failed split with new support points leaves no orphan nodes", () => {
            var graph = SplitGraph(); graph.Members.ForEach(m => { m.AssignedStockId = null; m.AssignedStockPieceId = null; });
            var before = JsonIO.Serialize(graph);
            var p = SplitParams(0, 0, 4, 0); p.Remove("to"); p["points"] = new JArray(new JArray(5, 5, 0));
            var result = GrammarRules.Apply(graph, "splitEdgeToPoint", "AB", p, Stock(1, 3));
            Check(result.Graph == null, "accepted an impossible split");
            Check(JsonIO.Serialize(graph) == before, "orphan support was committed after refusal");
        });
        test("successive splits preserve previous physical allocations", () => {
            var first = GrammarRules.Apply(SplitGraph(), "splitEdgeToPoint", "AB", SplitParams(0, 0, 1, 0), Stock(3, 8));
            Check(first.Graph != null, string.Join("; ", first.Warnings));
            var kept = first.Graph.Members.Where(m => m.Id != "AB.s1").ToDictionary(m => m.Id, m => m.AssignedStockPieceId);
            var second = GrammarRules.Apply(first.Graph, "splitEdgeToPoint", "AB.s1", SplitParams(-.3, .2, 1.2, 0), Stock(3, 8));
            Check(second.Graph != null, string.Join("; ", second.Warnings));
            CheckPieces(second.Graph, 8);
            foreach (var pair in kept) Check(second.Graph.Members.Single(m => m.Id == pair.Key).AssignedStockPieceId == pair.Value, "reallocated prior member " + pair.Key);
        });
        test("automatic split packs four short cuts into the released parent piece", () => {
            var graph = new BridgeGraph { Nodes = new List<BridgeNode> {
                new BridgeNode { Id = "A", X = -.5 }, new BridgeNode { Id = "B", X = .5 },
                new BridgeNode { Id = "C", Y = .2 }, new BridgeNode { Id = "D", Y = -.2 }
            }, Members = new List<BridgeMember> {
                new BridgeMember { Id = "AB", From = "A", To = "B", Length = 1,
                    AssignedStockId = "L", AssignedStockPieceId = "L#1" }
            }};
            var result = GrammarRules.Apply(graph, "Splitedge", "AB,C,D", new JObject(), Stock(3, 1));
            Check(result.Graph != null, "automatic cut placement refused: " + string.Join("; ", result.Warnings));
            Check(result.Graph.Members.Count == 4 && result.Graph.Members.All(member => member.AssignedStockPieceId == "L#1"),
                "automatic split demanded separate full-length pieces instead of four continuous cuts");
            CheckPieces(result.Graph, 1);
            var node = result.Graph.Nodes.Single(n => n.Id == result.Step.AddedNodeIds[0]);
            Check(Math.Abs(node.Z) >= .01 - 1e-8, "automatic cut placement lost its off-axis fold");
        });
    }

    private static BridgeGraph Anchors() => new BridgeGraph { Nodes = new List<BridgeNode> {
        new BridgeNode { Id = "A", X = 0, Y = 0 }, new BridgeNode { Id = "B", X = 2, Y = 0 }, new BridgeNode { Id = "C", X = 0, Y = 2 }
    }};
    private static BridgeGraph SplitGraph() => new BridgeGraph {
        Nodes = new List<BridgeNode> {
            new BridgeNode { Id = "A", X = -1 }, new BridgeNode { Id = "B", X = 1 },
            new BridgeNode { Id = "C", Y = 2 }, new BridgeNode { Id = "D", Y = 3 }
        },
        Members = new List<BridgeMember> {
            new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2, AssignedStockId = "L", AssignedStockPieceId = "L#1" },
            new BridgeMember { Id = "CD", From = "C", To = "D", Length = 1, AssignedStockId = "L", AssignedStockPieceId = "L#2" }
        }
    };
    private static List<StockItem> Stock(double length, int count) => new() { new StockItem { Id = "L", Length = length, Count = count, Width = .1, Height = .1 } };
    private static JObject AddParams(double x, double y, double z, double radius) => new JObject {
        ["corners"] = new JArray("A", "B", "C"), ["targetPoint"] = new JArray(x, y, z), ["searchRadius"] = radius, ["allowCutting"] = false
    };
    private static JObject SplitParams(double x, double y, double z, double radius) => new JObject {
        ["to"] = new JArray("C"), ["foldAt"] = new JArray(x, y, z), ["searchRadius"] = radius
    };
    private static double Distance(BridgeNode n, double x, double y, double z) => Math.Sqrt(Math.Pow(n.X - x, 2) + Math.Pow(n.Y - y, 2) + Math.Pow(n.Z - z, 2));
    private static void CheckPieces(BridgeGraph graph, int count, double parentLength = 3)
    {
        var ids = graph.Members.Select(m => m.AssignedStockPieceId).ToList();
        Check(ids.All(id => !string.IsNullOrEmpty(id)), "missing physical stock ID");
        Check(ids.All(id => int.Parse(id.Split('#')[1]) <= count), "allocated outside supplied inventory");
        foreach (var cuts in graph.Members.GroupBy(member => member.AssignedStockPieceId))
        {
            double previousEnd = 0;
            foreach (var cut in cuts.OrderBy(member => member.AssignedStockStart ?? 0))
            {
                double start = cut.AssignedStockStart ?? 0;
                Check(start >= previousEnd - 1e-8 && start + cut.Length <= parentLength + 1e-8,
                    "cuts overlap or extend outside their physical parent");
                previousEnd = start + cut.Length;
            }
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
