using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

var passed = 0;
Check("Spatial node joins loads, optional anchors do not", () =>
{
    var before = Initial();
    var result = AddedNode(before);
    Require(GraphWorkflow.ApplySuccessfulRule(before, result, "addNodeToStock", "N0,N1,N2", "{\"minHeight\":0.01}", true), "actual rule change");
    var after = result.Graph;
    Require(after.Loads.Count == 3 && after.Loads.Single(l => l.NodeId == "H3") != null, "main node load point");
    Require(after.Loads.All(l => l.NodeId != "P4"), "free anchor does not become load point");
    foreach (var load in after.Loads)
    {
        Near(load.Fx.Value, 2.0 / 3.0); Near(load.Fy.Value, 2); Near(load.Fz.Value, -10);
    }
    Near(after.Loads.Sum(l => l.Fx.Value), 2);
    Near(after.Loads.Sum(l => l.Fy.Value), 6);
    Near(after.Loads.Sum(l => l.Fz.Value), -30);
    Require(after.Revision == 8 && after.AnalysisState == "stale" && after.AnalysisRevision == null, "analysis revision invalidated");
    Require(after.Members.All(m => m.Force == null && m.Utilization == null && m.CheckStatus == null && m.StressRatio == null && m.BucklingRatio == null && m.CheckRevision == null && m.Status == null), "all old analysis/check data cleared");
    Require(after.History.Count == 2 && after.History[1].Index == 5 && after.History[1].Revision == 8, "history accumulated");
    Require(after.History[1].ParamsJson.Contains("minHeight"), "effective params retained");
    Require(before.Nodes.Count == 3 && before.Loads.Count == 2 && before.Members[0].Force == 12, "before snapshot unchanged");
});

Check("Average off preserves the original load set and vectors", () =>
{
    var before = Initial();
    var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "addNodeToStock", "", "{}", false);
    Require(result.Graph.Loads.Count == before.Loads.Count && result.Graph.Loads.All(l => l.NodeId != "H3"),
        "new node remains unloaded");
    Require(JsonIO.Serialize(result.Graph.Loads) == JsonIO.Serialize(before.Loads), "original load values retained");
    Require(result.Warnings.All(w => !w.Contains("unknown") && !w.Contains("Average Load could not")),
        "keeping original loads does not invent a missing-load warning");
});

Check("Average-off node addition with no original loads remains unloaded", () =>
{
    var before = Initial(); before.Loads.Clear();
    var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "Addnode", "", "{}", false);
    Require(result.Graph.Loads.Count == 0, "empty original load model retained");
    Require(result.Warnings.All(w => !w.Contains("Average Load") && !w.Contains("unknown")),
        "unloaded mode creates no average-load warning");
});

Check("Average off retains separate original loads at a coincident application point", () =>
{
    var before = Initial();
    before.Loads.Add(new BridgeLoad { Id = "L2", NodeId = "N0", Fx = 0, Fy = 0, Fz = -3 });
    string original = JsonIO.Serialize(before.Loads);
    var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "Addnode", "", "{}", false);
    Require(JsonIO.Serialize(result.Graph.Loads) == original, "original entries were merged, removed or redistributed");
});

Check("Unknown original force prevents redistribution", () =>
{
    var before = Initial();
    before.Loads[0].Fx = null;
    string originalLoads = JsonIO.Serialize(before.Loads);
    var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "addNodeToStock", "", "{}", true);
    Require(result.Graph.Loads[0].Fx == null && result.Graph.Loads.Last().Fx == null, "unknown remains unknown");
    Near(result.Graph.Loads[1].Fz.Value, -18);
    Require(JsonIO.Serialize(result.Graph.Loads.Take(2).ToList()) == originalLoads, "failed redistribution altered an original vector");
    Require(result.Warnings.Any(w => w.Contains("L0") && w.Contains("N0")), "incomplete diagnostic identifies the unknown original load and node");
    Require(JsonIO.Serialize(before.Loads) == originalLoads, "failed redistribution mutated the source graph");
});

