using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class StockPreviewChecks
{
    private const string Stock = "{\"id\":\"S\",\"length\":5,\"width\":0.1,\"height\":0.2,\"count\":3}";
    private const string OtherStock = "{\"id\":\"T\",\"length\":4,\"width\":0.15,\"height\":0.25,\"count\":1}";

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("Stock Preview: " + message);
    }

    private static List<(Mesh mesh, Color color, bool inventory, bool visible)> Meshes(StockPreviewComponent component) =>
        (List<(Mesh mesh, Color color, bool inventory, bool visible)>)typeof(StockPreviewComponent)
            .GetField("_meshes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(component);

    private static List<(Line line, Color color, bool dashed)> Lines(StockPreviewComponent component) =>
        (List<(Line line, Color color, bool dashed)>)typeof(StockPreviewComponent)
            .GetField("_lines", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(component);

    private static void Text(StockPreviewComponent component, int index, string value)
    {
        var input = (Param_String)component.Params.Input[index];
        input.PersistentData.Clear();
        if (value != null) input.PersistentData.Append(new GH_String(value));
        input.ExpireSolution(false);
    }

    private static void Bool(StockPreviewComponent component, int index, bool value)
    {
        var input = (Param_Boolean)component.Params.Input[index];
        input.PersistentData.Clear();
        input.PersistentData.Append(new GH_Boolean(value));
    }

    private static string Output(StockPreviewComponent component, int index) =>
        component.Params.Output[index].VolatileData.AllData(true).Single().ToString();

    private static string Graph()
    {
        var graph = new BridgeGraph();
        double[] lengths = { 5, 3, 6 };
        for (int i = 0; i < lengths.Length; i++)
        {
            graph.Nodes.Add(new BridgeNode { Id = "A" + i, Y = i });
            graph.Nodes.Add(new BridgeNode { Id = "B" + i, X = lengths[i], Y = i });
            graph.Members.Add(new BridgeMember
            {
                Id = "M" + i, From = "A" + i, To = "B" + i, Length = lengths[i],
                AssignedStockId = i < 2 ? "S" : null,
                AssignedStockPieceId = i < 2 ? "S#" + (i + 1) : null,
                Status = i < 2 ? "ok" : "unresolved"
            });
        }
        return JsonIO.Serialize(graph);
    }

    private static StockPreviewComponent Preview(GH_Document doc, bool graph = true)
    {
        doc.Enabled = true;
        var preview = new StockPreviewComponent();
        doc.AddObject(preview, false);
        if (graph) Text(preview, 0, Graph());
        var stock = (Param_String)preview.Params.Input[1];
        stock.PersistentData.Append(new GH_String(Stock), new GH_Path(0, 0));
        stock.PersistentData.Append(new GH_String("[" + OtherStock + "]"), new GH_Path(0, 1));
        return preview;
    }

    private static void NoErrors(StockPreviewComponent preview) =>
        Assert(preview.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
            string.Join("; ", preview.RuntimeMessages(GH_RuntimeMessageLevel.Error)));

    private static bool NativeMeshesAvailable()
    {
        try
        {
            using (var mesh = StockPreviewComponent.Beam(new Line(Point3d.Origin, new Point3d(5, 0, 0)), 0.1, 0.2))
                if (mesh != null && mesh.IsValid) return true;
        }
        catch (System.Runtime.InteropServices.SEHException) { }
        Console.WriteLine("SKIP Stock Preview mesh checks: native Rhino mesh construction is unavailable in this headless host");
        return false;
    }

    public static void Run()
    {
        bool native = NativeMeshesAvailable();
        SharedCutPlan(native);
        using (var doc = new GH_Document())
        {
            var preview = Preview(doc, false);
            doc.NewSolution(true);
            NoErrors(preview);
            Assert(preview.Params.Input[1].Access == GH_ParamAccess.tree, "Inventory input must pool all branches");
            Assert(preview.Params.Output[0].VolatileData.DataCount == 4, "Inventory-only ledger must have four physical pieces");
            Assert(preview.Params.Output[2].VolatileData.DataCount == 1, "Inventory branches duplicated the snapshot");
            Assert(preview.Params.Output[3].VolatileData.DataCount == 0 && preview.Params.Output[4].VolatileData.DataCount == 0, "Inventory-only mode invented structural geometry");
            Assert(!preview.StockOnStructure && !preview.HasVisibilityInput, "Default component should use its OFF canvas button");
            preview.Attributes.Pivot = new PointF(150, 110);
            preview.Attributes.ExpireLayout(); preview.Attributes.PerformLayout();
            var button = (RectangleF)preview.Attributes.GetType().GetField("_button", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(preview.Attributes);
            Assert(button.Width > 0 && button.Height > 0, "Canvas toggle has no clickable area");
            Assert(preview.Params.Input.Concat(preview.Params.Output).All(p => !button.IntersectsWith(p.Attributes.Bounds)),
                "Canvas toggle overlaps an input or output label");
            if (native) Assert(Meshes(preview).Count == 4 && Meshes(preview).All(x => x.inventory && x.visible), "Available inventory layout missing");
            Console.WriteLine("PASS Stock Preview inventory-only mode and pooled inventory branches");
        }

        using (var doc = new GH_Document())
        {
            var preview = Preview(doc);
            Bool(preview, 3, false); Bool(preview, 6, false);
            doc.NewSolution(true);
            NoErrors(preview);
            string snapshot = Output(preview, 2);
            Assert(preview.Params.Output[0].VolatileData.DataCount == 4, "Physical ledger count incorrect");
            Assert(preview.Params.Output[4].VolatileData.DataCount == 1, "Missing member geometry incorrect");
            Assert(Lines(preview).Count == 3 && Lines(preview).All(x => !x.dashed), "OFF should preserve all original solid wireframe lines");
            Assert(Meshes(preview).All(x => !x.visible), "OFF with inventory hidden left solid meshes visible");
            if (native)
            {
                Assert(preview.Params.Output[3].VolatileData.DataCount == 2, "Matched stock output must exist with display OFF");
                Assert(preview.Params.Output[5].VolatileData.DataCount == 5, "Cut inventory should produce two segments plus three whole pieces");
                Assert(preview.Params.Output[6].VolatileData.DataCount == 5, "Inventory color alignment lost");
                double totalLength = preview.Params.Output[5].VolatileData.AllData(true).Cast<GH_Mesh>()
                    .Sum(x => { var box = x.Value.GetBoundingBox(false); return box.Max.X - box.Min.X; });
                Assert(Math.Abs(totalLength - 19) < 1e-6, "Used segments plus offcuts must conserve total stock length");
            }
            preview.ToggleStockDisplay();
            doc.NewSolution(false);
            NoErrors(preview);
            Assert(preview.StockOnStructure, "Canvas button did not enable stock solids");
            Assert(snapshot == Output(preview, 2), "Display toggle changed assignment data");
            if (native)
            {
                Assert(Meshes(preview).Count(x => !x.inventory && x.visible) == 2, "ON did not show two fitted stock solids");
                Assert(Lines(preview).Count == 1 && Lines(preview)[0].dashed, "Unmet member should remain visible as patterned problem line");
            }
            var saved = new GH_IO.Serialization.GH_LooseChunk("stock-preview");
            Assert(preview.Write(saved), "Could not serialize display switch");
            var restored = new StockPreviewComponent();
            Assert(restored.Read(saved), "Could not deserialize display switch");
            var roundtrip = new GH_IO.Serialization.GH_LooseChunk("stock-preview-roundtrip");
            Assert(restored.Write(roundtrip) && roundtrip.GetBoolean("ShowStockOnStructure"), "ON state did not survive save/load");
            preview.ToggleStockDisplay(); doc.NewSolution(false);
            Assert(!preview.StockOnStructure && Meshes(preview).All(x => !x.visible), "Second click did not restore wireframe");
            Console.WriteLine("PASS Stock Preview toggle, conserved cut/offcut geometry, missing lines and saved switch");

            Text(preview, 0, "{ bad json");
            preview.ExpireSolution(false); doc.NewSolution(false);
            Assert(preview.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0, "Invalid graph should report an error");
            Assert(Meshes(preview).Count == 0 && Lines(preview).Count == 0 && !preview.ClippingBox.IsValid, "Invalid graph retained stale scene geometry");
            Text(preview, 0, Graph()); preview.ExpireSolution(false); doc.NewSolution(false);
            NoErrors(preview);
            Text(preview, 1, null); preview.ExpireSolution(false); doc.NewSolution(false);
            Assert(Meshes(preview).Count == 0 && Lines(preview).Count == 0, "Missing required inventory retained stale scene geometry");
            Console.WriteLine("PASS Stock Preview cache cleared on invalid graph and removed required inventory");
        }

        using (var doc = new GH_Document())
        {
            var preview = Preview(doc);
            Bool(preview, 3, false); Bool(preview, 6, false);
            var visible = new Param_Boolean();
            visible.PersistentData.Append(new GH_Boolean(true));
            doc.AddObject(visible, false);
            preview.Params.Input[2].AddSource(visible);
            doc.NewSolution(true);
            NoErrors(preview);
            Assert(preview.HasVisibilityInput && preview.StockOnStructure, "Wired visibility input did not override canvas button");
            preview.ToggleStockDisplay(); doc.NewSolution(false);
            Assert(preview.StockOnStructure, "Canvas click overrode wired V input");
            visible.PersistentData.Clear(); visible.PersistentData.Append(new GH_Boolean(false));
            visible.ExpireSolution(false); doc.NewSolution(false);
            Assert(!preview.StockOnStructure && Meshes(preview).All(x => !x.visible), "Live visibility toggle failed to restore wireframe");
            Console.WriteLine("PASS Stock Preview wired Boolean Toggle takes precedence and updates live");
        }

        if (native)
        {
            foreach (var end in new[] { new Point3d(0, 0, 5), new Point3d(3, 0, 4) })
            using (var mesh = StockPreviewComponent.Beam(new Line(Point3d.Origin, end), 0.1, 0.2))
            {
                Assert(mesh != null && mesh.IsValid && mesh.IsClosed, "Vertical/sloped stock box is invalid or open");
                var direction = new Vector3d(end); direction.Unitize();
                var projections = mesh.Vertices.Select(v => new Vector3d(v.X, v.Y, v.Z) * direction).ToArray();
                Assert(Math.Abs(projections.Max() - projections.Min() - 5) < 1e-5, "Oriented stock does not span the member axis");
            }
            Assert(StockPreviewComponent.Beam(new Line(Point3d.Origin, new Point3d(3, 0, 0)), 0, 0.2) == null, "Missing section width produced invented solid geometry");
            Console.WriteLine("PASS Stock Preview stock sections on vertical and sloped members");
        }
    }

    private static void SharedCutPlan(bool native)
    {
        using (var doc = new GH_Document())
        {
            var preview = Preview(doc, false);
            var graph = new BridgeGraph { Revision = 1, AnalysisRevision = 1, AnalysisState = "current" };
            double[] lengths = { 2.5, 1.2 };
            for (int i = 0; i < lengths.Length; i++)
            {
                graph.Nodes.Add(new BridgeNode { Id = "A" + i, Y = i });
                graph.Nodes.Add(new BridgeNode { Id = "B" + i, X = lengths[i], Y = i });
                graph.Members.Add(new BridgeMember { Id = "M" + i, From = "A" + i, To = "B" + i,
                    Length = lengths[i], AssignedStockId = "S", AssignedStockPieceId = "S#1",
                    AssignedStockStart = i == 0 ? 0 : 2.5, Status = i == 0 ? "ok" : "unsafe",
                    CheckRevision = 1, CheckStatus = i == 0 ? "ok" : "overStressed" });
            }
            Text(preview, 0, JsonIO.Serialize(graph));
            Text(preview, 1, "{\"id\":\"S\",\"length\":4,\"width\":0.1,\"height\":0.2,\"count\":1}");
            ((Param_Point)preview.Params.Input[4]).PersistentData.Append(new GH_Point(Point3d.Origin));
            Bool(preview, 2, true);
            doc.NewSolution(true);
            NoErrors(preview);
            Assert(preview.Params.Output[0].VolatileData.DataCount == 1, "Two cuts were counted as two physical stock pieces");
            Assert(preview.Params.Output[4].VolatileData.DataCount == 0, "Valid shared cuts were reported missing or conflicting");
            string ledger = Output(preview, 0);
            Assert(ledger.Contains("M0 [0, 2.5]") && ledger.Contains("M1 [2.5, 3.7]") && ledger.Contains("reusable offcut 0.3"),
                "Piece ledger omitted cut ownership, offsets or the reusable remainder");
            Assert(Output(preview, 2).Contains("RemainingSegments"), "Multi-cut usage JSON did not serialize its remaining intervals");
            if (native)
            {
                Assert(preview.Params.Output[3].VolatileData.DataCount == 2 && preview.Params.Output[5].VolatileData.DataCount == 3,
                    "Shared raw piece must produce two structural beams and three inventory segments");
                var segments = Meshes(preview).Where(m => m.inventory).ToList();
                Assert(segments.Count == 3 && segments[0].color == Color.FromArgb(46,132,213) &&
                    segments[1].color == Color.FromArgb(214,68,75) && segments[2].color == Color.FromArgb(230,166,48),
                    "Safe cut, unsafe cut and reusable remainder lost their individual colors");
                var structural = Meshes(preview).Where(m => !m.inventory).ToList();
                Assert(structural.Count(m => m.color == Color.FromArgb(214,68,75)) == 1,
                    "One unsafe member colored all members from its shared parent piece red");
                double total = segments.Sum(m => { var box = m.mesh.GetBoundingBox(false); return box.Max.X - box.Min.X; });
                Assert(Math.Abs(total - 4) < 1e-6, "Multi-cut inventory meshes do not conserve the raw piece's length");
            }
            graph.Members[1].AssignedStockStart = 2;
            Text(preview, 0, JsonIO.Serialize(graph)); preview.ExpireSolution(false); doc.NewSolution(true);
            NoErrors(preview);
            Assert(preview.Params.Output[4].VolatileData.DataCount == 2 && preview.Params.Output[3].VolatileData.DataCount == 0,
                "Overlapping cuts retained old matched structural meshes");
            if (native) Assert(Meshes(preview).Count(m => m.inventory) == 1 && Meshes(preview).All(m => m.inventory),
                "Invalid cut plan retained stale shared segments or structural solids");
            Console.WriteLine("PASS Stock Preview shared cuts: per-member offsets/colors, reusable remainder and conserved raw length; overlaps clear the old matched preview");
        }
    }
}
