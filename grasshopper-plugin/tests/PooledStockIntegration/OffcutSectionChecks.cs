using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class OffcutSectionChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("Offcut section: " + message); }

    private static BridgeGraph Graph(params double[] lengths)
    {
        var graph = new BridgeGraph { Revision = 7, AnalysisRevision = 7, AnalysisState = "current" };
        for (int i = 0; i < lengths.Length; i++)
        {
            graph.Nodes.Add(new BridgeNode { Id = "A" + i, Y = i * 2 });
            graph.Nodes.Add(new BridgeNode { Id = "B" + i, X = lengths[i], Y = i * 2 });
            graph.Members.Add(new BridgeMember { Id = "M" + i, From = "A" + i, To = "B" + i,
                Length = lengths[i], Force = 1 });
        }
        graph.Loads.Add(new BridgeLoad { Id = "original", NodeId = "A0", Fx = 0, Fy = 0, Fz = -30 });
        graph.History.Add(new GrammarRuleHistoryStep { Index = 1, RuleId = "Addnode", Revision = 7 });
        return graph;
    }

    private static StockItem Stock(double length, int count) => new StockItem {
        Id = "Reclaimed", Length = length, Count = count, Width = .1, Height = .1,
        AllowableStress = 14000, ElasticModulus = 11000000
    };

    private static BridgeGraph RunCheck(BridgeGraph input, List<StockItem> stock, Action<SectionCheckComponent> inspect = null)
    {
        using (var document = new GH_Document())
        {
            GH_Document.EnableSolutions = true; document.Enabled = true;
            var check = new SectionCheckComponent(); document.AddObject(check, false);
            ((Param_String)check.Params.Input[0]).PersistentData.Append(new GH_String(JsonIO.Serialize(input)));
            ((Param_String)check.Params.Input[1]).PersistentData.Append(new GH_String(JsonIO.Serialize(stock)));
            document.NewSolution(true);
            Check(check.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                string.Join("; ", check.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            inspect?.Invoke(check);
            var result = JsonIO.DeserializeGraph(check.Params.Output[8].VolatileData.AllData(true).Single().ToString());
            Check(result.Revision == input.Revision && result.History.Count == input.History.Count &&
                JsonIO.Serialize(result.Loads) == JsonIO.Serialize(input.Loads),
                "cut planning changed topology history, revision or external loads");
            return result;
        }
    }

    private static void ValidCuts(BridgeGraph graph, List<StockItem> stock)
    {
        var usage = StockUsage.Build(graph, stock);
        Check(usage.Members.All(m => m.State == "matched") && usage.Pieces.All(p => p.State != "conflict"),
            "valid shared cuts were not accepted by the stock preview");
        foreach (var group in graph.Members.GroupBy(m => m.AssignedStockPieceId))
        {
            var ordered = group.OrderBy(m => m.AssignedStockStart).ToList();
            Check(ordered.All(m => m.AssignedStockStart.HasValue), "cut offset was not recorded");
            double end = 0;
            foreach (var member in ordered)
            {
                Check(member.AssignedStockStart.Value >= end - 1e-8, "overlapping cuts consumed the same stock twice");
                end = member.AssignedStockStart.Value + member.Length;
            }
            var piece = usage.Pieces.Single(p => p.PieceId == group.Key);
            Check(end <= piece.Stock.Length + 1e-8, "cuts exceed the physical source length");
            Check(Math.Abs(piece.UsedLength + piece.RemainingLength - piece.Stock.Length) < 1e-8,
                "used length plus remainder does not conserve the source stock");
        }
    }

    public static void Run()
    {
        var stock = new List<StockItem> { Stock(4, 1) };
        var result = RunCheck(Graph(2.5, 1.2), stock, check => {
            Check(check.Params.Output[1].VolatileData.AllData(true).All(x => x.ToString() == "ok"),
                "one source piece was incorrectly limited to one member");
            Check(check.Params.Output[11].VolatileData.AllData(true).All(x => x.ToString().Contains("[")),
                "the member detail does not show the cut ranges");
        });
        ValidCuts(result, stock);
        Check(result.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 1 &&
            Math.Abs(StockUsage.Build(result, stock).Pieces.Single().RemainingLength - .3) < 1e-8,
            "4m did not produce 2.5m + 1.2m and a 0.3m offcut");
        Console.WriteLine("PASS offcut section: one 4m source produces 2.5m and 1.2m members with a conserved 0.3m remainder");

        var reduced = Graph(3.7,3.7,3.7,3.7,3.7,3.7,3,2.2,1.5,1.5,1.5,1.5);
        for (int i = 0; i < reduced.Members.Count; i++)
        {
            reduced.Members[i].AssignedStockId = "Reclaimed";
            reduced.Members[i].AssignedStockPieceId = "Reclaimed#" + (i + 1);
        }
        stock = new List<StockItem> { Stock(4, 11) };
        result = RunCheck(reduced, stock);
        Check(result.Members.All(m => m.CheckStatus == "ok") &&
            result.Members.All(m => m.AssignedStockPieceId != "Reclaimed#12") &&
            result.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() <= 11,
            "decreasing 12 raw pieces to 11 did not repair the plan by reusing offcuts");
        ValidCuts(result, stock);
        Console.WriteLine("PASS offcut section: reducing 12 reclaimed pieces to 11 repacks all 12 members without phantom stock or lost forces");

        stock = new List<StockItem> { Stock(10, 2) };
        result = RunCheck(Graph(6,5,3,2,2,2), stock);
        Check(result.Members.All(m => m.CheckStatus == "ok"), "bounded packing repair missed the two-bin 6/5/3/2/2/2 case");
        ValidCuts(result, stock);

        var unsafeGraph = Graph(2.5, 1.2);
        unsafeGraph.Members.ForEach(m => m.Force = 100);
        var weak = Stock(4, 1); weak.Width = weak.Height = .01;
        result = RunCheck(unsafeGraph, new List<StockItem> { weak });
        Check(result.Members.All(m => m.CheckStatus == "overStressed" && m.Status == "unsafe"),
            "shared cuts concealed an unsafe cross section");
        Console.WriteLine("PASS offcut section: packing repairs greedy dead ends while every cut retains its member-specific section check");

        result = RunCheck(Graph(3), new List<StockItem> { Stock(2, 2) });
        Check(result.Members.Single().CheckStatus == "tooLong" && result.Members.Single().AssignedStockPieceId == null,
            "separate short offcuts were silently spliced into a longer member");
        result = RunCheck(Graph(2.5,2), new List<StockItem> { Stock(4, 1) });
        Check(result.Members.Count(m => m.AssignedStockPieceId != null) == 1 &&
            result.Members.Any(m => m.CheckStatus == "insufficientInventory"), "overfull stock was accepted");
        Console.WriteLine("PASS offcut section: separate short pieces cannot be joined and insufficient physical capacity remains unresolved");
    }
}