Check("No original loads never implies zero total load", () =>
{
    var before = Initial(); before.Loads.Clear();
    var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "addNodeToStock", "", "{}", true);
    Require(result.Graph.Loads.Count == 1 && !result.Graph.Loads[0].HasVector, "new point retained without invented total");
    Require(result.Warnings.Any(w => w.Contains("input Graph contains 0 original load points") && w.Contains("ExtForceLn")),
        "empty-source diagnostic distinguishes missing original loads and explains how to import them");
});

Check("Opposing loads are retained when Average would cancel them", () =>
{
    foreach (string rule in new[] { "Addnode", "Splitedge" })
    {
        var before = Initial();
        for (int i = 3; i < 8; i++) before.Nodes.Add(new BridgeNode { Id = "N" + i, X = i });
        before.Loads = before.Nodes.Select((n, i) => new BridgeLoad {
            Id = "L" + i, NodeId = n.Id, X = n.X, Y = n.Y, Z = n.Z,
            Fx = 0, Fy = 0, Fz = i < 4 ? 7.5 : -7.5
        }).ToList();
        string originalLoads = JsonIO.Serialize(before.Loads);
        var result = AddedNode(before);
        Require(GraphWorkflow.ApplySuccessfulRule(before, result, rule, "", "{}", true), "geometry still applies");
        Require(result.Graph.Nodes.Count == 10 && result.Graph.Loads.Count == 8,
            "mixed load refusal must leave the new geometry unloaded and preserve eight original loads");
        Require(JsonIO.Serialize(result.Graph.Loads) == originalLoads, "opposing forces or original load locations were changed");
        Require(result.Warnings.Any(w => w.Contains("mixed directions")), "mixed-direction refusal is not explained");
        Near(result.Graph.Loads.Sum(l => l.Fz.Value), 0);
        Near(result.Graph.Loads.Sum(l => Math.Abs(l.Fz.Value)), 60);
        Require(JsonIO.Serialize(before.Loads) == originalLoads, "mixed average mutated its source");
    }
});

Check("Unequal opposing and perpendicular forces cannot be silently averaged", () =>
{
    foreach (var vectors in new[] {
        new[] { new[] { 0.0, 0, -100 }, new[] { 0.0, 0, 1 } },
        new[] { new[] { 0.0, 0, -7.5 }, new[] { 0.0, 0, 7.5 + 1e-12 } },
        new[] { new[] { 10.0, 0, 0 }, new[] { 0.0, 10, 0 } },
        new[] { new[] { 0.0, 0, -1e200 }, new[] { 0.0, 0, 1e-200 } },
        new[] { new[] { 0.0, 0, -1e-200 }, new[] { 1e-200, 0, 0 } }
    })
    {
        var graph = Initial();
        for (int i = 0; i < vectors.Length; i++)
        { graph.Loads[i].Fx = vectors[i][0]; graph.Loads[i].Fy = vectors[i][1]; graph.Loads[i].Fz = vectors[i][2]; }
        string original = JsonIO.Serialize(graph.Loads);
        Require(!GraphWorkflow.RedistributeLoads(graph, out var diagnostic), "mixed directions must refuse even with a nonzero resultant");
        Require(diagnostic.Contains("mixed directions"), "mixed directions diagnosis missing");
        Require(JsonIO.Serialize(graph.Loads) == original, "refused direct average changed original vectors");
    }
});

