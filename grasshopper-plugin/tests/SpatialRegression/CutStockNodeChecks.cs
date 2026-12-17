using Newtonsoft.Json.Linq;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

// Default cutting mode is checked independently from the historical exact-
// length suite. Geometry, physical-piece allocation and offcut conservation
// are observable results, not a second implementation of the search solver.
internal static class CutStockNodeChecks
{
    internal static void Run(Action<string, Action> test)
    {
        test("default add-node records shared parent remainders at a fixed P", () => {
            var stock = Stock(3.5, 3);
            var result = Apply(Graph(), Params(1, 1, .5, 0), stock);
            var node = NewNode(result);
            Check(Distance(node, 1, 1, .5) < 1e-9, "feasible P was not selected exactly");
            CheckCuts(result, stock);
            Check(result.Graph.Members.All(m => Math.Abs(m.Length - 1.5) < 1e-9) &&
                result.Graph.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 2,
                "three 1.5 m cuts did not share two 3.5 m parent pieces");
            Check(result.Step.Note.Contains("offcut=0.5m") && result.Step.Note.Contains("offcut=2m"),
                "history did not record the final reusable remainder of each parent");
        });
        foreach (var rule in new[] { "Addnode", "Splitedge" })
        {
            test(rule + " optimizes a feasible P and saves one parent without escaping the ball", () => {
                // At z=1 each of the three lengths is sqrt(3), so a 3 m parent
                // takes only one cut. At z=.5, two 1.5 m cuts share a parent.
                var stock = Stock(3, 3);
                var fixedAtP = Place(rule, Graph(), stock, 1, 0);
                Check(Distance(NewNode(fixedAtP), 1, 1, 1) < 1e-10 && Parents(fixedAtP) == 3,
                    "the zero-radius baseline must fit at P with three parents");
                var best = Place(rule, Graph(), stock, 1, .7);
                double move = Distance(NewNode(best), 1, 1, 1);
                Check(move > 1e-8 && move <= .7 + 1e-8, "active search did not move inside the original sphere");
                Check(Parents(best) == 2, "missed the two-parent cutting plan");
                CheckCuts(best, stock);
                var repeat = Place(rule, Graph(), stock, 1, .7);
                Check(JsonIO.Serialize(best.Graph) == JsonIO.Serialize(repeat.Graph),
                    "identical inputs changed geometry, stock IDs or cut offsets");
            });
            test(rule + " preserves more fresh stock without exceeding a smaller search radius", () => {
                // Within .1 m of P every length is at least sqrt(3)-.1,
                // so no pair can share a 3 m piece. Shorter cuts are possible.
                var stock = Stock(3, 3);
                var best = Place(rule, Graph(), stock, 1, .1);
                Check(Parents(best) == 3 && Distance(NewNode(best), 1, 1, 1) <= .1 + 1e-8,
                    "a better plan outside the sphere was selected");
                Check(best.Graph.Members.Sum(m => m.Length) < 3 * Math.Sqrt(3) - 1e-6,
                    "failed to leave more reusable length on fresh pieces");
                CheckCuts(best, stock);
            });
            test(rule + " reuses an existing offcut even when the parent count cannot decrease", () => {
                // The original 1.35 m offcut cannot take any of the three
                // 1.5 m cuts at P. A small move makes it usable and leaves a
                // longer contiguous remainder on the one required new piece.
                var stock = Stock(4.6, 2);
                BridgeGraph Reserved()
                {
                    var g = Graph();
                    g.Nodes.Add(new BridgeNode { Id = "D", Y = 5 });
                    g.Nodes.Add(new BridgeNode { Id = "E", X = 3.25, Y = 5 });
                    g.Members.Add(new BridgeMember { Id = "DE", From = "D", To = "E", Length = 3.25,
                        AssignedStockId = "S", AssignedStockPieceId = "S#1", AssignedStockStart = 0 });
                    return g;
                }
                var fixedAtP = Place(rule, Reserved(), stock, .5, 0);
                Check(Parents(fixedAtP) == 2 && fixedAtP.Graph.Members.Count(m => m.AssignedStockPieceId == "S#1") == 1,
                    "baseline was expected to use one fresh parent and leave the old tail untouched");
                var best = Place(rule, Reserved(), stock, .5, .4);
                Check(Parents(best) == 2 && Distance(NewNode(best), 1, 1, .5) <= .4 + 1e-8, "invalid stock count or offset");
                var kept = best.Graph.Members.Single(m => m.Id == "DE");
                Check(kept.AssignedStockPieceId == "S#1" && kept.AssignedStockStart == 0 && kept.Length == 3.25,
                    "old cut moved during candidate evaluation");
                Check(best.Graph.Members.Any(m => m.Id != "DE" && m.AssignedStockPieceId == "S#1" &&
                    m.AssignedStockStart >= 3.25 - 1e-8), "unused 1.35 m offcut despite a feasible move");
                CheckCuts(best, stock);
            });
            test(rule + " does not drift from an optimum to consume more timber", () => {
                // Vertices at 120 degrees have a geometric median at (1,1,0).
                // For Addnode the closest admissible plane is z=minHeight.
                var graph = Graph();
                var a = graph.Nodes[0]; var b = graph.Nodes[1]; var c = graph.Nodes[2];
                a.X = 1; a.Y = 2;
                b.X = 1 + Math.Sqrt(3) / 2; b.Y = .5;
                c.X = 1 - Math.Sqrt(3) / 2; c.Y = .5;
                double z = rule == "Addnode" ? .01 : 0;
                var stock = Stock(4, 2);
                var best = Place(rule, graph, stock, z, .3);
                Check(Parents(best) == 1 && Distance(NewNode(best), 1, 1, z) < 1e-8,
                    "search changed a length-minimal one-parent placement");
                CheckCuts(best, stock);
            });
        }
        test("zero cutting radius fixes a feasible P without requiring original-length equality", () => {
            var result = Apply(Graph(), Params(.7, .8, .4, 0), Stock(3.5, 3));
            Check(Distance(NewNode(result), .7, .8, .4) < 1e-10, "zero radius moved P");
            CheckCuts(result, Stock(3.5, 3));
        });
        test("cutting without a desired point still produces a deterministic feasible node", () => {
            var result = Apply(Graph(), new JObject { ["corners"] = new JArray("A", "B", "C") }, Stock(3.5, 3));
            Check(Math.Abs(NewNode(result).Z) >= .01 - 1e-9, "missing P bypassed minimum height");
            CheckCuts(result, Stock(3.5, 3));
        });
        test("cutting chooses the shortest sufficient distinct available pieces at P", () => {
            var stock = new List<StockItem> { Piece("tooShort", .75, 1), Piece("small", 1.5, 2), Piece("medium", 2, 1), Piece("long", 9, 5) };
            var result = Apply(Graph(), Params(1, 1, .5, 0), stock);
            Check(result.Graph.Members.Count(m => m.AssignedStockId == "small") == 2 &&
                result.Graph.Members.Count(m => m.AssignedStockId == "medium") == 1, "did not minimize consumed stock among exact-P allocations");
            CheckCuts(result, stock);
        });
        test("cutting finds a narrow feasible region inside the search ball", () => {
            var stock = Stock(1.5, 3);
            var result = Apply(Graph(), Params(1, 1, 1, .500001), stock);
            var node = NewNode(result);
            Check(Distance(node, 1, 1, 1) <= .500001 + 1e-8, "narrow solution escaped radius");
            Check(Distance(node, 1, 1, .5) < 1e-4, "did not select the nearest feasible cap");
            CheckCuts(result, stock);
        });
        test("cutting accepts an exactly tangent search ball at the nearest stock cap", () => {
            var result = Apply(Graph(), Params(1, 1, 1, .5), Stock(1.5, 3));
            Check(Distance(NewNode(result), 1, 1, .5) < 1e-8, "tangent feasible point was missed");
            CheckCuts(result, Stock(1.5, 3));
        });
        test("cutting accepts a plane-centred ball exactly at the minimum height", () => {
            var result = Apply(Graph(), Params(1, 1, 0, .01), Stock(3.5, 3));
            var node = NewNode(result);
            Check(Math.Abs(Math.Abs(node.Z) - .01) < 1e-9 && Distance(node, 1, 1, 0) <= .01 + 1e-9,
                "minimum-height tangent point was missed or moved beyond radius");
        });
        test("cutting cannot escape a ball smaller than the minimum height", () => {
            RefusedUnchanged(Graph(), Params(1, 1, 0, .0099), Stock(3.5, 3));
        });
        test("cutting refuses a search ball that cannot reach the feasible region", () => {
            RefusedUnchanged(Graph(), Params(1, 1, 1, .4999), Stock(1.5, 3));
        });
        test("cutting creates three braces from two parent pieces when the cuts fit", () => {
            var result = Apply(Graph(), Params(1, 1, .5, 0), Stock(3.5, 2));
            CheckCuts(result, Stock(3.5, 2));
            Check(result.Graph.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 2,
                "did not reuse a parent for separate cuts");
        });
        test("one parent supplies three short non-overlapping braces", () => {
            var graph = Graph(); graph.Nodes.Single(n => n.Id == "B").X = 1; graph.Nodes.Single(n => n.Id == "C").Y = 1;
            var result = Apply(graph, Params(.5, .5, .5, 0), Stock(4, 1));
            CheckCuts(result, Stock(4, 1));
            Check(result.Graph.Members.Select(member => member.AssignedStockPieceId).Distinct().Count() == 1,
                "short braces unnecessarily required three physical parents");
        });
        test("short offcuts cannot be spliced to span a longer brace", () => {
            RefusedUnchanged(Graph(), Params(1, 1, .5, 0), Stock(1.4, 20));
        });
        test("reduced count repacks recorded cuts before allocating the new node", () => {
            var graph = Graph();
            graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2,
                AssignedStockId = "S", AssignedStockPieceId = "S#3", Waste = 2 });
            var result = Apply(graph, Params(1, 1, .5, 0), Stock(4, 2));
            CheckCuts(result, Stock(4, 2));
            Check(result.Graph.Members.All(member => int.Parse(member.AssignedStockPieceId.Split('#')[1]) <= 2),
                "reduced inventory still references the removed third piece");
            Check(result.Remarks.Any(note => note.Contains("repacked")), "quantity-driven re-packing was not explained");
        });
        test("fragmented current offcuts can be repacked without changing member geometry", () => {
            var graph = Graph();
            graph.Nodes.Single(n => n.Id == "A").X = .4;
            graph.Nodes.Single(n => n.Id == "B").X = 0; graph.Nodes.Single(n => n.Id == "B").Y = .4;
            graph.Nodes.Single(n => n.Id == "C").X = 3.5; graph.Nodes.Single(n => n.Id == "C").Y = 0;
            graph.Nodes.AddRange(new[] { new BridgeNode { Id = "D", Y = 5 }, new BridgeNode { Id = "E", X = 3.5, Y = 5 },
                new BridgeNode { Id = "F", Y = 6 }, new BridgeNode { Id = "G", X = 2.5, Y = 6 } });
            graph.Members.AddRange(new[] {
                new BridgeMember { Id = "old35", From = "D", To = "E", Length = 3.5,
                    AssignedStockId = "S", AssignedStockPieceId = "S#1", AssignedStockStart = 0 },
                new BridgeMember { Id = "old25", From = "F", To = "G", Length = 2.5,
                    AssignedStockId = "S", AssignedStockPieceId = "S#2", AssignedStockStart = 0 }
            });
            var result = Apply(graph, Params(0, 0, .1, 0), Stock(6, 2));
            Check(Distance(NewNode(result), 0, 0, .1) < 1e-9, "re-packing moved the requested geometry");
            CheckCuts(result, Stock(6, 2));
            Check(result.Graph.Members.Single(m => m.Id == "old35").Length == 3.5 &&
                result.Graph.Members.Single(m => m.Id == "old25").Length == 2.5,
                "re-packing changed existing member demands");
            Check(result.Remarks.Any(note => note.Contains("Rebuilt")), "fragmentation-driven re-packing was not explained");
        });
        test("successive cut additions preserve previous cuts and consume adequate offcuts", () => {
            var stock = Stock(3.5, 3);
            var first = Apply(Graph(), Params(1, 1, .5, 0), stock);
            var kept = first.Graph.Members.ToDictionary(m => m.Id, m => (m.AssignedStockPieceId, m.AssignedStockStart));
            var second = Apply(first.Graph, Params(1, 1, -.5, 0), stock);
            Check(second.Graph.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 3, "six 1.5 m cuts should fit three 3.5 m parents");
            foreach (var pair in kept) {
                var current = second.Graph.Members.Single(m => m.Id == pair.Key);
                Check((current.AssignedStockPieceId, current.AssignedStockStart) == pair.Value, "changed an existing physical cut");
            }
            CheckCuts(second, stock);
            RefusedUnchanged(second.Graph, Params(1, 1, .8, 0), stock);
        });
        test("cutting reserves already assigned material before matching new braces", () => {
            var graph = Graph();
            graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2,
                AssignedStockId = "S", AssignedStockPieceId = "S#1", Waste = 1.5 });
            var result = Apply(graph, Params(1, 1, .5, 0), Stock(3.5, 4));
            Check(result.Graph.Members.Single(m => m.Id == "AB").AssignedStockPieceId == "S#1", "replaced old assignment");
            Check(result.Graph.Members.Any(m => m.Id != "AB" && m.AssignedStockPieceId == "S#1" && m.AssignedStockStart >= 2 - 1e-8),
                "did not reuse the adequate offcut after the reserved AB segment");
            CheckCuts(result, Stock(3.5, 4));
        });
        test("explicit full-length mode still rejects the old radius example", () => {
            var p = Params(1, 1, .5, 1); p["allowCutting"] = false;
            RefusedUnchanged(Graph(), p, Stock(3.5, 3));
        });
        test("cutting mode rejects an invalid allowCutting parameter without mutation", () => {
            var p = Params(1, 1, .5, 1); p["allowCutting"] = "yes";
            RefusedUnchanged(Graph(), p, Stock(3.5, 3));
        });
        test("cutting retains noncoplanar minimum height and leaves failed anchors uncommitted", () => {
            RefusedUnchanged(Graph(), Params(1, 1, 0, 0), Stock(3.5, 3));
            var p = Params(1, 1, .5, 1);
            p.Remove("corners"); p["points"] = new JArray(new JArray(0, 0, 0), new JArray(2, 0, 0), new JArray(0, 2, 0));
            RefusedUnchanged(new BridgeGraph(), p, Stock(.5, 3));
        });
        test("cutting solution and allocation are deterministic under anchor reordering", () => {
            BridgeNode expected = null;
            string ids = null;
            foreach (var order in new[] { new[] { "A", "B", "C" }, new[] { "C", "A", "B" }, new[] { "B", "C", "A" } })
            {
                var p = Params(1, 1, .5, 0); p["corners"] = new JArray(order);
                var result = Apply(Graph(), p, Stock(3.5, 3));
                var n = NewNode(result);
                string allocation = string.Join("|", result.Graph.Members.OrderBy(m => m.To, StringComparer.Ordinal).Select(m => m.To + "=" + m.AssignedStockPieceId));
                if (expected != null) Check(Distance(n, expected.X, expected.Y, expected.Z) < 1e-10 && ids == allocation, "anchor order changed result");
                expected = n; ids = allocation;
            }
        });
    }

    private static BridgeGraph Graph() => new() { Nodes = new() {
        new() { Id = "A" }, new() { Id = "B", X = 2 }, new() { Id = "C", Y = 2 }
    }};
    private static JObject Params(double x, double y, double z, double radius) => new() {
        ["corners"] = new JArray("A", "B", "C"), ["targetPoint"] = new JArray(x, y, z), ["searchRadius"] = radius
    };
    private static StockItem Piece(string id, double length, int count) => new() { Id = id, Length = length, Count = count, Width = .1, Height = .1 };
    private static List<StockItem> Stock(double length, int count) => new() { Piece("S", length, count) };
    private static int Parents(GrammarRuleResult result) =>
        result.Graph.Members.Select(m => m.AssignedStockPieceId).Distinct().Count();
    private static GrammarRuleResult Place(string rule, BridgeGraph graph, List<StockItem> stock, double z, double radius)
    {
        // Addnode and a single-brace Splitedge must plan the same three cuts.
        var p = Params(1, 1, z, radius);
        bool split = rule == "Splitedge";
        if (split)
        {
            var a = graph.Nodes.Single(n => n.Id == "A");
            var b = graph.Nodes.Single(n => n.Id == "B");
            graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = Distance(a, b.X, b.Y, b.Z) });
            p = new JObject { ["to"] = new JArray("C"), ["foldAt"] = new JArray(1, 1, z), ["searchRadius"] = radius };
        }
        var result = GrammarRules.Apply(graph, rule, split ? "AB" : "", p, stock);
        Check(result?.Graph != null, "placement refused: " + string.Join(" | ", result?.Warnings ?? new()));
        return result;
    }
    private static GrammarRuleResult Apply(BridgeGraph graph, JObject p, List<StockItem> stock)
    {
        var result = GrammarRules.Apply(graph, "addNodeToStock", "", p, stock);
        Check(result?.Graph != null, "cutting rule refused: " + string.Join(" | ", result?.Warnings ?? new()));
        return result;
    }
    private static BridgeNode NewNode(GrammarRuleResult result) => result.Graph.Nodes.Single(n => n.Id == result.Step.AddedNodeIds[0]);
    private static double Distance(BridgeNode n, double x, double y, double z) => Math.Sqrt((n.X - x) * (n.X - x) + (n.Y - y) * (n.Y - y) + (n.Z - z) * (n.Z - z));
    private static void CheckCuts(GrammarRuleResult result, List<StockItem> stock)
    {
        var added = result.Graph.Members.Where(m => result.Step.AddedMemberIds.Contains(m.Id)).ToList();
        Check(added.Count == 3, "expected three new braces");
        Check(result.Graph.Members.All(m => !string.IsNullOrWhiteSpace(m.AssignedStockPieceId)), "missing physical piece ID");
        foreach (var member in added)
        {
            var a = result.Graph.Nodes.Single(n => n.Id == member.From);
            var b = result.Graph.Nodes.Single(n => n.Id == member.To);
            double length = Distance(a, b.X, b.Y, b.Z);
            var piece = stock.Single(s => s.Id == member.AssignedStockId);
            Check(length > 0 && length <= piece.Length + 1e-8, "new brace exceeds its assigned stock");
            Check(Math.Abs(member.Length - length) < 1e-8, "stored length differs from actual geometry");
            var siblings = result.Graph.Members.Where(m => m.AssignedStockPieceId == member.AssignedStockPieceId).ToList();
            double used = siblings.Sum(m => m.Length);
            Check(member.Waste.HasValue && Math.Abs(used + member.Waste.Value - piece.Length) < 1e-8 && member.Waste.Value >= -1e-8,
                "parent cut lengths plus its remaining offcut do not conserve original length");
        }
        foreach (var cuts in result.Graph.Members.GroupBy(member => member.AssignedStockPieceId))
        {
            double previousEnd = 0;
            var item = stock.Single(s => s.Id == cuts.First().AssignedStockId);
            foreach (var cut in cuts.OrderBy(member => member.AssignedStockStart ?? 0))
            {
                Check(cut.AssignedStockStart.HasValue, "new cut plan did not record its physical start offset");
                double start = cut.AssignedStockStart.Value;
                Check(start >= previousEnd - 1e-8 && start + cut.Length <= item.Length + 1e-8,
                    "parent contains overlapping or out-of-bounds cuts");
                previousEnd = start + cut.Length;
            }
        }
    }
    private static void RefusedUnchanged(BridgeGraph graph, JObject p, List<StockItem> stock)
    {
        string before = JsonIO.Serialize(graph);
        var result = GrammarRules.Apply(graph, "addNodeToStock", "", p, stock);
        Check(result?.Graph == null && result.Warnings.Count > 0, "expected explained refusal");
        Check(JsonIO.Serialize(graph) == before, "failed search changed graph or assignments");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
