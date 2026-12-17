using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using GH_IO.Serialization;
using Newtonsoft.Json.Linq;
using Rhino.Geometry;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

namespace StockBridgeGrammar.Components
{
    public class ApplyGrammarRuleComponent : GH_Component
    {
        private bool _showAdvanced;
        private string _advancedJson = "{}";
        private bool _legacyMixedTarget;
        private bool _legacyAnchorsRemoved;
        private bool _averageForReport = true;
        private readonly List<string> _migrationNotes = new List<string>();

        public ApplyGrammarRuleComponent() : base("StockBridge Apply Grammar Rule", "SBApplyRule",
            "Apply one rule. Addnode uses three anchor NodeIDs; Splitedge uses one EdgeID and connection NodeIDs. " +
            "P and Radius control the new position. Cutting, physical-piece allocation, loads and history travel in Graph.",
            "StockBridge", "3. Grammar") { }

        public override Guid ComponentGuid => new Guid("12345678-3333-3333-3333-300000000003");
        protected override Bitmap Icon => IconFactory.Apply;

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddTextParameter("Graph", "G", "Latest Graph JSON from Recognize, Check or another Apply.", GH_ParamAccess.item);
            p.AddTextParameter("Stock", "S", StockInput.Description, GH_ParamAccess.tree, "[]");
            p.AddTextParameter("Rule", "Rule", "Exactly one rule: Addnode or Splitedge. Rule Library lists the other supported rules. Empty = pass through.", GH_ParamAccess.list);
            p.AddTextParameter("EdgeID", "EdgeID", "Edges for this operation. Splitedge requires exactly one. Addnode normally uses NodeIDs only.", GH_ParamAccess.list);
            p.AddTextParameter("NodeIDs", "NodeIDs", "One group of nodes. Addnode: exactly three anchors. Splitedge: existing nodes to connect the new fold point to.", GH_ParamAccess.list);
            p.AddPointParameter("P", "P", "Search centre for Addnode or Splitedge. With support axes on Recognize.Fix, omit P to use the anchor centroid or edge midpoint.", GH_ParamAccess.item);
            p.AddNumberParameter("Radius", "Radius", "0 fixes the search centre. With P, default 0.5 model units. With explicit support axes, check stress and buckling first, then minimize total bridge axial strain energy, then compare stock use and offcut reuse. Without axes, optimize stock only.", GH_ParamAccess.item, 0.5);
            p.AddBooleanParameter("Average", "Average", "True shares same-direction applied loads with the new node. False keeps current points and vectors. If averaging is unavailable, force optimization rejects the change. Stock-only mode retains the input loads.", GH_ParamAccess.item, true);
            for (int i = 1; i < 8; i++) p[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter("Graph", "G", "Updated Graph JSON, including allocations, loads and cumulative history.", GH_ParamAccess.item);
            p.AddLineParameter("Edges", "Edges", "All current member lines, parallel to EdgeIDs.", GH_ParamAccess.list);
            p.AddPointParameter("Nodes", "Nodes", "All current node points, parallel to NodeIDs.", GH_ParamAccess.list);
            p.AddPointParameter("LoadPts", "LoadPts", "All external-load application points. With compatible Average=True loads, Addnode and Splitedge add their main new node. Mixed load directions preserve the original load set; the new node and auxiliary support anchors stay unloaded.", GH_ParamAccess.list);
            p.AddVectorParameter("Loads", "Loads", "External force vector per LoadPts entry. Unknown entries stay null.", GH_ParamAccess.list);
            p.AddNumberParameter("ms", "ms", "Calculation time in milliseconds for this graph and operation.", GH_ParamAccess.item);
            p.AddTextParameter("History", "History", "Cumulative successful rule operations, actual parameters and cut/offcut records.", GH_ParamAccess.list);
            p.AddTextParameter("Report", "Report", "Force first reports stress and buckling checks, total bridge axial strain energy in joules, and peak forces. Needs improvement indicates exceeded limits or provisional sections. Stock only means support axes were missing. Recheck the final graph in VGS.", GH_ParamAccess.list);
            p.AddTextParameter("EdgeIDs", "EdgeIDs", "Member ID per Edges entry.", GH_ParamAccess.list);
            p.AddTextParameter("NodeIDs", "NodeIDs", "Node ID per Nodes entry.", GH_ParamAccess.list);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            bool wired = _showAdvanced && Params.Input[8].SourceCount > 0;
            Menu_AppendItem(menu, "Show advanced Params", (s, e) => {
                RecordUndoEvent("Advanced rule parameters");
                SetAdvancedVisibility(!_showAdvanced);
                ExpireSolution(true);
            }, !wired, _showAdvanced);
        }