Check("Mixed coincident loads remain separate when averaging is refused", () =>
{
    var before = Initial();
    before.Loads[0].Fx = 0; before.Loads[0].Fy = 0; before.Loads[0].Fz = -7.5;
    before.Loads[1].NodeId = "N0"; before.Loads[1].X = 0;
    before.Loads[1].Fx = 0; before.Loads[1].Fy = 0; before.Loads[1].Fz = 7.5;
    string original = JsonIO.Serialize(before.Loads);
    var result = AddedNode(before);
    Require(GraphWorkflow.ApplySuccessfulRule(before, result, "Addnode", "", "{}", true), "geometry applies");
    Require(JsonIO.Serialize(result.Graph.Loads) == original,
        "mixed coincident entries were merged to zero before the average guard");
    Require(result.Warnings.Any(w => w.Contains("mixed directions")), "mixed coincident refusal diagnosis missing");
});

Check("Codirectional loads remain valid at tiny and huge scales", () =>
{
    foreach (double magnitude in new[] { 1e-200, 1e-12, 1.0, 1e200 })
    {
        var graph = Initial();
        graph.Loads[0].Fx = magnitude; graph.Loads[0].Fy = 2 * magnitude; graph.Loads[0].Fz = -3 * magnitude;
        graph.Loads[1].Fx = 2 * magnitude; graph.Loads[1].Fy = 4 * magnitude; graph.Loads[1].Fz = -6 * magnitude;
        Require(GraphWorkflow.RedistributeLoads(graph, out _), "same direction refused at scale " + magnitude);
        foreach (var load in graph.Loads)
        {
            Require(load.HasVector && double.IsFinite(load.Fx.Value) && double.IsFinite(load.Fy.Value) && double.IsFinite(load.Fz.Value),
                "finite codirectional loads produced invalid vectors");
            Require(Math.Abs(load.Fx.Value / magnitude - 1.5) < 1e-12 &&
                Math.Abs(load.Fy.Value / magnitude - 3) < 1e-12 &&
                Math.Abs(load.Fz.Value / magnitude + 4.5) < 1e-12, "codirectional force components were not conserved");
        }
    }
});

Check("Known zero loads do not obstruct codirectional or all-zero averages", () =>
{
    foreach (bool allZero in new[] { false, true })
    {
        var graph = Initial();
        graph.Loads[0].Fx = 0; graph.Loads[0].Fy = 0; graph.Loads[0].Fz = allZero ? 0 : -12;
        graph.Loads[1].Fx = 0; graph.Loads[1].Fy = 0; graph.Loads[1].Fz = 0;
        Require(GraphWorkflow.RedistributeLoads(graph, out _), "known zero vectors were mistaken for mixed/unknown loads");
        Require(graph.Loads.All(l => l.HasVector && l.Fx == 0 && l.Fy == 0 && l.Fz == (allZero ? 0 : -6)),
            "zero/vector average invented a direction or unknown force");
    }
});

Check("Removed load node retains world location and force", () =>
{
    var before = Initial();
    var graph = GraphWorkflow.Snapshot(before);
    graph.Nodes.RemoveAll(n => n.Id == "N0"); graph.Members.Clear();
    var result = new GrammarRuleResult { Graph = graph, Step = new GrammarRuleHistoryStep { RuleId = "removeNode" } };
    GraphWorkflow.ApplySuccessfulRule(before, result, "removeNode", "N0", "{}", false);
    var load = graph.Loads.Single(l => l.Id == "L0");
    Require(load.NodeId == null, "removed attachment cleared");
    Near(load.X, 0); Near(load.Y, 0); Near(load.Z, 0); Near(load.Fz.Value, -12);
    Require(result.Warnings.Any(w => w.Contains("previous world position")), "orphan diagnostic");
    Require(graph.History.Last().RemovedNodeIds.SequenceEqual(new[] { "N0" }), "removed node in history");
});

Check("Moved loaded node carries its point and keeps its vector", () =>
{
    var before = Initial(); var graph = GraphWorkflow.Snapshot(before); graph.Nodes[0].Z = 0.25;
    var result = new GrammarRuleResult { Graph = graph };
    GraphWorkflow.ApplySuccessfulRule(before, result, "shiftNodeToMatchStock", "N0", "{}", false);
    Near(graph.Loads[0].Z, 0.25); Near(graph.Loads[0].Fz.Value, -12);
});

