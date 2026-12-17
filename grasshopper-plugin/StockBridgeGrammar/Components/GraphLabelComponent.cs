using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using Grasshopper.Kernel;
using Rhino.Geometry;
using Rhino.Display;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

namespace StockBridgeGrammar.Components
{
    // One graph drives the form diagram, external loads and selectable IDs.
    public class GraphLabelComponent : GH_Component
    {
        public GraphLabelComponent()
          : base(
                "StockBridge Visualize Diagrams",
                "SBDiagrams",
                "Display the graph's edges, nodes and external loads. Toggle lines, points " +
                "and labels independently; current signed member forces can control line thickness. " +
                "Stale analysis is never displayed as current force data.",
                "StockBridge", "5. Decode")
        {
        }

        public override Guid ComponentGuid =>
            new Guid("12345678-ffff-ffff-ffff-f00000000015");
        protected override Bitmap Icon => IconFactory.Decode;
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private readonly List<(Point3d pt, string txt, Color col)> _labels = new List<(Point3d, string, Color)>();
        private readonly List<(Line line, Color color, int thickness)> _lines = new List<(Line, Color, int)>();
        private readonly List<(Line line, Color color)> _arrows = new List<(Line, Color)>();
        private readonly List<(Point3d point, Color color)> _points = new List<(Point3d, Color)>();
        private double _size = 1.0;
        private BoundingBox _bbox = BoundingBox.Empty;

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddTextParameter   ("Graph JSON",  "G",  "Graph JSON from Recognize, Section Check or Apply.", GH_ParamAccess.item);
            p.AddNumberParameter ("Text Size",   "Sz", "Label height (model units). 0 = auto (~2% of the structure size).", GH_ParamAccess.item, 0.0);
            p[1].Optional = true;
            p.AddBooleanParameter("Show Edge Text", "EdgeTxt", "Draw edge IDs at member midpoints; current forces can be included with Show Member Forces.", GH_ParamAccess.item, true);
            p[2].Optional = true;
            p.AddBooleanParameter("Show Node Text", "NodeTxt", "Draw node IDs at joints.", GH_ParamAccess.item, true);
            p[3].Optional = true;
            // Keep the existing four input indices for saved definitions.
            p.AddNumberParameter("Line Thickness", "ThickLn", "Base edge thickness in screen pixels (0.1 to 30).", GH_ParamAccess.item, 2.0);
            p.AddNumberParameter("Force Thickness Variation", "ThickLnVar", "Additional pixels at the largest absolute current member force (0 to 30).", GH_ParamAccess.item, 4.0);
            p.AddBooleanParameter("Show Edge Lines", "EdgeLn", "Draw structure member lines.", GH_ParamAccess.item, true);
            p.AddBooleanParameter("Show External Force Lines", "ExtForceLn", "Draw arrows pointing in the external-load vector direction, ending at the application point.", GH_ParamAccess.item, true);
            p.AddBooleanParameter("Show External Force Text", "ExtForceTxt", "Draw external load IDs and vector components in kN; unknown vectors are labelled unknown.", GH_ParamAccess.item, true);
            p.AddBooleanParameter("Show Node Points", "NodePt", "Draw node markers; support nodes are orange.", GH_ParamAccess.item, true);
            p.AddNumberParameter("Load Arrow Scale", "LoadScale", "Model units per kN for external force arrows; 0 = automatic display scale. This does not change loads.", GH_ParamAccess.item, 0.0);
            p.AddBooleanParameter("Show Member Forces", "ForceTxt", "Append signed axial force in kN to Edge Text when the analysis belongs to this graph revision.", GH_ParamAccess.item, true);
            p.AddTextParameter("Node Label IDs", "NodeID", "Optional node IDs to label. Empty labels every node; points and graph data remain complete.", GH_ParamAccess.list);
            for (int i = 4; i < 13; i++) p[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddLineParameter ("Member Lines", "L",  "One line per member.",          GH_ParamAccess.list);
            p.AddTextParameter ("Member IDs",   "Mi", "Member id per line.",            GH_ParamAccess.list);
            p.AddPointParameter("Node Points",  "Np", "One point per node.",            GH_ParamAccess.list);
            p.AddTextParameter ("Node IDs",     "Ni", "Node id per point.",             GH_ParamAccess.list);
            p.AddLineParameter("External Force Lines", "ExtLn", "Display-scaled external force arrows for known nonzero loads. Parallel to External Force Line IDs.", GH_ParamAccess.list);
            p.AddPointParameter("Load Points", "LP", "Every valid external load point, including points whose force is unknown. Parallel to Load IDs.", GH_ParamAccess.list);
            p.AddTextParameter("Load IDs", "Lid", "Load ID per Load Point.", GH_ParamAccess.list);
            p.AddTextParameter("Report", "Rep", "Analysis state and skipped or incomplete diagram data.", GH_ParamAccess.list);
            p.AddTextParameter("External Force Line IDs", "ExtId", "Load ID per External Force Line.", GH_ParamAccess.list);
        }

