using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class DiagramChecks
{
    public static void Run()
    {
        using (var doc = new GH_Document())
        {
            var view = Create(doc, Graph());
            doc.NewSolution(true);
            NoErrors(view);
            Check(view.Params.Output[0].VolatileData.DataCount == 1 && view.Params.Output[2].VolatileData.DataCount == 2, "legacy geometry outputs changed");
            Check(view.Params.Output[4].VolatileData.DataCount == 1 && view.Params.Output[5].VolatileData.DataCount == 2, "known/unknown external loads are not distinguished");
            var line = view.Params.Output[4].VolatileData.AllData(true).Cast<GH_Line>().Single().Value;
            Check(line.From.Z > line.To.Z && line.To.DistanceTo(Point3d.Origin) < 1e-8, "load arrow direction or application point is wrong");
            Check(Lines(view).Single().thickness > 2, "current force does not vary line thickness");
            Check(Labels(view).Any(x => x.txt.StartsWith("M | -12")), "current signed force label missing");
            foreach (int port in new[] { 2, 3, 6, 7, 8, 9 }) Bool(view, port, false);
            view.ExpireSolution(false); doc.NewSolution(true); NoErrors(view);
            Check(Lines(view).Count == 0 && Labels(view).Count == 0 && CacheCount(view, "_points") == 0 && CacheCount(view, "_arrows") == 0, "display toggles left diagram geometry visible");
            Check(view.Params.Output[0].VolatileData.DataCount == 1 && view.Params.Output[4].VolatileData.DataCount == 1 && view.Params.Output[5].VolatileData.DataCount == 2, "display toggles removed downstream geometry outputs");
            Console.WriteLine("PASS diagram displays graph loads and preserves geometry with all six displays off");
        }
        using (var doc = new GH_Document())
        {
            var graph = Graph(); graph.AnalysisState = "stale";
            var view = Create(doc, graph); doc.NewSolution(true); NoErrors(view);
            Check(Lines(view).Single().thickness == 2, "stale force changed line thickness");
            Check(Labels(view).Any(x => x.txt == "M") && !Labels(view).Any(x => x.txt.StartsWith("M |")), "stale member force was shown as current");
            Check(view.Params.Output[7].VolatileData.AllData(true).Any(x => x.ToString().Contains("stale")), "stale analysis state not reported");
            Check(view.Params.Output[4].VolatileData.DataCount == 1, "stale member analysis incorrectly hid the real external load");
            Text(view, "invalid json"); view.ExpireSolution(false); doc.NewSolution(true);
            Check(Lines(view).Count == 0 && Labels(view).Count == 0 && CacheCount(view, "_arrows") == 0, "invalid input retained the previous diagram");
            Console.WriteLine("PASS diagram withholds stale member forces and clears invalid previews");
        }
        foreach (double magnitude in new[] { 0.0, 1e-14, 1e-8 })
        using (var doc = new GH_Document())
        {
            var graph = Graph();
            graph.Loads[0].Fz = -magnitude;
            graph.Loads[1].Fx = 0; graph.Loads[1].Fy = 0; graph.Loads[1].Fz = magnitude;
            var view = Create(doc, graph); doc.NewSolution(true); NoErrors(view);
            Check(view.Params.Output[5].VolatileData.DataCount == 2 &&
                view.Params.Output[6].VolatileData.DataCount == 2, "zero/near-zero forces lost their load points or identities");
            Check(view.Params.Output[4].VolatileData.DataCount == (magnitude > 1e-12 ? 2 : 0),
                "zero force created a degenerate arrow or a representable small force was discarded");
            Check(view.Params.Output[4].VolatileData.AllData(true).Cast<GH_Line>().All(l =>
                l.Value.IsValid && l.Value.From.IsValid && l.Value.To.IsValid),
                "zero/near-zero load scaling generated invalid line endpoints");
            Check(view.ClippingBox.IsValid && Labels(view).All(label => label.pt.IsValid &&
                !label.txt.Contains("NaN") && !label.txt.Contains("Infinity") && !label.txt.Contains("load unknown")),
                "known zero/near-zero loads generated invalid bounds, labels or unknown vectors");
        }
        Console.WriteLine("PASS diagram: exact zero and near-zero known forces retain valid points, finite labels/bounds and nondegenerate arrows");
    }

    private static BridgeGraph Graph() => new BridgeGraph {
        Revision = 2, AnalysisRevision = 2, AnalysisState = "current",
        Nodes = new List<BridgeNode> { new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 } },
        Members = new List<BridgeMember> { new BridgeMember { Id = "M", From = "A", To = "B", Length = 2, Force = -12 } },
        Loads = new List<BridgeLoad> {
            new BridgeLoad { Id = "F1", NodeId = "A", Fx = 0, Fy = 0, Fz = -10 },
            new BridgeLoad { Id = "F2", NodeId = "B", X = 2 }
        }
    };
    private static GraphLabelComponent Create(GH_Document doc, BridgeGraph graph)
    {
        doc.Enabled = true;
        var view = new GraphLabelComponent(); doc.AddObject(view, false); Text(view, JsonIO.Serialize(graph)); return view;
    }
    private static void Text(GraphLabelComponent view, string value)
    {
        var input = (Param_String)view.Params.Input[0]; input.PersistentData.Clear(); input.PersistentData.Append(new GH_String(value)); input.ExpireSolution(false);
    }
    private static void Bool(GraphLabelComponent view, int port, bool value)
    {
        var input = (Param_Boolean)view.Params.Input[port]; input.PersistentData.Clear(); input.PersistentData.Append(new GH_Boolean(value)); input.ExpireSolution(false);
    }
    private static List<(Line line, Color color, int thickness)> Lines(GraphLabelComponent view) =>
        (List<(Line, Color, int)>)typeof(GraphLabelComponent).GetField("_lines", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
    private static List<(Point3d pt, string txt, Color col)> Labels(GraphLabelComponent view) =>
        (List<(Point3d, string, Color)>)typeof(GraphLabelComponent).GetField("_labels", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
    private static int CacheCount(GraphLabelComponent view, string name) =>
        ((System.Collections.ICollection)typeof(GraphLabelComponent).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view)).Count;
    private static void NoErrors(GraphLabelComponent view) => Check(view.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
        string.Join("; ", view.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
    private static void Check(bool value, string message) { if (!value) throw new Exception("Diagrams: " + message); }
}