Check("Rejected rule leaves graph and history unchanged", () =>
{
    var before = Initial(); string original = JsonIO.Serialize(before);
    Require(!GraphWorkflow.ApplySuccessfulRule(before, new GrammarRuleResult(), "addNodeToStock", "", "{}", true), "failure result");
    Require(JsonIO.Serialize(before) == original, "no failure mutations");
});

Check("Pure no-op preserves revision and current analysis", () =>
{
    var before = Initial(); var graph = GraphWorkflow.Snapshot(before);
    var result = new GrammarRuleResult { Graph = graph, Step = new GrammarRuleHistoryStep { RuleId = "dedupeMembers" } };
    Require(!GraphWorkflow.ApplySuccessfulRule(before, result, "dedupeMembers", "all", "{}", false), "no actual geometry change");
    Require(graph.Revision == 7 && graph.History.Count == 1 && graph.AnalysisState == "current" && graph.AnalysisRevision == 7, "no-op state preserved");
    Near(graph.Members[0].Force.Value, 12);
});

Check("Actual redistribution without topology change invalidates analysis", () =>
{
    var before = Initial(); var graph = GraphWorkflow.Snapshot(before);
    Require(GraphWorkflow.ApplySuccessfulRule(before, new GrammarRuleResult { Graph = graph }, "dedupeMembers", "all", "{}", true), "load model changed");
    Require(graph.Revision == 8 && graph.AnalysisState == "stale", "new loads need new analysis");
    Near(graph.Loads[0].Fz.Value, -15); Near(graph.Loads[1].Fz.Value, -15);
});

Check("Already equal redistribution is a no-op", () =>
{
    var before = Initial();
    Require(GraphWorkflow.RedistributeLoads(before, out _), "initial equalization");
    var graph = GraphWorkflow.Snapshot(before);
    Require(!GraphWorkflow.ApplySuccessfulRule(before, new GrammarRuleResult { Graph = graph }, "dedupeMembers", "all", "{}", true), "no new revision");
    Require(graph.Revision == 7 && graph.AnalysisState == "current", "analysis retained");
});

Check("Load import maps nodes and rejects ambiguous locations", () =>
{
    var graph = Initial();
    var diagnostics = GraphWorkflow.InitializeLoads(graph, new[] { new BridgeLoad { X = 1, Y = 0, Z = 0, Fx = 0, Fy = 0, Fz = -3 } });
    Require(graph.Loads[0].NodeId == "N1" && diagnostics.Count == 0, "unique node match");
    graph.Nodes.Add(new BridgeNode { Id = "Duplicate", X = 1 });
    diagnostics = GraphWorkflow.InitializeLoads(graph, new[] { new BridgeLoad { X = 1, Fx = double.NaN, Fy = 0, Fz = -3 } });
    Require(graph.Loads[0].NodeId == null && graph.Loads[0].Fx == null, "ambiguous and invalid inputs not invented");
    Require(diagnostics.Any(w => w.Contains("multiple nodes")) && diagnostics.Any(w => w.Contains("unknown")), "import diagnostics");
});

Check("Legacy JSON remains readable and new workflow state round-trips", () =>
{
    var legacy = JsonIO.DeserializeGraph("{\"nodes\":[],\"members\":[]}");
    Require(legacy.Loads.Count == 0 && legacy.History.Count == 0 && legacy.Revision == 0 && legacy.AnalysisState == "missing", "legacy defaults");
    var before = Initial(); var result = AddedNode(before);
    GraphWorkflow.ApplySuccessfulRule(before, result, "addNodeToStock", "N0,N1,N2", "{}", true);
    var roundtrip = JsonIO.DeserializeGraph(JsonIO.Serialize(result.Graph));
    Require(roundtrip.Revision == 8 && roundtrip.Loads.Count == 3 && roundtrip.History.Count == 2 && roundtrip.History.Last().ParamsJson == "{}", "state retained through graph JSON");
});

