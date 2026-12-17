using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

namespace StockBridgeGrammar.Components
{
    public class RecognizeStructureComponent : GH_Component
    {
        public RecognizeStructureComponent()
          : base(
                "StockBridge Recognize Structure",
                "SBRecognize",
                "Import edge geometry and optional signed axial forces into a bridge graph. " +
                "Supply Existing Graph when updating analysis to preserve IDs, stock allocations and rule history.",
                "StockBridge", "1. Recognize")
        {
        }

        public override Guid ComponentGuid =>
            new Guid("12345678-1111-1111-1111-100000000001");
        protected override Bitmap Icon => IconFactory.Recognize;

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddCurveParameter("Edge Lines", "EdgeLn", "Truss curves / lines / polylines. EdgeMag and EdgeID follow this exact order.",
                GH_ParamAccess.list);
            p.AddNumberParameter("Tolerance", "Tol",
                "Node merge tolerance (m). Endpoints within this distance fuse.",
                GH_ParamAccess.item, 0.01);
            p[1].Optional = true;
            p.AddPointParameter("Support Points", "S",
                "Support points in the same order as Fix. Without Fix these are support markers only. " +
                "With Fix, each support must uniquely match an existing node within Tol.",
                GH_ParamAccess.list);
            p[2].Optional = true;
            p.AddNumberParameter("Edge Forces", "EdgeMag", "Optional signed axial forces in kN (+tension, -compression), one per EdgeLn. An absent force is not zero.", GH_ParamAccess.list);
            p[3].Optional = true;
            p.AddTextParameter("Edge IDs", "EdgeID", "Optional unique IDs, one per EdgeLn. With Existing Graph, IDs and geometry must both match. Without IDs, existing edges are matched uniquely by geometry.", GH_ParamAccess.list);
            p[4].Optional = true;
            p.AddPointParameter("Load Points", "LP", "VGS Extract Form Diagram ExtForceAppPt, or external load points. May be omitted when LV contains original ExtForceLn lines; their From points are then used.", GH_ParamAccess.list);
            p[5].Optional = true;
            p.AddGenericParameter("External Loads", "LV", "Connect VGS Extract Form Diagram ExtForceLn directly, or external-load vectors in kN. Lines become To - From without normalizing; optional LP must match each line.From in the same order. Do not mix lines and vectors.", GH_ParamAccess.list);
            p[6].Optional = true;
            p.AddTextParameter("Existing Graph", "G0", "Optional latest graph from Apply. Updates analysis only when EdgeLn matches its complete geometry; preserves IDs, stock and rule history.", GH_ParamAccess.item);
            p[7].Optional = true;
            p.AddTextParameter("Restraints", "Fix", "Locked world-axis translations, one entry per support in S order. " +
                "For example, Z,Z,XYZ,XYZ locks only Z on the first two supports and all translations on the last two. " +
                "Use a list or comma-separated text. Omit to preserve known restraints from G0. No directions are inferred.",
                GH_ParamAccess.list);
            p[8].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddPointParameter("Nodes",       "N", "Merged node points",            GH_ParamAccess.list);
            p.AddTextParameter("Members",      "M", "Per-member text summary",        GH_ParamAccess.list);
            p.AddLineParameter("Member Lines", "L", "Recognized member geometry",     GH_ParamAccess.list);
            p.AddTextParameter("Graph JSON",   "J", "Full BridgeGraph as JSON",       GH_ParamAccess.item);
            p.AddTextParameter("Report",       "R", "Recognition steps",              GH_ParamAccess.list);
            p.AddTextParameter("Warnings",     "W", "Tolerance / topology warnings",  GH_ParamAccess.list);
        }

        public override bool Write(GH_IO.Serialization.GH_IWriter writer)
        {
            writer.SetInt32("CompactRecognizeSchema", 2);
            ExternalLoadArchive.Write((Param_GenericObject)Params.Input[6], writer);
            return base.Write(writer);
        }

        public override bool Read(GH_IO.Serialization.GH_IReader reader)
        {
            var effective = reader.ItemExists("CompactRecognizeSchema") ? reader :
                ComponentArchive.Remap(reader, new[] { 0, 1, 2, 4, 5, 6, 7, 8 });
            bool result = base.Read(effective);
            // Legacy LV was a typed Vector parameter. Restore its actual force
            // data separately from the archived input's wiring/identity.
            ExternalLoadArchive.Restore((Param_GenericObject)Params.Input[6], effective,
                ComponentArchive.Parameter(effective, true, 6));
            // Restore current labels and access modes without replacing saved
            // parameter GUIDs, sources or persistent values.
            var defaults = new RecognizeStructureComponent();
            for (int i = 0; i < Params.Input.Count; i++)
            {
                var input = Params.Input[i];
                var current = defaults.Params.Input[i];
                input.Name = current.Name;
                input.NickName = current.NickName;
                input.Description = current.Description;
                input.Access = current.Access;
                input.Optional = current.Optional;
            }
            return result;
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            Message = "";
            var curves      = new List<Curve>();
            double tol      = 0.01;
            var supportPts  = new List<Point3d>();

            if (!DA.GetDataList(0, curves) || curves.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Please connect Rhino line / curve / polyline members " +
                    "to the Edge Lines (EdgeLn) input.");
                return;
            }
            DA.GetData(1, ref tol);
            if (double.IsNaN(tol) || double.IsInfinity(tol) || tol <= 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Tolerance must be > 0. Using 0.01.");
                tol = 0.01;
            }
            DA.GetDataList(2, supportPts);
            var forces = new List<double>();
            var edgeIds = new List<string>();
            var loadPoints = new List<Point3d>();
            var loadValues = new List<IGH_Goo>();
            DA.GetDataList(3, forces);
            DA.GetDataList(4, edgeIds);
            DA.GetDataList(5, loadPoints);
            DA.GetDataList(6, loadValues);
            string previousJson = null;
            DA.GetData(7, ref previousJson);
            var restraints = new List<string>();
            DA.GetDataList(8, restraints);

