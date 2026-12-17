using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class SplitLoadChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("Split loads: " + message); }

    private static BridgeGraph Source() => new BridgeGraph {
        Nodes = new List<BridgeNode> {
            new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 }, new BridgeNode { Id = "C", Y = 2 }
        },
        Members = new List<BridgeMember> {
            new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2,
                AssignedStockId = "S", AssignedStockPieceId = "S#1", Waste = 1.5 }
        },
        Loads = new List<BridgeLoad> {
            new BridgeLoad { Id = "LA", NodeId = "A", Fx = 0, Fy = 0, Fz = -6 },
            new BridgeLoad { Id = "LB", NodeId = "B", X = 2, Fx = 0, Fy = 0, Fz = -6 }
        }
    };

    private static string Stock() => JsonIO.Serialize(new StockItem { Id = "S", Length = 3.5, Width = .1, Height = .15, Count = 9 });

    private static void Text(ApplyGrammarRuleComponent apply, int index, string value)
    {
        var input = (Param_String)apply.Params.Input[index];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_String(value)); input.ExpireSolution(false);
    }

    private static BridgeGraph Solve(GH_Document doc, ApplyGrammarRuleComponent apply, BridgeGraph graph,
        string rule, string edge, string nodes, Point3d point, bool average)
    {
        Text(apply, 0, JsonIO.Serialize(graph));
        Text(apply, 1, Stock());
        Text(apply, 2, rule); Text(apply, 3, edge); Text(apply, 4, nodes);
        var position = (Param_Point)apply.Params.Input[5];
        position.PersistentData.Clear(); position.PersistentData.Append(new GH_Point(point)); position.ExpireSolution(false);
        var radius = (Param_Number)apply.Params.Input[6];
        radius.PersistentData.Clear(); radius.PersistentData.Append(new GH_Number(0)); radius.ExpireSolution(false);
        var toggle = (Param_Boolean)apply.Params.Input[7];
        toggle.PersistentData.Clear(); toggle.PersistentData.Append(new GH_Boolean(average)); toggle.ExpireSolution(false);
        apply.ExpireSolution(false); doc.NewSolution(true);
        Check(apply.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
            string.Join("; ", apply.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
        string status = apply.Params.Output[7].VolatileData.AllData(true).First().ToString();
        Check(status == "Applied", "rule refused: " + string.Join("; ", apply.Params.Output[7].VolatileData.AllData(true)));
        Check(apply.Params.Output[0].VolatileData.DataCount == 1 && apply.Params.Output[5].VolatileData.DataCount == 1,
            "one operation generated multiple graph/time outputs");
        return JsonIO.DeserializeGraph(apply.Params.Output[0].VolatileData.AllData(true).Single().ToString());
    }

    public static void Run()
    {
        foreach (string rule in new[] { "Splitedge", "splitEdgeToPoint" })
        foreach (bool average in new[] { true, false })
        using (var doc = new GH_Document())
        {
            GH_Document.EnableSolutions = true; doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            var source = Source(); string original = JsonIO.Serialize(source);
            var graph = Solve(doc, apply, source, rule, "AB", "C", new Point3d(1, 0, .5), average);
            string foldId = graph.History.Single().AddedNodeIds[0];
            Check(graph.Nodes.Count == 4 && graph.Members.Count == 3 && graph.Members.All(m => m.Id != "AB"), "wrong split topology");
            if (average)
            {
                Check(graph.Loads.Count == 3 && graph.Loads.Count(l => l.NodeId == foldId) == 1, "fold point missing or duplicated in Graph.Loads");
                Check(graph.Loads.All(l => l.HasVector && Math.Abs(l.Fz.Value + 4) < 1e-9), "original 12 kN was not shared by three points");
            }
            else Check(JsonIO.Serialize(graph.Loads) == JsonIO.Serialize(source.Loads), "Average=False changed original loads");
            Check(apply.Params.Output[3].VolatileData.DataCount == (average ? 3 : 2) &&
                apply.Params.Output[4].VolatileData.DataCount == (average ? 3 : 2), "LoadPts/Loads output counts disagree with the selected mode");
            Check(Math.Abs(graph.Loads.Sum(l => l.Fz.Value) + 12) < 1e-9, "split changed total external force");
            CutPlanAssertions.AssertValid(graph, JsonIO.DeserializeStock(Stock()), "split reused the same stock interval");
            Check(JsonIO.Serialize(source) == original, "split mutated its input graph");
        }
        Console.WriteLine("PASS split loads: new fold point joins LoadPts/Loads only when Average=True, for short and canonical rule names");

        using (var doc = new GH_Document())
        {
            GH_Document.EnableSolutions = true; doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            var original = Source();
            var added = Solve(doc, apply, original, "Addnode", "", "A,B,C", new Point3d(1, 1, .5), true);
            string hubId = added.History[0].AddedNodeIds[0];
            Check(added.Loads.Count == 3 && added.Loads.All(l => Math.Abs(l.Fz.Value + 4) < 1e-9), "first addition did not establish three loads");
            var retained = added.Members.Where(m => m.Id != "AB").ToDictionary(m => m.Id, m => m.AssignedStockPieceId);
            var split = Solve(doc, apply, added, "Splitedge", "AB", "C", new Point3d(1, 0, .5), true);
            string foldId = split.History[1].AddedNodeIds[0];
            Check(split.Loads.Count == 4 && split.Loads.Any(l => l.NodeId == hubId) && split.Loads.Any(l => l.NodeId == foldId),
                "Addnode -> Splitedge lost one of the new load points");
            Check(split.Loads.All(l => l.HasVector && Math.Abs(l.Fz.Value + 3) < 1e-9) && Math.Abs(split.Loads.Sum(l => l.Fz.Value) + 12) < 1e-9,
                "serial operations failed to preserve 12 kN across four points");
            Check(split.History.Count == 2 && split.Revision == 2 && split.AnalysisState == "stale", "serial history/revision/analysis state lost");
            Check(split.Members.Count == 6, "serial operations lost member geometry");
            CutPlanAssertions.AssertValid(split, JsonIO.DeserializeStock(Stock()), "serial operations reused the same stock interval");
            foreach (var pair in retained)
                Check(split.Members.Single(m => m.Id == pair.Key).AssignedStockPieceId == pair.Value, "split changed an unaffected material allocation");
            Check(apply.Params.Output[3].VolatileData.DataCount == 4 && apply.Params.Output[4].VolatileData.DataCount == 4,
                "serial loads were not forwarded to downstream outputs");
        }
        Console.WriteLine("PASS split loads: Addnode -> Splitedge retains both new loaded nodes, stock assignments/history and 12 kN total");
    }
}