Check("Duplicate load locations merge vectors before averaging", () =>
{
    var graph = Initial();
    var loads = new[]
    {
        new BridgeLoad { Id = "A", NodeId = "N0", Fx = 0, Fy = 0, Fz = -4 },
        new BridgeLoad { Id = "B", NodeId = "N0", Fx = 0, Fy = 0, Fz = -6 },
        new BridgeLoad { Id = "C", NodeId = "N1", X = 1, Fx = 0, Fy = 0, Fz = -10 }
    };
    var diagnostics = GraphWorkflow.InitializeLoads(graph, loads);
    Require(graph.Loads.Count == 2 && diagnostics.Any(w => w.Contains("merged")), "same-node entries merged");
    Near(graph.Loads[0].Fz.Value, -10);
    Require(GraphWorkflow.RedistributeLoads(graph, out _), "redistribution");
    Require(graph.Loads.Count == 2, "unique location count");
    Near(graph.Loads[0].Fz.Value, -10); Near(graph.Loads[1].Fz.Value, -10);
    graph.Loads = loads.ToList();
    Require(GraphWorkflow.RedistributeLoads(graph, out _), "direct API also merges duplicate locations");
    Require(graph.Loads.Count == 2, "direct API unique count");
    Near(graph.Loads[0].Fz.Value, -10); Near(graph.Loads[1].Fz.Value, -10);
});

Check("Duplicate point with unknown vector never invents its combined load", () =>
{
    var graph = Initial();
    GraphWorkflow.InitializeLoads(graph, new[]
    {
        new BridgeLoad { NodeId = "N0", Fx = 0, Fy = 0, Fz = -4 },
        new BridgeLoad { NodeId = "N0", Fx = 0, Fy = 0 }
    });
    Require(graph.Loads.Count == 1 && !graph.Loads[0].HasVector && graph.Loads[0].Fz == null, "unknown merged vector");
    Require(!GraphWorkflow.RedistributeLoads(graph, out _), "incomplete total refused");
});

Check("Rules with no loads do not emit an irrelevant average-load warning", () =>
{
    var before = Initial(); before.Loads.Clear();
    var graph = GraphWorkflow.Snapshot(before); graph.Nodes[0].Y = 0.25;
    var result = new GrammarRuleResult { Graph = graph };
    GraphWorkflow.ApplySuccessfulRule(before, result, "shiftNodeToMatchStock", "N0", "{}", true);
    Require(result.Warnings.All(w => !w.Contains("Average Load")), "no empty-load warning");
});

Check("Material-only rule changes are retained and invalidate previous checks", () =>
{
    var before = Initial(); var graph = GraphWorkflow.Snapshot(before);
    graph.Members[0].AssignedStockId = "S";
    graph.Members[0].AssignedStockPieceId = "S#2";
    graph.Members[0].Waste = .5;
    var result = new GrammarRuleResult { Graph = graph, Step = new GrammarRuleHistoryStep { RuleId = "shiftNodeToMatchStock", Note = "Changed assigned material." } };
    Require(GraphWorkflow.ApplySuccessfulRule(before, result, "shiftNodeToMatchStock", "N0", "{}", false), "material change is an applied operation");
    Require(graph.Members[0].AssignedStockPieceId == "S#2" && graph.Members[0].Waste == .5, "assignment and offcut retained");
    Require(graph.Revision == 8 && graph.History.Count == 2 && graph.AnalysisState == "stale" && graph.Members[0].Force == null && graph.Members[0].CheckStatus == null,
        "material change records history and clears old force/check state");
    Require(before.Members[0].AssignedStockId == null && before.Members[0].Force == 12, "input graph remains unchanged");
});

