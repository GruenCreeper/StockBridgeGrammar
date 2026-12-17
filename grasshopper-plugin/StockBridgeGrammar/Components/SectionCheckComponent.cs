using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

namespace StockBridgeGrammar.Components
{
    // Checks stock length and availability, axial stress, and Euler buckling.
    // Suggests a rule and target for failing members; forces must be recomputed
    // after a geometry change. Units: lengths m, force kN, stress kPa.
    public class SectionCheckComponent : GH_Component
    {
        public SectionCheckComponent()
          : base(
                "StockBridge Section Check",
                "SBCheck",
                "Check each member against stock on length AND section/stress. " +
                "Uses signed axial forces in Graph JSON, or explicit Member IDs / Forces. " +
                "Failing members get a suggested rule (Splitedge if too " +
                "long, Addnode if over-stressed) and target id.",
                "StockBridge", "0. Helpers")
        {
        }

        public override Guid ComponentGuid =>
            new Guid("12345678-dddd-dddd-dddd-d00000000013");
        protected override Bitmap Icon => IconFactory.Assign;
        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddTextParameter   ("Graph JSON",    "G",  "Graph JSON (members, ideally with assignedStockId).", GH_ParamAccess.item);
            p.AddTextParameter   ("Stock JSON",    "S",  StockInput.Description, GH_ParamAccess.tree);
            p.AddTextParameter   ("Member IDs",    "Id", "Legacy explicit force override: unique member IDs parallel to Forces. Leave both empty to use Graph forces.", GH_ParamAccess.list);
            p[2].Optional = true;
            p.AddNumberParameter ("Forces",        "F",  "Axial force per member id (kN, +tension/−compression). Parallel to Member IDs.", GH_ParamAccess.list);
            p[3].Optional = true;
            p.AddNumberParameter ("Default σ",     "Sig","Fallback allowable stress (kPa) when a stock piece has none.", GH_ParamAccess.item, 14000.0);
            p[4].Optional = true;
            p.AddNumberParameter ("Eff. Length k", "k",  "Effective-length factor for the compression-buckling check (1.0 pinned-pinned, 0.5 fixed-fixed, 2.0 cantilever).", GH_ParamAccess.item, 1.0);
            p[5].Optional = true;
            // Append ports so existing canvas connections retain their indices.
            p.AddNumberParameter("Stress Limit", "SL",
                "Stress-ratio trigger threshold. Default 1.0; smaller values trigger earlier. Must be finite and > 0. Does not change the reported stress ratio or material properties.",
                GH_ParamAccess.item, 1.0);
            p[6].Optional = true;
            p.AddNumberParameter("Buckling Limit", "BL",
                "Compression buckling-ratio trigger threshold. Default 1.0; smaller values trigger earlier. Must be finite and > 0. Does not change the reported buckling ratio or material properties.",
                GH_ParamAccess.item, 1.0);
            p[7].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter  ("Member IDs",       "Id", "Member id per row.",                          GH_ParamAccess.list);
            p.AddTextParameter  ("Status",           "St", "ok / tooLong / insufficientInventory / overStressed / buckling / noForce / staleForce.", GH_ParamAccess.list);
            p.AddNumberParameter("Stress Ratio",     "R",  "Raw axial stress / allowable. Compared with Stress Limit (SL); not divided by SL. −1 if not evaluated.", GH_ParamAccess.list);
            p.AddNumberParameter("Buckling Ratio",   "Br", "Raw |F| / Euler load for compression members. Compared with Buckling Limit (BL); not divided by BL. −1 if not evaluated.", GH_ParamAccess.list);
            p.AddTextParameter  ("Suggested Rule",   "Ru", "Splitedge / Addnode / (empty if ok).", GH_ParamAccess.list);
            p.AddTextParameter  ("Suggested Target", "T",  "Target id to feed the suggested rule.",        GH_ParamAccess.list);
            p.AddTextParameter  ("Diagnose",         "Diagnose","Human-readable matching and section-check report. Suggestions require valid rule parameters and re-analysis afterwards.", GH_ParamAccess.item);
            p.AddTextParameter  ("Assigned Stock",   "As", "Physical source-piece ID per member. Multiple members may use non-overlapping cuts from one source piece; Detail shows their cut ranges.", GH_ParamAccess.list);
            p.AddTextParameter  ("Updated Graph JSON","G2","Graph JSON with source piece IDs and assignedStockStart cut offsets. Adequate offcuts are reused before opening more stock.", GH_ParamAccess.item);
            p.AddTextParameter  ("Suggested Rule",   "Nr", "One suggested rule for the first failing member. This is a suggestion, not a guarantee of a feasible or passing result. Wire to Apply.Rule.", GH_ParamAccess.item);
            p.AddTextParameter  ("Suggested EdgeID", "Nt", "Failing edge ID for Suggested Rule. Additional anchor nodes or a target point may still be required. Wire to Apply.EdgeID.", GH_ParamAccess.item);
            p.AddTextParameter  ("Detail",           "Dt", "One line PER member: status | length | force | assigned stock | stress & buckling ratios | suggested rule. Panel it to see every member's assignment & reason.", GH_ParamAccess.list);
        }

