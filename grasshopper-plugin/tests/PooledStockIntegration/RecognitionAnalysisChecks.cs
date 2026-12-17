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

internal static class RecognitionAnalysisChecks
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new Exception(message);
    }

    private static List<Recognizer.EdgeData> Edges() => new List<Recognizer.EdgeData>
    {
        new Recognizer.EdgeData(new Point3d(0, 0, 0), new Point3d(1, 0, 0), 1),
        new Recognizer.EdgeData(new Point3d(1, 0, 0), new Point3d(1, 1, 0), 1),
    };

    private static BridgeGraph OneMember(double? force = null, string state = "current") => new BridgeGraph
    {
        AnalysisState = state,
        AnalysisRevision = state == "current" ? (int?)0 : null,
        Nodes = new List<BridgeNode> { new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 1 } },
        Members = new List<BridgeMember> { new BridgeMember { Id = "AB", From = "A", To = "B", Length = 1, Force = force } },
    };

    private static SectionCheckComponent Check(GH_Document doc, BridgeGraph graph)
    {
        doc.Enabled = true;
        var check = new SectionCheckComponent();
        doc.AddObject(check, false);
        ((Param_String)check.Params.Input[0]).PersistentData.Append(new GH_String(JsonIO.Serialize(graph)));
        ((Param_String)check.Params.Input[1]).PersistentData.Append(new GH_String(JsonIO.Serialize(new StockItem
        { Id = "S", Length = 1, Width = 0.1, Height = 0.1, Count = 2, AllowableStress = 1000, ElasticModulus = 11000000 })));
        return check;
    }

    private static string Output(GH_Component component, int index) =>
        component.Params.Output[index].VolatileData.AllData(true).Single().ToString();

    private static void Override(SectionCheckComponent check, params double[] values)
    {
        ((Param_String)check.Params.Input[2]).PersistentData.Append(new GH_String("AB"));
        foreach (double value in values)
            ((Param_Number)check.Params.Input[3]).PersistentData.Append(new GH_Number(value));
    }

    public static void Run()
    {
        var options = new Recognizer.Options { Tolerance = 0.001 };
        var edges = Edges();
        var graph = Recognizer.ImportAnalysisEdges(edges, options, new[] { "AB", "BC" }, new[] { -10.0, 5.0 });
        Assert(graph.Members[0].Id == "AB" && graph.Members[0].Force == -10 &&
            graph.Members[1].Id == "BC" && graph.Members[1].Force == 5, "Fresh IDs and signed forces did not align");
        Assert(graph.AnalysisState == "current" && graph.AnalysisRevision == graph.Revision, "Imported analysis was not current");
        graph.Revision = 4;
        graph.AnalysisState = "stale";
        graph.AnalysisRevision = null;
        graph.Members[0].AssignedStockId = "S";
        graph.Members[0].AssignedStockPieceId = "S#2";
        graph.Members[0].CheckStatus = "overStressed";
        graph.History.Add(new GrammarRuleHistoryStep { Index = 1, RuleId = "example", TargetId = "AB" });
        graph.Loads.Add(new BridgeLoad { Id = "L1", NodeId = graph.Nodes[1].Id, X = 1, Fy = -5, Fx = 0, Fz = 0 });
        var updated = Recognizer.ImportAnalysisEdges(new List<Recognizer.EdgeData> { edges[1], edges[0] }, options,
            new string[0], new[] { 7.0, -12.0 }, graph);
        Assert(updated.Members.Single(m => m.Id == "AB").Force == -12 &&
            updated.Members.Single(m => m.Id == "BC").Force == 7, "Reordered analysis was assigned by index instead of geometry");
        Assert(updated.Members[0].AssignedStockPieceId == "S#2" && updated.History.Count == 1 && updated.Loads.Count == 1 &&
            updated.Revision == 4 && updated.AnalysisRevision == 4, "Re-analysis lost graph identity or workflow state");
        Assert(updated.Members[0].CheckStatus == null && graph.Members[0].Force == -10 && graph.AnalysisState == "stale",
            "Re-analysis retained old checks or mutated its source graph");
        Reject(() => Recognizer.ImportAnalysisEdges(edges, options, new[] { "AB", "BC" }, new[] { 1.0 }), "Short force list was accepted");
        Reject(() => Recognizer.ImportAnalysisEdges(edges, options, new[] { "AB", "AB" }, new[] { 1.0, 2.0 }), "Duplicate edge IDs accepted");
        Reject(() => Recognizer.ImportAnalysisEdges(edges, options, new[] { "BC", "AB" }, new[] { 1.0, 2.0 }, graph), "Mismatched IDs and geometry accepted");
        Reject(() => Recognizer.ImportAnalysisEdges(edges, options, new string[0], new[] { double.NaN, 2.0 }), "Non-finite force accepted");
        Console.WriteLine("PASS recognition: aligned forces and stable re-analysis preserve graph state; mismatches rejected");

        using (var doc = new GH_Document())
        {
            var check = Check(doc, OneMember(20));
            doc.NewSolution(true);
            var checkedGraph = JsonIO.DeserializeGraph(Output(check, 8));
            Assert(Output(check, 1) == "overStressed", "Graph force was ignored");
            Assert(checkedGraph.Members[0].Status == "unsafe" && checkedGraph.Members[0].CheckStatus == "overStressed" &&
                Math.Abs(checkedGraph.Members[0].StressRatio.Value - 2) < 1e-9 && checkedGraph.Members[0].CheckRevision == 0,
                "Check result was not written into Graph for preview");
            var preview = StockUsage.Build(checkedGraph, new List<StockItem> { new StockItem
            { Id = "S", Length = 1, Width = 0.1, Height = 0.1, Count = 2 } });
            Assert(preview.Pieces.Single(p => p.PieceId == checkedGraph.Members[0].AssignedStockPieceId).IsUnsafe,
                "Unsafe check did not reach inventory preview");
        }
        using (var doc = new GH_Document())
        {
            var missing = OneMember(null, "missing");
            missing.Members[0].AssignedStockId = "S";
            missing.Members[0].AssignedStockPieceId = "S#2";
            missing.Members[0].Status = "unresolved";
            var check = Check(doc, missing);
            doc.NewSolution(true);
            var checkedGraph = JsonIO.DeserializeGraph(Output(check, 8));
            Assert(Output(check, 1) == "noForce" && checkedGraph.Members[0].Force == null &&
                checkedGraph.Members[0].AssignedStockPieceId == "S#2" && checkedGraph.Members[0].Status == "unchecked",
                "Missing forces became zero, valid allocation changed, or old unresolved status survived");
            Assert(Output(check, 6).Contains("incomplete"), "Missing-force diagnosis falsely claimed passing checks");
        }
        using (var doc = new GH_Document())
        {
            var check = Check(doc, OneMember(20, "stale"));
            Override(check, 1);
            doc.NewSolution(true);
            var checkedGraph = JsonIO.DeserializeGraph(Output(check, 8));
            Assert(Output(check, 1) == "staleForce" && checkedGraph.Members[0].Force == null && checkedGraph.AnalysisState == "stale",
                "Stale analysis was reused or silently refreshed by the legacy force port");
        }
        using (var doc = new GH_Document())
        {
            var check = Check(doc, OneMember(20));
            Override(check, 1);
            doc.NewSolution(true);
            Assert(Output(check, 1) == "ok" && JsonIO.DeserializeGraph(Output(check, 8)).Members[0].Force == 1,
                "Valid explicit forces did not override graph forces");
        }
        using (var doc = new GH_Document())
        {
            var check = Check(doc, OneMember(20));
            Override(check, 1, 2);
            doc.NewSolution(true);
            Assert(check.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0 &&
                !check.Params.Output[8].VolatileData.AllData(true).Any(x => x != null && !string.IsNullOrWhiteSpace(x.ToString())),
                "Misaligned legacy force lists were silently truncated");
        }
        Console.WriteLine("PASS check: graph forces, stale protection, explicit validation, allocation retention and preview state");

        // The test host cannot construct Rhino native Curve objects. Production
        // Curve input extracts EdgeData then calls this same import core.
        var recognize = new RecognizeStructureComponent();
        Assert(recognize.Params.Input.Count == 9 && recognize.Params.Input[3].NickName == "EdgeMag" &&
            recognize.Params.Input[4].NickName == "EdgeID" && recognize.Params.Input[5].NickName == "LP" &&
            recognize.Params.Input[6].NickName == "LV" && recognize.Params.Input[7].NickName == "G0" &&
            recognize.Params.Input[8].NickName == "Fix" && recognize.Params.Input[8].Optional &&
            recognize.Params.Input[8].Access == GH_ParamAccess.list,
            "Compact Recognize ports do not retain their expected positions");
        RestraintChecks(edges);
        var imported = Recognizer.ImportAnalysisEdges(edges, options, new[] { "AB", "BC" }, new[] { -3.0, 1.0 },
            null, new[] { new Point3d(1, 0, 0) });
        Assert(imported.Loads.Count == 1 && imported.Loads[0].NodeId != null &&
            imported.Loads[0].Fx == null && imported.Loads[0].Fy == null && imported.Loads[0].Fz == null,
            "Recognition core invented a zero external load");
        const string unrelatedWarning = "Unrelated analysis warning: unknown boundary condition.";
        imported.Warnings.Add(unrelatedWarning);
        var repaired = Recognizer.ImportAnalysisEdges(edges, options, new string[0], new double[0], imported,
            new[] { new Point3d(1, 0, 0) }, new[] { new Vector3d(0, 0, -12) });
        Assert(repaired.Loads.Single().HasVector && repaired.Loads.Single().Fz == -12 &&
            !repaired.Warnings.Any(w => w.Contains("unknown or invalid external force vector")) &&
            repaired.Warnings.Contains(unrelatedWarning),
            "Complete replacement vectors retained an obsolete unknown-load warning or erased an unrelated warning");
        var stillUnknown = Recognizer.ImportAnalysisEdges(edges, options, new string[0], new double[0], imported,
            new[] { new Point3d(1, 0, 0) });
        Assert(!stillUnknown.Loads.Single().HasVector &&
            stillUnknown.Warnings.Count(w => w.Contains("unknown or invalid external force vector")) == 1 &&
            stillUnknown.Warnings.Contains(unrelatedWarning),
            "Point-only refresh hid a genuinely unknown vector, duplicated its warning or erased an unrelated warning");
        Assert(!imported.Loads.Single().HasVector &&
            imported.Warnings.Any(w => w.Contains("unknown or invalid external force vector")),
            "Refreshing loads mutated the input G0 graph");
        Console.WriteLine("PASS recognition: replacing unknown G0 loads refreshes only their diagnostics and preserves unrelated warnings");
        var loaded = Recognizer.ImportAnalysisEdges(edges, options, new[] { "AB", "BC" }, new[] { -3.0, 1.0 },
            null, new[] { new Point3d(1, 0, 0) }, new[] { new Vector3d(0, 0, -12) });
        loaded.Loads[0].Id = "original-load";
        var retained = Recognizer.ImportAnalysisEdges(edges, options, new string[0], new double[0], loaded,
            new[] { new Point3d(1, 0, 0) });
        Assert(retained.Loads[0].Id == "original-load" && retained.Loads[0].Fz == -12 &&
            retained.AnalysisState == "current" && retained.Revision == loaded.Revision,
            "Point-only refresh erased a known vector/ID or invalidated unchanged loads");
        var changed = Recognizer.ImportAnalysisEdges(edges, options, new string[0], new double[0], loaded,
            new[] { new Point3d(1, 1, 0) });
        Assert(changed.Loads[0].Id != "original-load" && changed.Loads[0].Fz == null && changed.AnalysisState == "stale" &&
            changed.Revision == loaded.Revision + 1 && changed.Members.All(m => !m.Force.HasValue),
            "A moved load point inherited a guessed force or retained obsolete analysis");
        var revised = Recognizer.ImportAnalysisEdges(edges, options, new string[0], new[] { -5.0, 2.0 }, loaded,
            new[] { new Point3d(1, 0, 0) }, new[] { new Vector3d(0, 0, -24) });
        Assert(revised.Loads[0].Id == "original-load" && revised.Loads[0].Fz == -24 && revised.AnalysisState == "current" &&
            revised.Revision == loaded.Revision + 1 && revised.AnalysisRevision == revised.Revision && revised.Members[0].Force == -5,
            "Fresh analysis and explicitly updated loads were assigned inconsistent revisions");
        Console.WriteLine("PASS recognition: appended ports, unknown vectors, stable point-only refresh and load/analysis revisions");

        var merged = Recognizer.ImportAnalysisEdges(new List<Recognizer.EdgeData> {
            new Recognizer.EdgeData(new Point3d(0, 0, 0), new Point3d(1, 0, 0), 1),
            new Recognizer.EdgeData(new Point3d(1.008, 0, 0), new Point3d(2, 0, 0), .992)
        }, new Recognizer.Options { Tolerance = .01 }, new string[0], new double[0]);
        Assert(Math.Abs(merged.Members[0].Length - 1.004) < 1e-9 &&
            merged.Report.Any(line => line.Contains("material demand increased")),
            "Endpoint merging retained a material length shorter than the resulting span");
        var curved = Recognizer.ImportAnalysisEdges(new List<Recognizer.EdgeData> {
            new Recognizer.EdgeData(new Point3d(0, 0, 0), new Point3d(1, 0, 0), 2)
        }, options, new string[0], new double[0]);
        Assert(curved.Members.Single().Length == 2, "A curved member lost its true material length");
        using (var doc = new GH_Document())
        {
            var invalid = OneMember(1); invalid.Nodes[1].X = 2;
            var check = Check(doc, invalid); doc.NewSolution(true);
            Assert(check.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0,
                "A member shorter than its endpoint distance passed Section Check");
        }
        using (var doc = new GH_Document())
        {
            var rounded = OneMember(1); rounded.Nodes[1].Y = 1; rounded.Members[0].Length = 1.4142;
            var check = Check(doc, rounded); doc.NewSolution(true);
            Assert(check.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                "Four-decimal diagonal rounding was incorrectly treated as invalid geometry");
        }
        Console.WriteLine("PASS geometry integrity: merged spans increase demand, curve lengths survive, impossible spans reject and rounded diagonals remain valid");
    }

    private static void RestraintChecks(List<Recognizer.EdgeData> edges)
    {
        var a = Point3d.Origin;
        var c = new Point3d(1, 1, 0);
        var opts = new Recognizer.Options { SupportPoints = new[] { c, a }, SupportRestraints = new[] { "z, zxy" } };
        var g = Recognizer.ImportAnalysisEdges(edges, opts, null, new[] { 1.0, -2.0 });
        Assert(g.Nodes[0].Restraints == "XYZ" && g.Nodes[2].Restraints == "Z" &&
            g.Nodes[1].Restraints == null && g.Nodes.Count(n => n.IsSupport == true) == 2,
            "Fix did not follow S order or leaked onto a free node");
        var previous = JsonIO.Serialize(g);
        var copy = Recognizer.ImportAnalysisEdges(edges, new Recognizer.Options(), null, null, g);
        Assert(copy.Nodes[0].Restraints == "XYZ" && copy.Nodes[2].Restraints == "Z" && copy.AnalysisState == "current",
            "omitting S and Fix lost G0 restraint data");
        opts.SupportPoints = new[] { a, c };
        opts.SupportRestraints = null;
        var retained = Recognizer.ImportAnalysisEdges(edges, opts, null, null, g);
        Assert(retained.Nodes[0].Restraints == "XYZ" && retained.Nodes[2].Restraints == "Z" && retained.Revision == g.Revision,
            "reordering supports reassigned G0 directions by list order");
        var unknown = Recognizer.ImportAnalysisEdges(edges, opts, null, null);
        Assert(unknown.Nodes.All(n => n.Restraints == null), "support markers were silently treated as restraints");
        opts.SupportRestraints = new[] { "XY", "Z" };
        var changed = Recognizer.ImportAnalysisEdges(edges, opts, null, null, g);
        Assert(changed.Revision == g.Revision + 1 && changed.Nodes[0].Restraints == "XY" && changed.AnalysisState == "stale" &&
            changed.Members.All(m => !m.Force.HasValue) && JsonIO.Serialize(g) == previous, "changed restraints reused forces or mutated G0");
        var fresh = Recognizer.ImportAnalysisEdges(edges, opts, null, new[] { -3.0, 4.0 }, g);
        Assert(fresh.AnalysisRevision == fresh.Revision && fresh.Revision == g.Revision + 1 && fresh.Members[0].Force == -3,
            "a fresh solve with changed restraint directions lost its forces");
        foreach (var invalid in new[] { "Z", "XYZ,XX", "XYZ,F", "XYZ,Z,X", "XYZ,,Z" })
        {
            opts.SupportRestraints = new[] { invalid };
            Reject(() => Recognizer.ImportAnalysisEdges(edges, opts, null, null, g), "accepted invalid Fix " + invalid);
        }
        opts.SupportRestraints = new[] { "XYZ", "Z" };
        opts.SupportPoints = new[] { a, a };
        Reject(() => Recognizer.ImportAnalysisEdges(edges, opts, null, null), "accepted duplicate support nodes");
        opts.SupportPoints = new[] { a, new Point3d(20, 0, 0) };
        Reject(() => Recognizer.ImportAnalysisEdges(edges, opts, null, null), "snapped restraint to a distant node");
        opts.SupportPoints = null;
        Reject(() => Recognizer.ImportAnalysisEdges(edges, opts, null, null, g), "inferred S order when Fix was supplied alone");
        Console.WriteLine("PASS recognition: explicit restraint order, G0 retention, stale protection and invalid Fix rejection");
    }
}
