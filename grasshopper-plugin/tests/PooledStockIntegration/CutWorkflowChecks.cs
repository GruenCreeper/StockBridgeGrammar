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

internal static class CutWorkflowChecks
{
    private static void Assert(bool value, string message)
    { if (!value) throw new Exception("Cut workflow: " + message); }

    private static void Text(GH_Component component, int port, string value)
    {
        var input = (Param_String)component.Params.Input[port];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_String(value)); input.ExpireSolution(false);
    }
    private static void Point(GH_Component component, double z)
    {
        var input = (Param_Point)component.Params.Input[5];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_Point(new Point3d(1, 1, z))); input.ExpireSolution(false);
    }
    private static void Radius(GH_Component component, double value)
    {
        var input = (Param_Number)component.Params.Input[6];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_Number(value)); input.ExpireSolution(false);
    }
    private static string Output(GH_Component component, int port) => component.Params.Output[port].VolatileData.AllData(true).Single().ToString();
    private static string ReportStatus(GH_Component component) => component.Params.Output[7].VolatileData.AllData(true).First().ToString();
    private static void NoErrors(GH_Component component) => Assert(component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
        string.Join("; ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));

    public static void Run()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var source = new BridgeGraph {
                Nodes = new List<BridgeNode> { new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 }, new BridgeNode { Id = "C", Y = 2 } },
                Loads = new List<BridgeLoad> {
                    new BridgeLoad { Id = "LA", NodeId = "A", Fx = 0, Fy = 0, Fz = -6 },
                    new BridgeLoad { Id = "LB", NodeId = "B", X = 2, Fx = 0, Fy = 0, Fz = -6 }
                }
            };
            var stock = new List<StockItem> { new StockItem { Id = "S", Length = 3.5, Width = .1, Height = .15, Count = 3 } };
            var apply = new ApplyGrammarRuleComponent();
            var preview = new StockPreviewComponent();
            doc.AddObject(apply, false); doc.AddObject(preview, false);
            Text(apply, 0, JsonIO.Serialize(source)); Text(apply, 2, "Addnode"); Text(apply, 1, JsonIO.Serialize(stock));
            foreach (var id in new[] { "A", "B", "C" }) ((Param_String)apply.Params.Input[4]).PersistentData.Append(new GH_String(id));
            Point(apply, .5); Radius(apply, 1);
            Text(preview, 1, JsonIO.Serialize(stock)); preview.Params.Input[0].AddSource(apply.Params.Output[0]);
            doc.NewSolution(true); NoErrors(apply); NoErrors(preview);
            var optimized = JsonIO.DeserializeGraph(Output(apply, 0));
            var selected = optimized.Nodes.Last();
            double offset = Math.Sqrt(Math.Pow(selected.X - 1, 2) + Math.Pow(selected.Y - 1, 2) + Math.Pow(selected.Z - .5, 2));
            Assert(ReportStatus(apply) == "Applied" && offset > 0 && offset <= 1 + 1e-9 &&
                optimized.Members.Sum(m => m.Length) < 4.5 &&
                optimized.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() <= 2,
                "positive radius did not improve a feasible centre within the allowed sphere");
            Assert(apply.Params.Output[7].VolatileData.AllData(true).Any(x => x.ToString().Contains("offset from P=")),
                "the active search did not report its actual displacement");
            Assert(optimized.Loads.Any(l => l.NodeId == selected.Id && Math.Abs(l.X - selected.X) < 1e-9 &&
                Math.Abs(l.Y - selected.Y) < 1e-9 && Math.Abs(l.Z - selected.Z) < 1e-9),
                "the new load did not follow the optimized node");
            Console.WriteLine("PASS active search: Addnode improves a feasible centre, reports displacement and moves the load with it");

            // Replay with P fixed to check the exact 1.5 m cuts and their serial reuse.
            Radius(apply, 0); apply.ExpireSolution(false);
            doc.NewSolution(true); NoErrors(apply); NoErrors(preview);
            var first = JsonIO.DeserializeGraph(Output(apply, 0));
            Assert(ReportStatus(apply) == "Applied" && first.Nodes.Count == 4 && first.Members.Count == 3, "fixed P did not resolve the multi-cut case");
            Assert(first.Members.All(m => Math.Abs(m.Length - 1.5) < 1e-9 && m.Waste.HasValue && m.Waste >= 0 && m.AssignedStockStart.HasValue),
                "member cut lengths, source offsets and remaining capacity were not written to Graph");
            Assert(first.Loads.Count == 3 && first.Loads.All(l => l.HasVector && Math.Abs(l.Fz.Value + 4) < 1e-9), "cutting changed total external load or omitted the new load point");
            Assert(first.History.Count == 1 && first.History[0].ParamsJson.Contains("allowCutting"), "actual cut mode was not recorded in cumulative history");
            var usage = StockUsage.Build(first, stock);
            Assert(usage.Pieces.Count(p => p.State == "cut") == 2 && usage.Pieces.Count(p => p.State == "available") == 1,
                "three short cuts did not share the minimum two raw pieces");
            Assert(usage.Members.All(m => m.State == "matched") && Math.Abs(usage.Pieces.Sum(p => p.UsedLength) - 4.5) < 1e-9,
                "shared-piece allocation lost a cut or created a conflict");
            foreach (var piece in usage.Pieces)
                Assert(Math.Abs(piece.Cuts.Sum(c => c.Length) + piece.RemainingSegments.Sum(s => s.Length) - piece.Stock.Length) < 1e-9 &&
                    Math.Abs(piece.UsedLength + piece.RemainingLength - piece.Stock.Length) < 1e-9,
                    "usage ledger lost disjoint cut/offcut conservation");
            Assert(preview.Params.Output[3].VolatileData.DataCount == 3 && preview.Params.Output[4].VolatileData.DataCount == 0,
                "Stock Preview did not match all cut members");
            var ledger = preview.Params.Output[0].VolatileData.AllData(true).Where(x => x != null).Select(x => x.ToString()).ToList();
            Assert(ledger.Count(x => x.Contains("cuts:") && x.Contains("reusable offcut")) == 2,
                "Stock Preview omitted shared cut ranges and reusable remaining lengths");
            Console.WriteLine("PASS cut workflow: three 1.5 m members share two 3.5 m raw pieces; cut offsets, reusable offcuts, preview and loads agree");

            var allocated = first.Members.ToDictionary(m => m.Id, m => Tuple.Create(m.AssignedStockPieceId, m.AssignedStockStart));
            Text(apply, 0, JsonIO.Serialize(first)); Point(apply, -.5); Radius(apply, 0); apply.ExpireSolution(false);
            doc.NewSolution(true); NoErrors(apply); NoErrors(preview);
            var second = JsonIO.DeserializeGraph(Output(apply, 0));
            Assert(ReportStatus(apply) == "Applied" && second.History.Count == 2 && second.Loads.Count == 4 &&
                second.Loads.All(l => l.HasVector && Math.Abs(l.Fz.Value + 3) < 1e-9), "serial cut operation lost history or conserved load distribution");
            Assert(second.Members.Select(m => m.AssignedStockPieceId).Distinct().Count() == 3, "serial cut did not reuse adequate offcuts before opening the third raw piece");
            foreach (var pair in allocated)
            {
                var member = second.Members.Single(m => m.Id == pair.Key);
                Assert(member.AssignedStockPieceId == pair.Value.Item1 && member.AssignedStockStart == pair.Value.Item2,
                    "serial cut replaced an earlier valid cut allocation");
            }
            var used = StockUsage.Build(second, stock);
            Assert(used.Members.All(m => m.State == "matched") && used.Pieces.All(p => p.State == "cut") &&
                Math.Abs(used.Pieces.Sum(p => p.UsedLength) - 9) < 1e-9 && Math.Abs(used.Pieces.Sum(p => p.RemainingLength) - 1.5) < 1e-9,
                "serial ledger does not conserve six member cuts in three raw pieces");
            Console.WriteLine("PASS cut workflow: serial additions reuse offcuts for six members from three raw pieces while preserving history and 12 kN load");

            Text(apply, 0, JsonIO.Serialize(second)); Point(apply, .8); Radius(apply, .1); apply.ExpireSolution(false);
            doc.NewSolution(true); NoErrors(apply);
            Assert(ReportStatus(apply) == "Rejected" && Output(apply, 0) == JsonIO.Serialize(second), "exhausted cut inventory changed the graph");
            Assert(apply.Params.Output[1].VolatileData.DataCount == 6 && apply.Params.Output[3].VolatileData.DataCount == 4,
                "cut refusal dropped downstream structure/load outputs");
            Console.WriteLine("PASS cut workflow: a further addition refuses when no remaining continuous interval is long enough, preserving all prior cuts and loads");
        }
    }
}