        public override bool Read(GH_IO.Serialization.GH_IReader reader)
        {
            bool result = base.Read(reader);
            StockInput.Upgrade(this, 1);
            Params.Input[0].Optional = Params.Input[1].Optional = false;
            for (int i = 2; i < Params.Input.Count; i++) Params.Input[i].Optional = true;
            Params.Input[2].Access = Params.Input[3].Access = GH_ParamAccess.list;
            var defaults = new SectionCheckComponent();
            for (int i = 0; i < Params.Output.Count && i < defaults.Params.Output.Count; i++)
                Params.Output[i].Description = defaults.Params.Output[i].Description;
            return result;
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            Message = "";
            string graphJson = null;
            if (!DA.GetData(0, ref graphJson) || string.IsNullOrWhiteSpace(graphJson))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Graph JSON is empty."); return; }

            var ids = new List<string>(); var forces = new List<double>();
            DA.GetDataList(2, ids); DA.GetDataList(3, forces);
            double defSigma = 14000.0; DA.GetData(4, ref defSigma);
            double kFactor = 1.0; DA.GetData(5, ref kFactor);
            if (!ValidLimit(defSigma) || !ValidLimit(kFactor))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Default stress and effective-length factor must be finite and greater than zero."); return; }
            double stressLimit = 1.0;
            double bucklingLimit = 1.0;
            bool gotStressLimit = DA.GetData(6, ref stressLimit);
            bool gotBucklingLimit = DA.GetData(7, ref bucklingLimit);
            if (!gotStressLimit || !gotBucklingLimit || !ValidLimit(stressLimit) || !ValidLimit(bucklingLimit))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    "Stress Limit (SL) and Buckling Limit (BL) must be finite numbers greater than 0.");
                return;
            }

            BridgeGraph g; List<StockItem> stock;
            try { g = JsonIO.DeserializeGraph(graphJson); stock = StockInput.Read(DA, 1, this); }
            catch (Exception ex) { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "JSON parse failed: " + ex.Message); return; }

            g.StressLimit = stressLimit;
            g.BucklingLimit = bucklingLimit;
            g.EffectiveLengthFactor = kFactor;
            g.DefaultAllowableStress = defSigma;

            if (g.Nodes == null || g.Members == null ||
                g.Nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id) ||
                    !Finite(n.X) || !Finite(n.Y) || !Finite(n.Z)) ||
                g.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != g.Nodes.Count ||
                g.Members.Any(m => m == null || string.IsNullOrWhiteSpace(m.Id)) ||
                g.Members.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != g.Members.Count)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Graph must contain unique, non-empty node and member IDs."); return; }
            var nodeById = g.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            if (g.Members.Any(m => string.IsNullOrWhiteSpace(m.From) || string.IsNullOrWhiteSpace(m.To) ||
                !nodeById.ContainsKey(m.From) || !nodeById.ContainsKey(m.To) || !Finite(m.Length)))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Each member must join two existing nodes and have a finite material length."); return; }
            foreach (var member in g.Members)
            {
                if (member.Length <= 1e-9) member.Length = Dist(nodeById[member.From], nodeById[member.To]);
                if (member.Length <= 1e-9)
                { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Zero-length members cannot be checked."); return; }
                // Coordinates and lengths may have been rounded independently
                // to four decimals. A larger deficit means stale geometry; it
                // must not pass a check using the old, shorter demand.
                double endpointDistance = Dist(nodeById[member.From], nodeById[member.To]);
                if (member.Length + 0.00025 < endpointDistance)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                        $"Member {member.Id} records length {member.Length:G8}, shorter than its endpoint distance {endpointDistance:G8}. Re-import the current geometry and forces before checking.");
                    return;
                }
            }

            bool explicitForces = ids.Count > 0 || forces.Count > 0 ||
                Params.Input[2].SourceCount > 0 || Params.Input[3].SourceCount > 0;
            var memberIds = new HashSet<string>(g.Members.Select(m => m.Id), StringComparer.Ordinal);
            if (explicitForces && (ids.Count == 0 || ids.Count != forces.Count ||
                ids.Any(id => string.IsNullOrWhiteSpace(id) || !memberIds.Contains(id)) ||
                ids.Distinct(StringComparer.Ordinal).Count() != ids.Count ||
                forces.Any(f => double.IsNaN(f) || double.IsInfinity(f))))
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Member IDs / Forces must be equal-length lists of unique existing member IDs and finite signed values. No values were applied."); return; }

            bool stale = string.Equals(g.AnalysisState, "stale", StringComparison.OrdinalIgnoreCase) ||
                (g.AnalysisRevision.HasValue && g.AnalysisRevision.Value != g.Revision);
            var forceOf = new Dictionary<string, double>(StringComparer.Ordinal);
            if (stale)
            {
                GraphWorkflow.InvalidateAnalysis(g);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Analysis is stale. Only stock length/availability is checked. Re-analyse the latest geometry and import it through Recognize with Existing Graph before a section check.");
            }
            else if (explicitForces)
            {
                // An explicit list is one force snapshot; never mix unlisted
                // members with forces left over from another analysis.
                GraphWorkflow.InvalidateAnalysis(g);
                for (int i = 0; i < ids.Count; i++) forceOf.Add(ids[i], forces[i]);
                foreach (var member in g.Members)
                    member.Force = forceOf.TryGetValue(member.Id, out var force) ? (double?)force : null;
                g.AnalysisState = forceOf.Count == g.Members.Count ? "current" : "missing";
                g.AnalysisRevision = g.Revision;
            }
            else
            {
                foreach (var member in g.Members)
                    if (member.Force.HasValue && !double.IsNaN(member.Force.Value) && !double.IsInfinity(member.Force.Value))
                        forceOf.Add(member.Id, member.Force.Value);
                    else member.Force = null;
                g.AnalysisState = forceOf.Count > 0 && forceOf.Count == g.Members.Count ? "current" : "missing";
                g.AnalysisRevision = forceOf.Count > 0 ? (int?)g.Revision : null;
            }

            if (stock.Count == 0) { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "stock is empty."); return; }
            var usableStock = stock.Where(s => s.Count > 0).ToList();
            if (usableStock.Count == 0) { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "stock contains no available physical pieces (all counts are zero)."); return; }
            double maxStockLen = usableStock.Max(s => s.Length);

            double Stress(BridgeMember member, StockItem item) =>
                AxialCheck.Stress(forceOf[member.Id], item, defSigma);
            double Buckling(BridgeMember member, StockItem item) =>
                AxialCheck.Buckling(forceOf[member.Id], member.Length, item, kFactor);
            bool Passes(BridgeMember member, StockItem item) =>
                Stress(member, item) <= stressLimit + 1e-6 && Buckling(member, item) <= bucklingLimit + 1e-6;

            // Plan every cut together: a free interval may serve several members,
            // but no two members may occupy the same part of a physical piece.
            // Section eligibility remains per member, so packing cannot conceal
            // an inadequate section by borrowing an unrelated material's checks.
            var hasPassingStock = g.Members.ToDictionary(m => m.Id, m =>
                !forceOf.ContainsKey(m.Id) || usableStock.Any(s => s.Length >= m.Length - 1e-6 && Passes(m, s)));
            var fallbackArea = g.Members.ToDictionary(m => m.Id, m => usableStock
                .Where(s => s.Length >= m.Length - 1e-6).Select(s => s.Area).DefaultIfEmpty(0).Max());
            StockCutPlan plan;
            try
            {
                plan = StockCutPlanner.Plan(g.Members, stock, (member, item) =>
                    !forceOf.ContainsKey(member.Id) || (hasPassingStock[member.Id]
                        ? Passes(member, item) : item.Area >= fallbackArea[member.Id] - 1e-12),
                    preserveExisting: true);
                plan.ApplyTo(g.Members);
            }
            catch (Exception error)
            { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Cut plan: " + error.Message); return; }

            var oId = new List<string>(); var oSt = new List<string>(); var oR = new List<double>();
            var oBr = new List<double>(); var oRule = new List<string>(); var oTgt = new List<string>();
            var oDetail = new List<string>();
            var report = new System.Text.StringBuilder();
            if (plan.Repacked) report.AppendLine("Cut plan was repacked to fit the current inventory and member checks.");
            foreach (var note in plan.Warnings) report.AppendLine(note);
            int nLong = 0, nInventory = 0, nStress = 0, nBuck = 0, nOk = 0, nNoForce = 0;
            var oAssigned = new List<string>();

            foreach (var m in g.Members)
            {
                double len = m.Length;
                string status, rule = "", target = "", assigned = "";
                double ratio = -1, bRatio = -1;
                plan.Allocations.TryGetValue(m.Id, out var chosen);
                if (chosen == null && len > maxStockLen + 1e-6)
                {
                    status = "tooLong"; rule = "splitEdgeToPoint"; target = m.Id; nLong++;
                    report.AppendLine($"• {m.Id}: tooLong  {len:F2}m > {maxStockLen:F2}m → Splitedge");
                }
                else if (chosen == null)
                {
                    status = "insufficientInventory"; rule = "addNodeToStock"; target = m.Id; nInventory++;
                    report.AppendLine($"• {m.Id}: insufficientInventory  no compatible non-overlapping stock interval fits {len:F2}m → Addnode");
                }
                else if (!forceOf.TryGetValue(m.Id, out var force))
                {
                    assigned = chosen.PieceId;
                    status = stale ? "staleForce" : "noForce"; nNoForce++;
                }
                else
                {
                    assigned = chosen.PieceId;
                    ratio = Stress(m, chosen.Stock); bRatio = Buckling(m, chosen.Stock);
                    if (ratio <= stressLimit + 1e-6 && bRatio <= bucklingLimit + 1e-6)
                    { status = "ok"; nOk++; }
                    else if (force < 0 && bRatio > bucklingLimit + 1e-6 &&
                        (ratio <= stressLimit + 1e-6 || bRatio / bucklingLimit >= ratio / stressLimit))
                    {
                        status = "buckling"; rule = "splitEdgeToPoint"; target = m.Id; nBuck++;
                        report.AppendLine($"• {m.Id}: buckling  F={force:F1}kN(compr), L={len:F2}m, ratio {bRatio:F2} > limit {bucklingLimit:G6} ({chosen.PieceId}) → Splitedge (shorten)");
                    }
                    else
                    {
                        status = "overStressed"; rule = "addNodeToStock"; target = m.Id; nStress++;
                        report.AppendLine($"• {m.Id}: overStressed  F={force:F1}kN, ratio {ratio:F2} > limit {stressLimit:G6} ({chosen.PieceId}) → Addnode");
                    }
                }

                rule = GrammarRules.DisplayId(rule);
                m.CheckStatus = status; m.CheckRevision = g.Revision;
                m.StressRatio = ratio >= 0 && Finite(ratio) ? (double?)ratio : null;
                m.BucklingRatio = bRatio >= 0 && Finite(bRatio) ? (double?)bRatio : null;
                m.Utilization = m.StressRatio.HasValue ? Math.Max(m.StressRatio.Value, m.BucklingRatio ?? 0) : (double?)null;
                m.Status = status == "ok" ? "ok" : status == "overStressed" || status == "buckling" ? "unsafe" :
                    status == "noForce" || status == "staleForce" ? "unchecked" : "unresolved";
                oId.Add(m.Id); oSt.Add(status); oR.Add(Math.Round(ratio, 3)); oBr.Add(Math.Round(bRatio, 3));
                oRule.Add(rule); oTgt.Add(target); oAssigned.Add(assigned);
                string fstr = forceOf.TryGetValue(m.Id, out var fv) ? $"{fv:F0}kN" : "—";
                string cut = chosen == null ? "" : $" [{chosen.Start:F3}–{chosen.End:F3}m]";
                oDetail.Add($"{m.Id}: {status}  | L={len:F2}m  F={fstr}  → {(string.IsNullOrEmpty(assigned) ? "—" : assigned)}{cut}" +
                    (ratio >= 0 ? $"  | stress {ratio:F2} (limit {stressLimit:G6})" : "") +
                    (bRatio >= 0 ? $", buckling {bRatio:F2} (limit {bucklingLimit:G6})" : "") +
                    (string.IsNullOrEmpty(rule) ? "" : $"  ⇒ {rule}"));
            }
            report.AppendLine($"Cut plan: {plan.Allocations.Values.Select(a => a.PieceId).Distinct().Count()} physical source pieces for {plan.Allocations.Count} member cuts. Saw kerf is not included.");

            var head = $"Section check: {g.Members.Count} members → ok {nOk}, tooLong {nLong}, insufficientInventory {nInventory}, overStressed {nStress}, buckling {nBuck}, noForce {nNoForce}\n" +
                $"Limits: stress {stressLimit:G6}, buckling {bucklingLimit:G6}. Analysis: {(stale ? "stale / re-analysis required" : forceOf.Count + "/" + g.Members.Count + " forces available")}\n";
            DA.SetDataList(0, oId);
            DA.SetDataList(1, oSt);
            DA.SetDataList(2, oR);
            DA.SetDataList(3, oBr);
            DA.SetDataList(4, oRule);
            DA.SetDataList(5, oTgt);
            string checkSummary = nNoForce > 0
                ? "Section checks are incomplete because forces are missing or stale.\n"
                : nLong + nInventory + nStress + nBuck == 0 ? "All members pass the configured stock and section checks.\n" : "";
            DA.SetData    (6, head + checkSummary + report.ToString() +
                "\nRules are suggestions. Complete their required inputs and recompute forces after each geometry change.");
            DA.SetDataList(7, oAssigned);
            DA.SetData    (8, JsonIO.Serialize(g));
            // the single next fix = first member with a suggested rule
            int firstFix = oRule.FindIndex(r => !string.IsNullOrEmpty(r));
            DA.SetData(9, firstFix >= 0 ? oRule[firstFix] : "");
            DA.SetData(10, firstFix >= 0 ? oTgt[firstFix] : "");
            DA.SetDataList(11, oDetail);

            if (nLong + nInventory + nStress + nBuck > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"{nLong + nInventory + nStress + nBuck} member(s) need a rule (tooLong {nLong}, insufficientInventory {nInventory}, overStressed {nStress}, buckling {nBuck}).");
        }

        private static bool ValidLimit(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static double Dist(BridgeNode a, BridgeNode b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