        public void SetAdvancedVisibility(bool show)
        {
            if (show == _showAdvanced) return;
            if (show)
            {
                var parameter = new Param_String {
                    Name = "Params", NickName = "Params",
                    Description = "Optional advanced rule JSON. Defaults are sufficient for Addnode and Splitedge.",
                    Access = GH_ParamAccess.item, Optional = true
                };
                parameter.PersistentData.Append(new GH_String(_advancedJson));
                Params.RegisterInputParam(parameter);
            }
            else
            {
                if (Params.Input[8].SourceCount > 0) return;
                var parameter = (Param_String)Params.Input[8];
                _advancedJson = parameter.PersistentData.AllData(true).OfType<GH_String>().FirstOrDefault()?.Value ?? "{}";
                Params.UnregisterInputParameter(parameter);
            }
            _showAdvanced = show;
            Params.OnParametersChanged();
            Attributes?.ExpireLayout();
        }

        private static readonly Dictionary<string, JObject> RuleDefaults =
            new Dictionary<string, JObject>
        {
            { "splitMemberByStockLength", JObject.Parse("{\"maxBridgesPerNode\":2}") },
            { "addConnectionPoint",       JObject.Parse("{\"extraAnchors\":2}") },
            { "removeConnectionPoint",    JObject.Parse("{}") },
            { "triangulateBay",           JObject.Parse("{}") },
            { "densifyWithShortStock",    JObject.Parse("{}") },
            { "fanOutLoadPath",           JObject.Parse("{\"fanCount\":3}") },
            { "removeRedundantMember",    JObject.Parse("{}") },
            { "shiftNodeToMatchStock",    JObject.Parse("{}") },
            { "articulateChainToStock",   JObject.Parse("{}") },
            { "connectNodeToStock",       JObject.Parse("{\"maxConnectionsPerNode\":2}") },
            { "mergeSplitChain",          JObject.Parse("{}") },
            { "addNodeToStock",           JObject.Parse("{\"degree\":3,\"minHeight\":0.01,\"allowCutting\":true}") },
            { "removeNode",               JObject.Parse("{}") },
            { "dissolveNodeToDiagonal",   JObject.Parse("{}") },
            { "crossBracePanel",          JObject.Parse("{}") },
            { "uncrossPanel",             JObject.Parse("{}") },
            { "dedupeMembers",            JObject.Parse("{\"removeZeroLength\":true}") },
            { "splitEdgeToPoint",         JObject.Parse("{}") },
            { "relocateMember",           JObject.Parse("{}") },
        };

        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("CompactApplySchema", 1);
            writer.SetInt32("AverageSwitchSchema", 1);
            writer.SetBoolean("ShowAdvanced", _showAdvanced);
            writer.SetString("AdvancedJson", _advancedJson);
            writer.SetBoolean("LegacyMixedTarget", _legacyMixedTarget);
            writer.SetBoolean("LegacyAnchorsRemoved", _legacyAnchorsRemoved);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            _migrationNotes.Clear();
            bool compact = reader.ItemExists("CompactApplySchema");
            _advancedJson = reader.ItemExists("AdvancedJson") ? reader.GetString("AdvancedJson") : "{}";
            _legacyMixedTarget = compact && reader.ItemExists("LegacyMixedTarget") && reader.GetBoolean("LegacyMixedTarget");
            _legacyAnchorsRemoved = compact && reader.ItemExists("LegacyAnchorsRemoved") && reader.GetBoolean("LegacyAnchorsRemoved");
            bool result;
            GH_IReader loaded = reader;
            if (compact)
            {
                SetAdvancedVisibility(reader.ItemExists("ShowAdvanced") && reader.GetBoolean("ShowAdvanced"));
                result = base.Read(reader);
            }
            else
            {
                var oldParams = ComponentArchive.Parameter(reader, true, 3);
                bool advanced = HasSources(oldParams) || PersistentText(oldParams).Any(t => !string.IsNullOrWhiteSpace(t) && t.Trim() != "{}");
                SetAdvancedVisibility(advanced);
                var inputs = new[] { 0, 4, 1, 8, 9, 10, 11, 12 }
                    .Select(i => ComponentArchive.Parameter(reader, true, i)).ToList();
                var oldTarget = ComponentArchive.Parameter(reader, true, 2);
                if (!ComponentArchive.HasData(inputs[4]) && ComponentArchive.HasData(oldTarget))
                {
                    inputs[4] = oldTarget;
                    _legacyMixedTarget = true;
                }
                if (!ComponentArchive.HasData(inputs[5]))
                {
                    string oldRule = GrammarRules.NormalizeId(PersistentText(ComponentArchive.Parameter(reader, true, 1)).FirstOrDefault());
                    var targetPoint = ComponentArchive.Parameter(reader, true, 7);
                    var foldPoint = ComponentArchive.Parameter(reader, true, 6);
                    inputs[5] = oldRule == "splitEdgeToPoint"
                        ? (ComponentArchive.HasData(foldPoint) ? foldPoint : targetPoint)
                        : (ComponentArchive.HasData(targetPoint) ? targetPoint : foldPoint);
                    if (ComponentArchive.HasData(targetPoint) && ComponentArchive.HasData(foldPoint) && string.IsNullOrWhiteSpace(oldRule))
                        _migrationNotes.Add("Both former point inputs had data. Check the migrated P for the selected rule.");
                }
                if (advanced) inputs.Add(oldParams);
                var archive = ComponentArchive.Copy(reader);
                ComponentArchive.Rewrite(archive, true, inputs);
                ComponentArchive.Rewrite(archive, false, new[] { 0, 1, 2, 6, 7, 8, 3, 5, 11, 12 }
                    .Select(i => ComponentArchive.Parameter(reader, false, i)).ToArray());
                loaded = archive;
                var oldAnchors = ComponentArchive.Parameter(reader, true, 5);
                _legacyAnchorsRemoved = ComponentArchive.HasData(oldAnchors) && !ComponentArchive.HasData(inputs[4]);
                if (ComponentArchive.HasData(oldAnchors))
                    _migrationNotes.Add("Position was removed. Choose existing anchor NodeIDs; include separate support points in Recognize before selecting them.");
                _migrationNotes.Add("Migrated compact ports. Former Effective Params, Status and LoadID outputs were removed; use Report or Graph for those fields.");
                result = base.Read(archive);
            }
            if (!reader.ItemExists("AverageSwitchSchema"))
            {
                // Previous versions stored Average as an Integer. Restore its
                // persistent values through that type, without replacing the
                // input GUID or the pending source-wire references.
                var oldAverage = ComponentArchive.Parameter(loaded, true, 7);
                if (oldAverage != null && oldAverage.ChunkExists("PersistentData"))
                {
                    var legacy = new Param_Integer();
                    legacy.Read(oldAverage);
                    var current = (Param_Boolean)Params.Input[7];
                    current.PersistentData.Clear();
                    for (int i = 0; i < legacy.PersistentData.PathCount; i++)
                    {
                        var path = legacy.PersistentData.Paths[i];
                        current.PersistentData.EnsurePath(path);
                        foreach (var value in legacy.PersistentData.Branches[i])
                            current.PersistentData.Append(value == null ? null : new GH_Boolean(value.Value != 0), path);
                    }
                }
            }
            // Saved parameter labels, required flags and access modes must not
            // replace the compact interface or recreate the retired ports.
            var defaults = new ApplyGrammarRuleComponent();
            for (int i = 0; i < 8; i++)
            {
                Params.Input[i].Name = defaults.Params.Input[i].Name;
                Params.Input[i].NickName = defaults.Params.Input[i].NickName;
                Params.Input[i].Description = defaults.Params.Input[i].Description;
                Params.Input[i].Access = defaults.Params.Input[i].Access;
                Params.Input[i].Optional = i != 0;
            }
            if (_showAdvanced)
            {
                Params.Input[8].Name = Params.Input[8].NickName = "Params";
                Params.Input[8].Access = GH_ParamAccess.item;
                Params.Input[8].Optional = true;
            }
            for (int i = 0; i < 10; i++)
            {
                Params.Output[i].Name = defaults.Params.Output[i].Name;
                Params.Output[i].NickName = defaults.Params.Output[i].NickName;
                Params.Output[i].Description = defaults.Params.Output[i].Description;
                Params.Output[i].Access = defaults.Params.Output[i].Access;
            }
            return result;
        }

