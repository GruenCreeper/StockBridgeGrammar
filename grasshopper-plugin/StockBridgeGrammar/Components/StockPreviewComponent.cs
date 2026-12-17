using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Grasshopper.GUI;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Attributes;
using Grasshopper.Kernel.Parameters;
using Rhino.Display;
using Rhino.Geometry;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

namespace StockBridgeGrammar.Components
{
    /// <summary>Read-only preview of an assignment plan, not a fabrication log.</summary>
    public class StockPreviewComponent : GH_Component
    {
        private static readonly Color Available = Color.FromArgb(148, 163, 184);
        private static readonly Color Full = Color.FromArgb(34, 160, 107);
        private static readonly Color Cut = Color.FromArgb(46, 132, 213);
        private static readonly Color Offcut = Color.FromArgb(230, 166, 48);
        private static readonly Color Problem = Color.FromArgb(214, 68, 75);
        private static readonly Color Ink = Color.FromArgb(64, 75, 89);

        private readonly List<(Mesh mesh, Color color, bool inventory, bool visible)> _meshes =
            new List<(Mesh, Color, bool, bool)>();
        private readonly List<(Line line, Color color, bool dashed)> _lines = new List<(Line, Color, bool)>();
        private readonly List<(Point3d point, string text, Color color, double size)> _labels =
            new List<(Point3d, string, Color, double)>();
        private BoundingBox _box = BoundingBox.Empty;
        private bool _stockVisible;
        internal bool StockOnStructure { get; private set; }
        internal bool HasVisibilityInput => Params.Input[2].SourceCount > 0 ||
            ((Param_Boolean)Params.Input[2]).PersistentDataCount > 0;

        public StockPreviewComponent() : base("StockBridge Visualize Stock", "SBStockView",
            "View individual stock pieces, planned cuts, offcuts and assignment counts. " +
            "Toggle stock solids on the target structure; missing or invalid matches are marked red. " +
            "This shows the current assignment plan, not confirmed fabrication or installation.",
            "StockBridge", "5. Decode") { }

        public override Guid ComponentGuid => new Guid("12345678-ffff-ffff-ffff-f00000000016");
        protected override Bitmap Icon => IconFactory.StockInventoryBuilder;
        public override bool IsPreviewCapable => true;
        public override BoundingBox ClippingBox => _box;
        public override void CreateAttributes() => m_attributes = new StockPreviewAttributes(this);

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddTextParameter("Graph JSON", "G", "Assigned graph from Assign / Apply / Section Check. Leave empty to view inventory only.", GH_ParamAccess.item);
            p[0].Optional = true;
            p.AddTextParameter("Stock JSON", "S", StockInput.Description + " Use the same inventory as the assignment.", GH_ParamAccess.tree);
            p.AddBooleanParameter("Show Stock", "V", "Optional Boolean Toggle: true = stock on structure, false = original wireframe. Leave empty to use the component's button.", GH_ParamAccess.item);
            p[2].Optional = true;
            p.AddBooleanParameter("Show Inventory", "I", "Show the stock layout beside the structure.", GH_ParamAccess.item, true);
            p.AddPointParameter("Inventory Origin", "O", "Origin of the inventory layout in World XY; defaults to beside the structure.", GH_ParamAccess.item);
            p[4].Optional = true;
            p.AddNumberParameter("Row Gap", "Gap", "Minimum distance between inventory rows in model units; 0 = automatic.", GH_ParamAccess.item, 0.0);
            p.AddBooleanParameter("Show Labels", "Labels", "Show dimensions, piece IDs, member assignments, cut lengths and the color legend.", GH_ParamAccess.item, true);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter("Piece Ledger", "T", "One row per physical raw piece: dimensions, member cut ranges and reusable remaining intervals. Several members may share a piece without overlapping.", GH_ParamAccess.list);
            p.AddTextParameter("Summary", "K", "Counts per stock type and assignment totals. Cut pieces are a subset of used pieces.", GH_ParamAccess.list);
            p.AddTextParameter("Usage JSON", "J", "Read-only inventory and member usage snapshot of the current plan.", GH_ParamAccess.item);
            p.AddMeshParameter("Matched Stock", "Matched", "Solids using stock section dimensions and member length. Independent of preview switches; zero sections have no solid.", GH_ParamAccess.list);
            p.AddLineParameter("Missing Members", "Missing", "Member lines with missing or invalid assignments.", GH_ParamAccess.list);
            p.AddMeshParameter("Inventory Pieces", "Inventory", "Stock layout meshes; every member cut and reusable offcut has its own segment. Independent of preview switches.", GH_ParamAccess.list);
            p.AddColourParameter("Inventory Colors", "C", "One color per Inventory mesh, for Custom Preview.", GH_ParamAccess.list);
            p.AddTextParameter("Warnings", "W", "Missing dimensions, conflicting or stale assignments, and inferred legacy piece IDs.", GH_ParamAccess.list);
        }