        private void ClearPreview()
        { _labels.Clear(); _lines.Clear(); _arrows.Clear(); _points.Clear(); _bbox = BoundingBox.Empty; }

        protected override void BeforeSolveInstance() { ClearPreview(); base.BeforeSolveInstance(); }
        public override void ClearData() { ClearPreview(); base.ClearData(); }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ClearPreview();
            string graphJson = null;
            if (!DA.GetData(0, ref graphJson) || string.IsNullOrWhiteSpace(graphJson))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Graph JSON is empty."); return; }
            double size = 0.0; DA.GetData(1, ref size);
            bool showM = true, showN = true; DA.GetData(2, ref showM); DA.GetData(3, ref showN);
            double thickness = 2, variation = 4, loadScale = 0;
            DA.GetData(4, ref thickness); DA.GetData(5, ref variation); DA.GetData(10, ref loadScale);
            bool showEdges = true, showLoadLines = true, showLoadText = true, showPoints = true, showForces = true;
            DA.GetData(6, ref showEdges); DA.GetData(7, ref showLoadLines); DA.GetData(8, ref showLoadText);
            DA.GetData(9, ref showPoints); DA.GetData(11, ref showForces);
            var nodeLabels = new List<string>(); DA.GetDataList(12, nodeLabels);
            var labelFilter = new HashSet<string>(nodeLabels.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
            if (!Finite(size) || size < 0 || !Finite(thickness) || thickness < .1 || thickness > 30 ||
                !Finite(variation) || variation < 0 || variation > 30 || !Finite(loadScale) || loadScale < 0)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Text size and load scale must be finite and >= 0; thickness must be 0.1–30 pixels and variation 0–30 pixels."); return; }

            BridgeGraph g;
            try { g = JsonIO.DeserializeGraph(graphJson); }
            catch (Exception ex) { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "JSON parse failed: " + ex.Message); return; }

            var report = new List<string>();
            var nodes = (g.Nodes ?? new List<BridgeNode>()).Where(n => n != null && !string.IsNullOrWhiteSpace(n.Id) &&
                Finite(n.X) && Finite(n.Y) && Finite(n.Z)).ToList();
            if (nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != nodes.Count)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Node IDs are not unique; a diagram cannot identify the correct endpoints."); return; }
            if (nodes.Count != (g.Nodes?.Count ?? 0)) report.Add("Skipped nodes with missing IDs or invalid coordinates.");
            var byId = nodes.ToDictionary(n => n.Id);
            var members = (g.Members ?? new List<BridgeMember>()).Where(m => m != null).ToList();
            bool current = g.AnalysisState == "current" && g.AnalysisRevision == g.Revision;
            double maxForce = current ? members.Where(m => m.Force.HasValue && Finite(m.Force.Value))
                .Select(m => Math.Abs(m.Force.Value)).DefaultIfEmpty(0).Max() : 0;
            report.Add(current ? $"Current member forces for revision {g.Revision}; positive = tension, negative = compression."
                : $"Member force analysis is {g.AnalysisState ?? "missing"}; force labels, colors and thickness variation are withheld until the current graph is analysed.");
            var lineOut = new List<Line>(); var midOut = new List<string>();
            var ptOut = new List<Point3d>(); var nidOut = new List<string>();

            foreach (var n in nodes)
            {
                var pt = new Point3d(n.X, n.Y, n.Z);
                ptOut.Add(pt); nidOut.Add(n.Id);
                _bbox.Union(pt);
                var color = n.IsSupport == true ? Color.OrangeRed : Color.RoyalBlue;
                if (showN && (labelFilter.Count == 0 || labelFilter.Contains(n.Id))) _labels.Add((pt, n.Id, color));
                if (showPoints) _points.Add((pt, color));
            }
            foreach (var m in members)
            {
                if (m.From == null || m.To == null || !byId.TryGetValue(m.From, out var a) || !byId.TryGetValue(m.To, out var b))
                { report.Add($"Skipped edge {m.Id}: an endpoint is missing."); continue; }
                var pa = new Point3d(a.X, a.Y, a.Z); var pb = new Point3d(b.X, b.Y, b.Z);
                var ln = new Line(pa, pb);
                lineOut.Add(ln); midOut.Add(m.Id);
                bool hasForce = current && m.Force.HasValue && Finite(m.Force.Value);
                Color color = !hasForce ? Color.FromArgb(120, 120, 120) : m.Force.Value < 0 ? Color.IndianRed : Color.SteelBlue;
                int width = Math.Max(1, (int)Math.Round(thickness + (hasForce && maxForce > 0 ? variation * Math.Abs(m.Force.Value) / maxForce : 0)));
                if (showEdges) _lines.Add((ln, color, width));
                if (showM) _labels.Add(((pa + pb) * .5, (m.Id ?? "?") +
                    (showForces && hasForce ? " | " + m.Force.Value.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture) + " kN" : ""), color));
            }