        private static bool HasSources(GH_Chunk chunk) => chunk != null && chunk.ItemExists("SourceCount") && chunk.GetInt32("SourceCount") > 0;
        private static IEnumerable<string> PersistentText(GH_Chunk chunk)
        {
            if (chunk == null) return Enumerable.Empty<string>();
            var parameter = new Param_String();
            parameter.Read(chunk);
            return parameter.PersistentData.AllData(true).OfType<GH_String>().Select(x => x.Value).ToList();
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            Message = "";
            var timer = Stopwatch.StartNew();
            string graphJson = null;
            if (!DA.GetData(0, ref graphJson) || string.IsNullOrWhiteSpace(graphJson))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Connect Graph from Recognize, Check or another Apply."); return; }
            BridgeGraph graph;
            try
            {
                graph = JsonIO.DeserializeGraph(graphJson);
                if (graph.Nodes == null || graph.Members == null || graph.Nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id)) ||
                    graph.Nodes.Select(n => n.Id).Distinct().Count() != graph.Nodes.Count || graph.Members.Any(m => m == null))
                    throw new ArgumentException("Graph requires unique node IDs and valid node/member lists.");
                if (graph.Loads != null && graph.Loads.Any(l => l == null || !Finite(l.X) || !Finite(l.Y) || !Finite(l.Z) ||
                    (l.Fx.HasValue && !Finite(l.Fx.Value)) || (l.Fy.HasValue && !Finite(l.Fy.Value)) || (l.Fz.HasValue && !Finite(l.Fz.Value))))
                    throw new ArgumentException("Loads require finite positions and known vector components.");
            }
            catch (Exception ex)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Graph: " + ex.Message); return; }

            var inputLoads = graph.Loads ?? new List<BridgeLoad>();
            var notes = new List<string> { $"Input external loads: {inputLoads.Count} load points; {inputLoads.Count(l => l.HasVector)} known vectors." };
            bool average = true;
            DA.GetData(7, ref average);
            _averageForReport = average;
            string effectiveJson = "{}";
            try
            {
                var rules = new List<string>();
                DA.GetDataList(2, rules);
                rules = rules.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).ToList();
                if (rules.Count == 0)
                { Emit(DA, graph, "{}", "No change", notes, timer.Elapsed.TotalMilliseconds); return; }
                if (rules.Count != 1) throw new ArgumentException("Choose one Rule per Apply. Chain two Apply components for successive operations.");
                string ruleId = GrammarRules.NormalizeId(rules[0]);
                if (Array.IndexOf(GrammarRules.SupportedIds, ruleId) < 0)
                    throw new ArgumentException("Unsupported Rule: " + rules[0] + ". See Rule Library.");

                string paramsJson = _advancedJson;
                if (_showAdvanced) DA.GetData(8, ref paramsJson);
                var ps = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
                var effective = RuleDefaults.TryGetValue(ruleId, out var defaults) ? (JObject)defaults.DeepClone() : new JObject();
                foreach (var prop in ps.Properties()) effective[prop.Name] = prop.Value.DeepClone();

                var edgeInputs = new List<string>(); var nodeInputs = new List<string>();
                DA.GetDataList(3, edgeInputs); DA.GetDataList(4, nodeInputs);
                var edgeIds = Tokens(edgeInputs); var nodeIds = Tokens(nodeInputs);
                if (_legacyMixedTarget && ruleId == "dedupeMembers")
                    nodeIds.RemoveAll(id => id == "*" || string.Equals(id, "all", StringComparison.OrdinalIgnoreCase));
                if (_legacyMixedTarget && edgeIds.Count == 0)
                {
                    var formerEdges = nodeIds.Where(id => graph.Members.Any(m => m.Id == id) ||
                        (ruleId == "articulateChainToStock" && graph.Members.Any(m => m.Id != null && m.Id.StartsWith(id + ".s", StringComparison.Ordinal)))).ToList();
                    edgeIds.AddRange(formerEdges);
                    nodeIds.RemoveAll(id => formerEdges.Contains(id));
                }
                if (edgeIds.Distinct(StringComparer.Ordinal).Count() != edgeIds.Count || nodeIds.Distinct(StringComparer.Ordinal).Count() != nodeIds.Count)
                    throw new ArgumentException("EdgeID and NodeIDs must contain distinct IDs.");
                foreach (var id in nodeIds)
                    if (!graph.Nodes.Any(n => n.Id == id)) throw new ArgumentException("NodeID not found: " + id);
                foreach (var id in edgeIds)
                    if (!graph.Members.Any(m => m.Id == id) && !(ruleId == "articulateChainToStock" &&
                        graph.Members.Any(m => m.Id != null && m.Id.StartsWith(id + ".s", StringComparison.Ordinal))))
                        throw new ArgumentException("EdgeID not found: " + id);

                Point3d desired = Point3d.Unset;
                bool gotDesired = DA.GetData(5, ref desired);
                if (gotDesired)
                {
                    if (!desired.IsValid) throw new ArgumentException("P contains invalid coordinates.");
                    if (ruleId != "addNodeToStock" && ruleId != "splitEdgeToPoint")
                        throw new ArgumentException("P is used by Addnode and Splitedge.");
                    effective[ruleId == "addNodeToStock" ? "targetPoint" : "foldAt"] = new JArray(desired.X, desired.Y, desired.Z);
                }
                string targetId = string.Join(",", edgeIds);
                if (ruleId == "addNodeToStock")
                {
                    if (nodeIds.Count > 0)
                    {
                        if (nodeIds.Count != 3) throw new ArgumentException("Addnode requires exactly three anchor NodeIDs.");
                        effective.Remove("points"); effective["corners"] = new JArray(nodeIds);
                    }
                    else if (_legacyAnchorsRemoved && effective["points"] == null && effective["corners"] == null)
                        throw new ArgumentException("Select three anchor NodeIDs. The former Position input was removed; include its anchors in Recognize first.");
                }
                else if (ruleId == "splitEdgeToPoint")
                {
                    if (edgeIds.Count != 1) throw new ArgumentException("Splitedge requires exactly one EdgeID.");
                    if (nodeIds.Count > 0) { effective.Remove("points"); effective["to"] = new JArray(nodeIds); }
                }
                else if (ruleId == "relocateMember" && edgeIds.Count > 0 && nodeIds.Count > 0)
                {
                    if (edgeIds.Count != 1 || nodeIds.Count != 2)
                        throw new ArgumentException("relocateMember requires one EdgeID and two destination NodeIDs.");
                    targetId = string.Join(",", edgeIds.Concat(nodeIds));
                }
                else if (nodeIds.Count > 0)
                {
                    if (edgeIds.Count > 0) throw new ArgumentException("Choose either EdgeID or NodeIDs for this rule.");
                    targetId = string.Join(",", nodeIds);
                }

                double radius = .5; DA.GetData(6, ref radius);
                if (!Finite(radius) || radius < 0) throw new ArgumentException("Radius must be a finite distance >= 0.");
                bool explicitRadius = Params.Input[6].SourceCount > 0 || Math.Abs(radius - .5) > 1e-12;
                if (gotDesired || explicitRadius)
                {
                    if (ruleId != "addNodeToStock" && ruleId != "splitEdgeToPoint")
                        throw new ArgumentException("Radius is used by Addnode and Splitedge.");
                    effective["searchRadius"] = radius;
                }
                effective["averageLoad"] = average;
                effectiveJson = effective.ToString(Newtonsoft.Json.Formatting.Indented);
                if (targetId.Length == 0 && ruleId == "dedupeMembers") targetId = "*";
                if (targetId.Length == 0 && ruleId != "addNodeToStock" && ruleId != "dedupeMembers")
                    throw new ArgumentException("Supply EdgeID or NodeIDs for this rule.");

                var stock = StockInput.Read(DA, 1, this);
                var result = GrammarRules.Apply(GraphWorkflow.Snapshot(graph), ruleId, targetId, effective, stock);
                if (result?.Graph == null)
                {
                    notes.AddRange(result?.Warnings ?? new List<string> { "Rule did not apply." });
                    Emit(DA, graph, effectiveJson, "Rejected", notes, timer.Elapsed.TotalMilliseconds); return;
                }
                bool changed = GraphWorkflow.ApplySuccessfulRule(graph, result, ruleId, targetId, effectiveJson, average);
                notes.AddRange(result.Warnings);
                Emit(DA, changed ? result.Graph : graph, effectiveJson, changed ? "Applied" : "No change", notes, timer.Elapsed.TotalMilliseconds, result.Remarks);
            }
            catch (Exception ex)
            { notes.Add(ex.Message); Emit(DA, graph, effectiveJson, "Rejected", notes, timer.Elapsed.TotalMilliseconds); }
        }

        private static List<string> Tokens(IEnumerable<string> inputs) => inputs.SelectMany(x => (x ?? "").Split(
            new[] { ',', ' ', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToList();

        private void Emit(IGH_DataAccess DA, BridgeGraph graph, string effectiveParams, string status, List<string> notes, double elapsed,
            IEnumerable<string> remarks = null)
        {
            var nodes = graph.Nodes ?? new List<BridgeNode>();
            var byId = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var members = (graph.Members ?? new List<BridgeMember>()).Where(m => m.From != null && m.To != null && byId.ContainsKey(m.From) && byId.ContainsKey(m.To)).ToList();
            var loads = graph.Loads ?? new List<BridgeLoad>();
            int knownLoads = loads.Count(l => l.HasVector);
            bool averageUnavailable = _averageForReport && notes.Any(n =>
                n.StartsWith("Average Load could not", StringComparison.Ordinal) ||
                n.StartsWith("Average Load failed", StringComparison.Ordinal) ||
                n.StartsWith("Average Load requires", StringComparison.Ordinal));
            string loadMode = !_averageForReport ? "Keep original" : averageUnavailable ? "Average unavailable" : "Average";
            DA.SetData(0, JsonIO.Serialize(graph));
            DA.SetDataList(1, members.Select(m => new Line(Point(byId[m.From]), Point(byId[m.To]))));
            DA.SetDataList(2, nodes.Select(Point));
            DA.SetDataList(3, loads.Select(l => l.NodeId != null && byId.TryGetValue(l.NodeId, out var node) ? Point(node) : new Point3d(l.X, l.Y, l.Z)));
            DA.SetDataList(4, loads.Select(l => l.Fx.HasValue && l.Fy.HasValue && l.Fz.HasValue ? new GH_Vector(new Vector3d(l.Fx.Value, l.Fy.Value, l.Fz.Value)) : null));
            DA.SetData(5, elapsed);
            DA.SetDataList(6, (graph.History ?? new List<GrammarRuleHistoryStep>()).Where(h => h != null).Select(h =>
                $"{h.Index}: {GrammarRules.DisplayId(h.RuleId)} | target={h.TargetId} | +{h.AddedNodeIds?.Count ?? 0} nodes / +{h.AddedMemberIds?.Count ?? 0} edges / -{h.RemovedMemberIds?.Count ?? 0} edges\nparams: {h.ParamsJson}\n{h.Note}"));
            DA.SetDataList(7, new[] { status, "Load mode: " + loadMode,
                $"Output external loads: {loads.Count} load points; {knownLoads} known vectors; {loads.Count - knownLoads} unknown." }
                .Concat(notes).Concat(remarks ?? Enumerable.Empty<string>())
                .Concat(_migrationNotes.Select(n => "Migration: " + n)).Concat(new[] { "Params: " + effectiveParams }));
            DA.SetDataList(8, members.Select(m => m.Id));
            DA.SetDataList(9, nodes.Select(n => n.Id));
            string mode = remarks?.Any(r => r.StartsWith("Force first | Needs improvement", StringComparison.Ordinal)) == true ? " | Needs improvement" :
                remarks?.Any(r => r.StartsWith("Force first |", StringComparison.Ordinal)) == true ? " | Force first" :
                remarks?.Any(r => r.StartsWith("Stock only |", StringComparison.Ordinal)) == true ? " | Stock only" : "";
            Message = status + mode + " | " + loadMode + " | " + loads.Count + " load points" +
                (knownLoads < loads.Count ? $" | {loads.Count - knownLoads} unknown" : "");
            var warnings = notes.Where(n => !n.StartsWith("Average Load:", StringComparison.Ordinal) &&
                !n.StartsWith("Input external loads:", StringComparison.Ordinal)).Distinct().ToList();
            if (warnings.Count > 0) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, string.Join(" · ", warnings));
        }

        private static Point3d Point(BridgeNode node) => new Point3d(node.X, node.Y, node.Z);
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