Check("Changing only the physical stock piece is not discarded as a no-op", () =>
{
    var before = Initial(); before.Members[0].AssignedStockId = "S"; before.Members[0].AssignedStockPieceId = "S#1"; before.Members[0].Waste = .5;
    var graph = GraphWorkflow.Snapshot(before); graph.Members[0].AssignedStockPieceId = "S#2";
    Require(GraphWorkflow.ApplySuccessfulRule(before, new GrammarRuleResult { Graph = graph }, "shiftNodeToMatchStock", "N0", "{}", false), "piece-only reassignment applied");
    Require(graph.Members[0].AssignedStockPieceId == "S#2" && graph.Revision == 8 && graph.AnalysisState == "stale", "new physical allocation retained");
});

Check("Public rule aliases preserve load growth and canonical history", () =>
{
    var before = Initial(); var added = AddedNode(before); added.Step.RuleId = "Addnode";
    Require(GraphWorkflow.ApplySuccessfulRule(before, added, "aDdNoDe", "N0,N1,N2", "{}", true), "public Addnode applied");
    Require(added.Graph.Loads.Count == 3 && added.Graph.Loads.Any(l => l.NodeId == "H3"), "alias retains new-node load point");
    Require(added.Graph.History.Last().RuleId == "addNodeToStock" && added.Graph.History.Last().RuleName == "Addnode", "canonical ID and short public name retained");
    var split = GraphWorkflow.Snapshot(before); split.Nodes[0].Z = .1;
    var splitResult = new GrammarRuleResult { Graph = split, Step = new GrammarRuleHistoryStep { RuleId = "sPlItEdGe" } };
    Require(GraphWorkflow.ApplySuccessfulRule(before, splitResult, "Splitedge", "M0", "{}", false), "public Splitedge applied");
    Require(split.History.Last().RuleId == "splitEdgeToPoint" && split.History.Last().RuleName == "Splitedge" && split.Loads.Count == 2,
        "split alias records the short public name without inventing a new load");
});

foreach (string rule in new[] { "Splitedge", "splitEdgeToPoint" })
foreach (bool average in new[] { true, false })
Check($"Split load points: {rule}, Average={average}", () =>
{
    var before = Initial();
    var result = AddedNode(before);
    result.Step.RuleId = rule;
    Require(GraphWorkflow.ApplySuccessfulRule(before, result, rule, "M0", "{}", average), "split geometry applied");
    Require(result.Graph.Loads.All(l => l.NodeId != "P4"), "auxiliary anchor was incorrectly loaded");
    if (average)
    {
        Require(result.Graph.Loads.Count == 3 && result.Graph.Loads.Count(l => l.NodeId == "H3") == 1,
            "new fold point was not added exactly once");
        foreach (var load in result.Graph.Loads)
        { Near(load.Fx.Value, 2.0 / 3.0); Near(load.Fy.Value, 2); Near(load.Fz.Value, -10); }
    }
    else Require(JsonIO.Serialize(result.Graph.Loads) == JsonIO.Serialize(before.Loads), "Average=False changed original loads");
    Near(result.Graph.Loads.Sum(l => l.Fx.Value), 2);
    Near(result.Graph.Loads.Sum(l => l.Fy.Value), 6);
    Near(result.Graph.Loads.Sum(l => l.Fz.Value), -30);
    Require(result.Graph.History.Last().RuleId == "splitEdgeToPoint" && result.Graph.History.Last().RuleName == "Splitedge",
        "split history identity lost");
    Require(before.Loads.Count == 2 && before.Nodes.Count == 3, "input graph mutated");
});