        internal void ToggleStockDisplay()
        {
            if (HasVisibilityInput || Locked) return;
            RecordUndoEvent("Toggle stock preview");
            _stockVisible = !_stockVisible;
            ExpireSolution(true);
        }

        public override bool Write(GH_IO.Serialization.GH_IWriter writer)
        {
            writer.SetBoolean("ShowStockOnStructure", _stockVisible);
            return base.Write(writer);
        }

        public override bool Read(GH_IO.Serialization.GH_IReader reader)
        {
            bool result = base.Read(reader);
            if (reader.ItemExists("ShowStockOnStructure"))
                _stockVisible = reader.GetBoolean("ShowStockOnStructure");
            StockInput.Upgrade(this, 1);
            return result;
        }

        protected override void BeforeSolveInstance()
        {
            ClearPreview();
            base.BeforeSolveInstance();
        }

        public override void ClearData()
        {
            ClearPreview();
            base.ClearData();
        }

        private void ClearPreview()
        {
            // Outputs own the meshes; dropping our references avoids disposing downstream geometry.
            _meshes.Clear(); _lines.Clear(); _labels.Clear(); _box = BoundingBox.Empty;
            StockOnStructure = _stockVisible;
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string graphJson = null;
            DA.GetData(0, ref graphJson);
            bool showStock = _stockVisible, showInventory = true, labels = true;
            DA.GetData(2, ref showStock); DA.GetData(3, ref showInventory); DA.GetData(6, ref labels);
            StockOnStructure = showStock;
            double gap = 0;
            DA.GetData(5, ref gap);
            if (double.IsNaN(gap) || double.IsInfinity(gap) || gap < 0)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Row Gap must be finite and >= 0."); return; }
            Point3d origin = Point3d.Unset;
            bool hasOrigin = DA.GetData(4, ref origin);
            if (hasOrigin && !origin.IsValid)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Inventory Origin must be a valid point."); return; }

            StockUsageSnapshot snapshot;
            BridgeGraph graph = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(graphJson)) graph = JsonIO.DeserializeGraph(graphJson);
                snapshot = StockUsage.Build(graph, StockInput.Read(DA, 1, this));
            }
            catch (Exception ex)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Stock preview: " + ex.Message); return; }

            var warnings = new List<string>(snapshot.Warnings);
            var nodeMap = (graph?.Nodes ?? new List<BridgeNode>()).Where(n => n != null && n.Id != null)
                .GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
            var graphBox = BoundingBox.Empty;
            foreach (var n in nodeMap.Values)
            {
                var point = new Point3d(n.X, n.Y, n.Z);
                if (point.IsValid) graphBox.Union(point);
            }
            double longest = snapshot.Pieces.Select(x => x.Stock.Length).DefaultIfEmpty(1).Max();
            double section = snapshot.Pieces.Select(x => Math.Max(x.Stock.Width, x.Stock.Height)).DefaultIfEmpty(0.1).Max();
            double textSize = Math.Max(longest * 0.018, Math.Max(section * 0.3, 0.02));
            double rowGap = Math.Max(gap, section + 3.5 * textSize);
            var matched = new List<Mesh>();
            var missing = new List<Line>();

            foreach (var usage in snapshot.Members)
            {
                var member = usage.Member;
                if (member == null || member.From == null || member.To == null ||
                    !nodeMap.TryGetValue(member.From, out var a) || !nodeMap.TryGetValue(member.To, out var b)) continue;
                var line = new Line(new Point3d(a.X, a.Y, a.Z), new Point3d(b.X, b.Y, b.Z));
                if (!line.IsValid || line.Length <= 1e-9) continue;
                _box.Union(line.BoundingBox);
                bool isMatch = usage.State == "matched" && usage.Piece != null;
                bool unsafeMember = string.Equals(member.Status, "unsafe", StringComparison.OrdinalIgnoreCase);
                Color color = isMatch ? unsafeMember ? Problem : usage.Piece.State == "cut" ? Cut : Full : Problem;
                Mesh mesh = isMatch ? Beam(line, usage.Piece.Stock.Width, usage.Piece.Stock.Height) : null;
                if (mesh != null)
                {
                    matched.Add(mesh);
                    _meshes.Add((mesh, color, false, showStock));
                    if (showStock) _box.Union(mesh.GetBoundingBox(false));
                }
                if (!isMatch) missing.Add(line);
                // A zero section remains a clearly labelled centerline, never an invented thickness.
                if (!showStock || mesh == null)
                    _lines.Add((line, showStock ? color : Ink, showStock && !isMatch));
                if (showStock && labels)
                {
                    string note = isMatch ? usage.Piece.PieceId + " [" + Number(usage.StartOffset) + ", " + Number(usage.EndOffset) + "]" +
                        (unsafeMember ? " / UNSAFE" : "") +
                        (mesh == null ? " / section unknown" : "") : usage.State == "missing" ? "NO STOCK" : "INVALID MATCH";
                    if (isMatch && !unsafeMember && (graph.AnalysisState != "current" ||
                        member.CheckRevision != graph.Revision || member.CheckStatus != "ok"))
                        note += " / CHECK PENDING";
                    Label(line.PointAt(0.5), member.Id + " | " + note, color, textSize);
                }
            }

            if (!hasOrigin)
                origin = graphBox.IsValid
                    ? new Point3d(graphBox.Max.X + Math.Max(longest * 0.3, graphBox.Diagonal.Length * 0.1), graphBox.Max.Y, graphBox.Min.Z)
                    : Point3d.Origin;
            var inventory = new List<Mesh>();
            var colors = new List<Color>();
            Point3d cursor = origin;
            if (showInventory && labels)
            {
                Label(cursor + new Vector3d(0, rowGap * 2.0, 0), "INVENTORY / CURRENT PLAN", Ink, textSize * 1.4);
                Label(cursor + new Vector3d(0, rowGap * 1.25, 0), "Gray: available | Green: full | Blue: cut | Amber: offcut | Red: missing / invalid / unsafe", Ink, textSize);
                Label(cursor + new Vector3d(0, rowGap * 0.65, 0), "Cut ranges measured from the left end; amber intervals remain reusable. Saw kerf not included; fabrication not confirmed.", Ink, textSize);
            }
            foreach (var group in snapshot.Groups)
            {
                if (showInventory && labels)
                    Label(cursor, GroupRow(group), Ink, textSize * 1.1);
                cursor.Y -= rowGap;
                foreach (var piece in snapshot.Pieces.Where(p => ReferenceEquals(p.Stock, group.Stock)))
                {
                    var axis = new Line(cursor, cursor + new Vector3d(piece.Stock.Length, 0, 0));
                    Color color = PieceColor(piece);
                    if ((piece.State == "cut" || piece.State == "full") && piece.Cuts.Count > 0)
                    {
                        foreach (var cut in piece.Cuts)
                        {
                            var cutAxis = new Line(cursor + new Vector3d(cut.StartOffset, 0, 0),
                                cursor + new Vector3d(cut.EndOffset, 0, 0));
                            AddInventorySegment(cutAxis, piece.Stock, cut.IsUnsafe ? Problem : piece.State == "full" ? Full : Cut,
                                showInventory, inventory, colors);
                            if (showInventory && labels && piece.Cuts.Count > 1)
                                Label(cutAxis.PointAt(.5), cut.MemberId + " [" + Number(cut.StartOffset) + ", " + Number(cut.EndOffset) + "]",
                                    cut.IsUnsafe ? Problem : Ink, textSize * .85);
                        }
                        foreach (var remainder in piece.RemainingSegments)
                            AddInventorySegment(new Line(cursor + new Vector3d(remainder.StartOffset, 0, 0),
                                cursor + new Vector3d(remainder.EndOffset, 0, 0)), piece.Stock, Offcut,
                                showInventory, inventory, colors);
                        if (showInventory)
                        {
                            double half = Math.Max(piece.Stock.Width * 0.65, textSize);
                            foreach (var offset in piece.Cuts.SelectMany(c => new[] { c.StartOffset, c.EndOffset }).Distinct()
                                .Where(x => x > 1e-6 && x < piece.Stock.Length - 1e-6))
                            {
                                var mark = cursor + new Vector3d(offset, 0, piece.Stock.Height * 0.5 + textSize * 0.1);
                                _lines.Add((new Line(mark - new Vector3d(0, half, 0), mark + new Vector3d(0, half, 0)), Ink, false));
                            }
                        }
                    }
                    else AddInventorySegment(axis, piece.Stock, color, showInventory, inventory, colors);
                    if (showInventory)
                    {
                        _box.Union(axis.BoundingBox);
                        if (labels) Label(cursor + new Vector3d(0, piece.Stock.Width * 0.5 + textSize * 0.5, 0), PieceRow(piece), Ink, textSize);
                    }
                    cursor.Y -= rowGap;
                }
                cursor.Y -= rowGap * 0.5;
            }

            int used = snapshot.Pieces.Count(p => p.State == "full" || p.State == "cut");
            int unavailable = snapshot.Members.Count(m => m.State != "matched");
            var summary = new List<string>
            {
                "CURRENT PLAN ONLY | full = assigned without shortening; cut = planned cut; available = unassigned.",
                graph == null ? "Inventory only; no structure supplied." :
                    $"Analysis: {graph.AnalysisState ?? "missing"} | revision={graph.Revision}. Matched stock means allocated material; CHECK PENDING requires a current section check.",
                $"pieces={snapshot.Pieces.Count} | planned used={used} | available={snapshot.Pieces.Count(p => p.State == "available")} | conflicts={snapshot.Pieces.Count(p => p.State == "conflict")}",
                $"members={snapshot.Members.Count} | matched={snapshot.Members.Count(m => m.State == "matched")} | missing/invalid={unavailable}",
                "Counts refer to physical raw pieces; several member cuts may share one piece. Amber intervals remain available for later cuts. Saw kerf is not included. All dimensions are in model units."
            };
            summary.AddRange(snapshot.Groups.Select(GroupRow));
            if (snapshot.Pieces.Count == 0) warnings.Add("Inventory contains no physical pieces.");
            DA.SetDataList(0, snapshot.Pieces.Select(PieceRow));
            DA.SetDataList(1, summary);
            DA.SetData(2, JsonIO.Serialize(snapshot));
            DA.SetDataList(3, matched);
            DA.SetDataList(4, missing);
            DA.SetDataList(5, inventory);
            DA.SetDataList(6, colors);
            DA.SetDataList(7, warnings.Distinct());
            Message = $"{used}/{snapshot.Pieces.Count} planned used | {unavailable} missing/invalid";
            if (warnings.Count > 0) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                $"{warnings.Distinct().Count()} preview note(s). See W for details.");
        }

        private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
        private static string GroupRow(StockGroupUsage group) =>
            $"{group.Stock.Id} [{group.Stock.Material}] | total={group.TotalCount} | used={group.UsedCount} | cut={group.CutCount} | available={group.AvailableCount} | conflict={group.ConflictCount}" +
            $" | members={group.AllocatedMemberCount} | reusable offcuts={group.ReusableOffcutCount}, length={Number(group.ReusableOffcutLength)}";

        private static string PieceRow(StockPieceUsage piece)
        {
            string size = $"{Number(piece.Stock.Length)} x {Number(piece.Stock.Width)} x {Number(piece.Stock.Height)}";
            string cuts = string.Join("; ", piece.Cuts.Select(c => c.MemberId + " [" + Number(c.StartOffset) + ", " + Number(c.EndOffset) + "]"));
            string gaps = string.Join("; ", piece.RemainingSegments.Select(s => "[" + Number(s.StartOffset) + ", " + Number(s.EndOffset) + "]"));
            string action = piece.State == "cut" ? $"cuts: {cuts} | used {Number(piece.UsedLength)} + reusable offcut {Number(piece.RemainingLength)} ({gaps})" :
                piece.State == "full" ? "full length / no cut" : piece.State == "available" ? "available / unassigned" : "CONFLICT / check assignment";
            return $"{piece.PieceId} | {size} | {action}" +
                (piece.MemberId == null ? "" : " -> " + piece.MemberId) + (piece.IsUnsafe ? " | UNSAFE" : "");
        }

        private static Color PieceColor(StockPieceUsage piece) => piece.IsUnsafe || piece.State == "conflict" ? Problem :
            piece.State == "cut" ? Cut : piece.State == "full" ? Full : Available;

        internal static Mesh Beam(Line axis, double width, double height)
        {
            if (!axis.IsValid || axis.Length <= 1e-9 || width <= 0 || height <= 0 ||
                double.IsNaN(width) || double.IsInfinity(width) || double.IsNaN(height) || double.IsInfinity(height)) return null;
            var direction = axis.Direction;
            direction.Unitize();
            // Stable section axes, including vertical members. The section is centered on the graph line.
            var reference = Math.Abs(direction * Vector3d.ZAxis) > 0.99 ? Vector3d.YAxis : Vector3d.ZAxis;
            var across = Vector3d.CrossProduct(reference, direction);
            across.Unitize();
            var plane = new Plane(axis.From, direction, across);
            return Mesh.CreateFromBox(new Box(plane, new Interval(0, axis.Length),
                new Interval(-width / 2, width / 2), new Interval(-height / 2, height / 2)), 1, 1, 1);
        }

        private void AddInventoryMesh(Mesh mesh, Color color, bool visible, List<Mesh> output, List<Color> colors)
        {
            if (mesh == null) return;
            output.Add(mesh); colors.Add(color);
            _meshes.Add((mesh, color, true, visible));
            if (visible) _box.Union(mesh.GetBoundingBox(false));
        }

        private void AddInventorySegment(Line axis, StockItem stock, Color color, bool visible, List<Mesh> output, List<Color> colors)
        {
            var mesh = Beam(axis, stock.Width, stock.Height);
            AddInventoryMesh(mesh, color, visible, output, colors);
            if (visible && mesh == null && axis.IsValid && axis.Length > 1e-9)
                _lines.Add((axis, color, false));
        }

        private void Label(Point3d point, string text, Color color, double size)
        {
            _labels.Add((point, text, color, size));
            _box.Union(point);
            _box.Union(point + new Vector3d(text.Length * size * 0.65, size * 1.4, size));
        }

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            if (Hidden || Locked) return;
            // Do not call base: default output preview would cover the status colors and ignore toggles.
            foreach (var entry in _meshes.Where(m => m.visible))
                using (var material = new DisplayMaterial(entry.color))
                    args.Display.DrawMeshShaded(entry.mesh, material);
        }

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (Hidden || Locked) return;
            foreach (var entry in _meshes.Where(m => m.visible)) args.Display.DrawMeshWires(entry.mesh, entry.color, 1);
            foreach (var entry in _lines)
                if (entry.dashed) args.Display.DrawPatternedLine(entry.line, entry.color, 0x00000F0F, 3);
                else args.Display.DrawLine(entry.line, entry.color, 2);
            foreach (var label in _labels)
                args.Display.Draw3dText(label.text, label.color,
                    new Plane(label.point, args.Viewport.CameraX, args.Viewport.CameraY), label.size, "Arial");
        }
    }

    internal sealed class StockPreviewAttributes : GH_ComponentAttributes
    {
        private RectangleF _button;
        public StockPreviewAttributes(StockPreviewComponent owner) : base(owner) { }
        protected override void Layout()
        {
            base.Layout();
            var bounds = Bounds;
            float width = Math.Max(bounds.Width, 116);
            _button = new RectangleF(bounds.X + (bounds.Width - width) / 2, bounds.Bottom + 2, width, 22);
            Bounds = RectangleF.Union(bounds, _button);
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            base.Render(canvas, graphics, channel);
            if (channel != GH_CanvasChannel.Objects) return;
            var owner = (StockPreviewComponent)Owner;
            string caption = owner.HasVisibilityInput ? "Stock: V input" : owner.StockOnStructure ? "Stock: ON" : "Stock: OFF";
            using (var capsule = GH_Capsule.CreateTextCapsule(_button, _button,
                owner.StockOnStructure ? GH_Palette.Blue : GH_Palette.White, caption, 2, 0))
                capsule.Render(graphics, Selected, Owner.Locked, false);
        }

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left && _button.Contains(e.CanvasLocation))
            {
                ((StockPreviewComponent)Owner).ToggleStockDisplay();
                return GH_ObjectResponse.Handled;
            }
            return base.RespondToMouseDown(sender, e);
        }
    }
}