            var opts = new Recognizer.Options
            {
                Tolerance     = tol,
                SupportPoints = (supportPts != null && supportPts.Count > 0)
                                ? supportPts : null,
                SupportRestraints = restraints.Count > 0 ? restraints : null,
            };

            BridgeGraph graph;
            try
            {
                if (Params.Input[8].SourceCount > 0 && restraints.Count == 0)
                    throw new ArgumentException("Connected Fix supplied no restraints. Supply one axis code per support in S order.");
                if (Params.Input[2].SourceCount > 0 && supportPts.Count == 0)
                    throw new ArgumentException("Connected S supplied no support points. Check the Rhino references or disconnect S to retain supports from G0.");
                if ((Params.Input[3].SourceCount > 0 && forces.Count == 0) ||
                    (Params.Input[4].SourceCount > 0 && edgeIds.Count == 0))
                    throw new ArgumentException("Connected EdgeMag/EdgeID supplied no values. Check the upstream analysis before updating the graph.");
                ExternalLoadInput.ValidateSources(Params.Input[5].SourceCount > 0,
                    Params.Input[6].SourceCount > 0, loadPoints.Count, loadValues.Count);
                var loadReport = new List<string>();
                var external = ExternalLoadInput.Convert(loadValues, loadPoints, tol, loadReport);
                var previous = string.IsNullOrWhiteSpace(previousJson) ? null : JsonIO.DeserializeGraph(previousJson);
                graph = Recognizer.ImportAnalysis(curves, opts, edgeIds, forces, previous, external.Points, external.Vectors);
                if (graph.Report == null) graph.Report = new List<string>();
                graph.Report.AddRange(loadReport);
                var supports = graph.Nodes.Where(n => n.IsSupport == true).ToList();
                graph.Report.Add($"Support restraints: {supports.Count(n => !string.IsNullOrEmpty(n.Restraints))}/{supports.Count} known. " +
                    (supports.Count == 0 ? "Supply S and Fix for structural optimization." :
                    string.Join(", ", supports.Select(n => n.Id + "=" + (n.Restraints ?? "unknown")))));
                int loadCount = graph.Loads?.Count ?? 0;
                int knownLoadCount = graph.Loads?.Count(l => l != null && l.HasVector &&
                    Finite(l.Fx.Value) && Finite(l.Fy.Value) && Finite(l.Fz.Value)) ?? 0;
                Message = $"{loadCount} load points | {knownLoadCount} known";
                graph.Report.Add($"External loads: {loadCount} load points; {knownLoadCount} complete force vectors (kN); {loadCount - knownLoadCount} unknown.");
                if (loadCount == 0)
                    graph.Report.Add("No original external loads are stored in this graph. Before using Average, connect VGS Extract Form Diagram ExtForceLn to LV (LP is optional for lines). EdgeMag supplies member forces and does not supply external loads.");
                else if (loadPoints.Count == 0 && loadValues.Count == 0 && previous != null)
                    graph.Report.Add("External load source: preserved Existing Graph loads because LP and LV were omitted.");
                if (forces.Count > 0)
                {
                    graph.AnalysisState = "current";
                    graph.AnalysisRevision = graph.Revision;
                    graph.Report.Add($"imported {forces.Count} signed axial forces (kN); analysis matches graph revision {graph.Revision}");
                }
            }
            catch (Exception ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
                return;
            }

            // Emit outputs.
            var nodesOut = new List<Point3d>(graph.Nodes.Count);
            foreach (var n in graph.Nodes)
                nodesOut.Add(new Point3d(n.X, n.Y, n.Z));

            var lines    = new List<Line>(graph.Members.Count);
            var summary  = new List<string>(graph.Members.Count);
            var byId     = new Dictionary<string, BridgeNode>();
            foreach (var n in graph.Nodes) byId[n.Id] = n;
            foreach (var m in graph.Members)
            {
                if (!byId.TryGetValue(m.From, out var a)) continue;
                if (!byId.TryGetValue(m.To,   out var b)) continue;
                lines.Add(new Line(
                    new Point3d(a.X, a.Y, a.Z),
                    new Point3d(b.X, b.Y, b.Z)));
                summary.Add(string.Format(
                    "{0}  {1}→{2}  L={3:F3}",
                    m.Id, m.From, m.To, m.Length));
            }

            DA.SetDataList(0, nodesOut);
            DA.SetDataList(1, summary);
            DA.SetDataList(2, lines);
            DA.SetData    (3, JsonIO.Serialize(graph));
            DA.SetDataList(4, graph.Report   ?? new List<string>());
            DA.SetDataList(5, graph.Warnings ?? new List<string>());

            if (graph.Nodes.Count < 2)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    $"Only {graph.Nodes.Count} node(s) recognized. " +
                    "Check tolerance — endpoints may not be merging.");
            else if (graph.Members.Count == 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    "No members built. Are the input curves zero-length?");
            else if (graph.Warnings != null && graph.Warnings.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    string.Join(" · ", graph.Warnings));
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