Check("Addnode then Splitedge keeps both new load points and conserves the total", () =>
{
    var original = Initial(); var added = AddedNode(original);
    Require(GraphWorkflow.ApplySuccessfulRule(original, added, "Addnode", "", "{}", true), "first addition");
    var beforeSplit = GraphWorkflow.Snapshot(added.Graph);
    var splitGraph = GraphWorkflow.Snapshot(beforeSplit);
    splitGraph.Nodes.Add(new BridgeNode { Id = "Fold5", X = .5, Z = .5 });
    splitGraph.Nodes.Add(new BridgeNode { Id = "Anchor6", X = 3, IsSupport = true });
    splitGraph.Members.Add(new BridgeMember { Id = "M2", From = "N0", To = "Fold5", Length = Math.Sqrt(.5) });
    var split = new GrammarRuleResult {
        Graph = splitGraph,
        Step = new GrammarRuleHistoryStep { RuleId = "splitEdgeToPoint", AddedNodeIds = new List<string> { "Fold5", "Anchor6" }, AddedMemberIds = new List<string> { "M2" } }
    };
    Require(GraphWorkflow.ApplySuccessfulRule(beforeSplit, split, "Splitedge", "M0", "{}", true), "split addition");
    Require(splitGraph.Loads.Count == 4 && splitGraph.Loads.Any(l => l.NodeId == "H3") && splitGraph.Loads.Any(l => l.NodeId == "Fold5"),
        "serial rule lost a new load point");
    Require(splitGraph.Loads.All(l => l.NodeId != "P4" && l.NodeId != "Anchor6"), "serial rule loaded an auxiliary anchor");
    foreach (var load in splitGraph.Loads)
    { Near(load.Fx.Value, .5); Near(load.Fy.Value, 1.5); Near(load.Fz.Value, -7.5); }
    Require(splitGraph.History.Count == 3 && splitGraph.Revision == 9 && splitGraph.AnalysisState == "stale", "serial lifecycle state lost");
    Near(splitGraph.Loads.Sum(l => l.Fz.Value), -30);
});

Console.WriteLine($"Workflow regression: {passed} checks passed.");

void Check(string name, Action test)
{
    try { test(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { throw new Exception(name + ": " + ex.Message, ex); }
}

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static void Near(double actual, double expected)
{
    Require(Math.Abs(actual - expected) <= 1e-9 * Math.Max(1, Math.Abs(expected)), $"expected {expected}, got {actual}");
}

static BridgeGraph Initial() => new BridgeGraph
{
    Revision = 7, AnalysisState = "current", AnalysisRevision = 7,
    Nodes = new List<BridgeNode>
    {
        new BridgeNode { Id = "N0", X = 0 }, new BridgeNode { Id = "N1", X = 1 }, new BridgeNode { Id = "N2", Y = 1 }
    },
    Members = new List<BridgeMember>
    {
        new BridgeMember { Id = "M0", From = "N0", To = "N1", Length = 1, Force = 12, Status = "ok", Utilization = 0.2,
            CheckStatus = "ok", StressRatio = 0.2, BucklingRatio = 0.1, CheckRevision = 7 }
    },
    Loads = new List<BridgeLoad>
    {
        // Same oblique direction, with magnitudes in ratio 2:3.
        new BridgeLoad { Id = "L0", NodeId = "N0", Fx = .8, Fy = 2.4, Fz = -12 },
        new BridgeLoad { Id = "L1", NodeId = "N1", X = 1, Fx = 1.2, Fy = 3.6, Fz = -18 }
    },
    History = new List<GrammarRuleHistoryStep> { new GrammarRuleHistoryStep { Index = 4, Revision = 7, RuleId = "previousRule" } }
};

static GrammarRuleResult AddedNode(BridgeGraph before)
{
    var graph = GraphWorkflow.Snapshot(before);
    graph.Nodes.Add(new BridgeNode { Id = "H3", Z = 1 });
    graph.Nodes.Add(new BridgeNode { Id = "P4", X = 2, Y = 2, IsSupport = false });
    graph.Members.Add(new BridgeMember { Id = "M1", From = "N0", To = "H3", Length = 1 });
    return new GrammarRuleResult
    {
        Graph = graph,
        Step = new GrammarRuleHistoryStep { RuleId = "addNodeToStock", AddedNodeIds = new List<string> { "H3", "P4" }, AddedMemberIds = new List<string> { "M1" } }
    };
}