            // auto text size from structure extent
            double diag = _bbox.IsValid ? _bbox.Diagonal.Length : 10.0;
            _size = size > 1e-6 ? size : Math.Max(0.05, 0.02 * diag);

            var loads = (g.Loads ?? new List<BridgeLoad>()).Where(l => l != null).ToList();
            var extLines = new List<Line>(); var extIds = new List<string>();
            var loadPoints = new List<Point3d>(); var loadIds = new List<string>();
            double maxLoad = loads.Where(KnownLoad).Select(l => new Vector3d(l.Fx.Value, l.Fy.Value, l.Fz.Value).Length).DefaultIfEmpty(0).Max();
            double scale = loadScale > 0 ? loadScale : maxLoad > 0 ? Math.Max(diag, 1) * .15 / maxLoad : 1;
            var loadColor = Color.DarkOrange;
            foreach (var load in loads)
            {
                Point3d pt = !string.IsNullOrWhiteSpace(load.NodeId) && byId.TryGetValue(load.NodeId, out var node)
                    ? new Point3d(node.X, node.Y, node.Z) : new Point3d(load.X, load.Y, load.Z);
                if (!pt.IsValid) { report.Add($"Skipped load {load.Id}: its position is invalid."); continue; }
                loadPoints.Add(pt); loadIds.Add(load.Id); _bbox.Union(pt);
                string text = load.Id ?? "load";
                Point3d labelPoint = pt;
                if (KnownLoad(load))
                {
                    var vector = new Vector3d(load.Fx.Value, load.Fy.Value, load.Fz.Value);
                    text += $" | ({Number(vector.X)}, {Number(vector.Y)}, {Number(vector.Z)}) kN";
                    if (vector.Length > 1e-12)
                    {
                        var arrow = new Line(pt - vector * scale, pt);
                        extLines.Add(arrow); extIds.Add(load.Id); labelPoint = arrow.From;
                        if (showLoadLines) { _arrows.Add((arrow, loadColor)); _bbox.Union(arrow.BoundingBox); }
                    }
                }
                else
                {
                    text += " | load unknown";
                    report.Add($"Load {load.Id} has no complete finite force vector; its location is shown without inventing an arrow.");
                    if (showLoadLines) _points.Add((pt, loadColor));
                }
                if (showLoadText) { _labels.Add((labelPoint, text, loadColor)); _bbox.Union(labelPoint); }
            }

            DA.SetDataList(0, lineOut);
            DA.SetDataList(1, midOut);
            DA.SetDataList(2, ptOut);
            DA.SetDataList(3, nidOut);
            DA.SetDataList(4, extLines); DA.SetDataList(5, loadPoints); DA.SetDataList(6, loadIds);
            DA.SetDataList(7, report); DA.SetDataList(8, extIds);
            Message = $"{lineOut.Count} edges | {ptOut.Count} nodes | {loadPoints.Count} loads";
        }

        private static bool Finite(double number) => !double.IsNaN(number) && !double.IsInfinity(number);
        private static bool KnownLoad(BridgeLoad load) => load.HasVector && Finite(load.Fx.Value) && Finite(load.Fy.Value) && Finite(load.Fz.Value);
        private static string Number(double number) => number.ToString("0.###", CultureInfo.InvariantCulture);

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (Hidden || Locked) return;
            // Default output previews would ignore the display toggles.
            foreach (var line in _lines) args.Display.DrawLine(line.line, line.color, line.thickness);
            foreach (var arrow in _arrows) args.Display.DrawArrow(arrow.line, arrow.color, 0, Math.Max(_size * .75, 1e-4));
            foreach (var point in _points) args.Display.DrawPoint(point.point, PointStyle.RoundSimple, 4, point.color);
            // billboard text facing the camera
            var cx = args.Viewport.CameraX; var cy = args.Viewport.CameraY;
            foreach (var (pt, txt, col) in _labels)
            {
                var pl = new Plane(pt, cx, cy);
                args.Display.Draw3dText(txt, col, pl, _size, "Arial");
            }
        }

        public override BoundingBox ClippingBox => _bbox.IsValid ? _bbox : base.ClippingBox;
        public override bool IsPreviewCapable => true;
    }
}
