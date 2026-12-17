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

internal static class ApplyWorkflowChecks
{
    private sealed class Output
    {
        public BridgeGraph Graph;
        public string Status;
        public int Lines, Points, LoadPoints, LoadVectors, History;
        public string Notes;
    }

    private static void Assert(bool value, string message)
    { if (!value) throw new Exception(message); }

    private static BridgeGraph Initial()
    {
        var graph = new BridgeGraph();
        graph.Nodes.AddRange(new[] {
            new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 }, new BridgeNode { Id = "C", Y = 2 }
        });
        graph.Loads.AddRange(new[] {
            new BridgeLoad { Id = "LA", NodeId = "A", Fx = 0, Fy = 0, Fz = -6 },
            new BridgeLoad { Id = "LB", NodeId = "B", X = 2, Fx = 0, Fy = 0, Fz = -6 }
        });
        return graph;
    }

    private static Output Solve(BridgeGraph graph, string rule, double height, bool average = true, int stockCount = 6, bool badTarget = false)
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent();
            doc.AddObject(apply, false);
            Assert(apply.Params.Input.Count == 8 && apply.Params.Output.Count == 10, "Apply workflow ports missing");
            ((Param_String)apply.Params.Input[0]).PersistentData.Append(new GH_String(JsonIO.Serialize(graph)));
            if (rule != null) ((Param_String)apply.Params.Input[2]).PersistentData.Append(new GH_String(rule));
            ((Param_String)apply.Params.Input[1]).PersistentData.Clear();
            ((Param_String)apply.Params.Input[1]).PersistentData.Append(new GH_String(JsonIO.Serialize(new StockItem {
                Id = "S", Length = 2, Width = .1, Height = .1, Count = stockCount
            })));
            foreach (var id in new[] { "A", "B", badTarget ? "absent" : "C" })
                ((Param_String)apply.Params.Input[4]).PersistentData.Append(new GH_String(id));
            ((Param_Point)apply.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1, 1, height)));
            ((Param_Number)apply.Params.Input[6]).PersistentData.Clear();
            ((Param_Number)apply.Params.Input[6]).PersistentData.Append(new GH_Number(0));
            ((Param_Boolean)apply.Params.Input[7]).PersistentData.Clear();
            ((Param_Boolean)apply.Params.Input[7]).PersistentData.Append(new GH_Boolean(average));
            doc.NewSolution(true);
            var errors = string.Join("; ", apply.RuntimeMessages(GH_RuntimeMessageLevel.Error));
            Assert(errors.Length == 0, "Unexpected GH error: " + errors);
            string json = apply.Params.Output[0].VolatileData.AllData(true).Single().ToString();
            return new Output {
                Graph = JsonIO.DeserializeGraph(json), Status = apply.Params.Output[7].VolatileData.AllData(true).First().ToString(),
                Lines = apply.Params.Output[1].VolatileData.DataCount,
                Points = apply.Params.Output[2].VolatileData.DataCount,
                LoadPoints = apply.Params.Output[3].VolatileData.DataCount,
                LoadVectors = apply.Params.Output[4].VolatileData.DataCount,
                History = apply.Params.Output[6].VolatileData.DataCount,
                Notes = string.Join("; ", apply.Params.Output[7].VolatileData.AllData(true).Where(x => x != null))
            };
        }
    }

    public static void Run()
    {
        double h = Math.Sqrt(2);
        var source = Initial();
        string before = JsonIO.Serialize(source);
        var first = Solve(source, "Addnode", h);
        Assert(first.Status == "Applied" && first.Graph.Nodes.Count == 4 && first.Graph.Members.Count == 3, "New NodeIDs/P inputs did not create one spatial node");
        Assert(first.LoadPoints == 3 && first.LoadVectors == 3, "New load point/vector outputs are not aligned");
        Assert(first.Graph.Loads.All(l => l.Fz.HasValue && Math.Abs(l.Fz.Value + 4) < 1e-10), "12 kN was not divided across three points");
        Assert(first.Graph.AnalysisState == "stale" && first.Graph.Revision == 1 && first.History == 1, "Apply did not update graph lifecycle");
        Assert(JsonIO.Serialize(source) == before, "Apply changed its input graph");
        var second = Solve(first.Graph, "Addnode", -h);
        Assert(second.Status == "Applied" && second.LoadPoints == 4 && second.History == 2, "Serial Apply lost loads or history");
        Assert(second.Graph.Loads.All(l => Math.Abs(l.Fz.Value + 3) < 1e-10), "Second Apply changed total load or divided by wrong count");
        Assert(second.Graph.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 6, "Serial Apply reused physical material");
        var usage = StockUsage.Build(second.Graph, new List<StockItem> {
            new StockItem { Id = "S", Length = 2, Width = .1, Height = .1, Count = 6 }
        });
        Assert(usage.Members.All(m => m.State == "matched") && usage.Pieces.All(p => p.State == "full") &&
            Math.Abs(usage.Pieces.Sum(p => p.UsedLength) - 12) < 1e-9 && usage.Pieces.Sum(p => p.RemainingLength) == 0,
            "Exact full-length serial allocations failed the cut-interval conservation check");
        Console.WriteLine("PASS Apply workflow: NodeIDs/P, new load points, conserved 12/3 then 12/4, serial history and unique pieces");

        var none = Solve(first.Graph, null, h);
        Assert(none.Status == "No change" && none.Lines == 3 && none.Points == 4 && none.LoadPoints == 3 && none.LoadVectors == 3 && none.History == 1,
            "Empty Rule interrupted downstream geometry/load data");
        Assert(JsonIO.Serialize(none.Graph) == JsonIO.Serialize(first.Graph), "No-op modified Graph");
        var bad = Solve(first.Graph, "Addnode", -h, badTarget: true);
        Assert(bad.Status == "Rejected" && bad.Lines == 3 && bad.LoadPoints == 3 && bad.History == 1, "Invalid target dropped previous outputs");
        Assert(JsonIO.Serialize(bad.Graph) == JsonIO.Serialize(first.Graph), "Rejected operation modified Graph");
        var exhausted = Solve(first.Graph, "Addnode", -h, stockCount: 3);
        Assert(exhausted.Status == "Rejected" && JsonIO.Serialize(exhausted.Graph) == JsonIO.Serialize(first.Graph), "Exhausted stock did not pass original graph through");
        Console.WriteLine("PASS Apply workflow: empty rule, bad target and exhausted stock preserve all valid outputs");

        var keep = Solve(source, "Addnode", h, average: false);
        Assert(keep.Status == "Applied" && keep.Graph.Loads.Count == 2 && keep.LoadPoints == 2 && keep.LoadVectors == 2,
            "Average=False changed the original load-point set");
        Assert(keep.Graph.Loads.All(l => l.HasVector && l.Fz == -6) && JsonIO.Serialize(keep.Graph.Loads) == JsonIO.Serialize(source.Loads),
            "Average=False changed existing loads");
        var unknown = Initial(); unknown.Loads[0].Fz = null;
        var missing = Solve(unknown, "Addnode", h);
        Assert(missing.Status == "Applied" && missing.Graph.Loads.Count == 3 && !missing.Graph.Loads.Last().HasVector, "Incomplete total produced a fabricated average");
        Assert(missing.Notes.Contains("missing") || missing.Notes.Contains("incomplete"), "Missing total was not diagnosed");
        Console.WriteLine("PASS Apply workflow: missing load vectors stay unknown and Average=False preserves the original load set and vectors");
    }
}
