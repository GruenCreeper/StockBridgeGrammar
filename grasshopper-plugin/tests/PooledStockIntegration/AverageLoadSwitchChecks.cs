using System;
using System.Collections;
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

internal static class AverageLoadSwitchChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new Exception("Average switch: " + message); }
    private static void Text(GH_Component component, int port, string text)
    {
        var input = (Param_String)component.Params.Input[port];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_String(text)); input.ExpireSolution(false);
    }
    private static void SetBoolean(Param_Boolean input, bool value)
    { input.PersistentData.Clear(); input.PersistentData.Append(new GH_Boolean(value)); input.ExpireSolution(false); }
    private static string Status(GH_Component component) => component.Params.Output[7].VolatileData.AllData(true).First().ToString();
    private static BridgeGraph Result(GH_Component component) => JsonIO.DeserializeGraph(component.Params.Output[0].VolatileData.AllData(true).Single().ToString());

    private static BridgeGraph Source() => new BridgeGraph {
        AnalysisState = "current", AnalysisRevision = 0,
        Nodes = new List<BridgeNode> {
            new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 }, new BridgeNode { Id = "C", Y = 2 }
        },
        Members = new List<BridgeMember> {
            new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2, Force = -10,
                AssignedStockId = "Base", AssignedStockPieceId = "Base#1", Waste = 1.5,
                Status = "ok", CheckStatus = "ok", CheckRevision = 0 }
        },
        Loads = new List<BridgeLoad> {
            new BridgeLoad { Id = "LA", NodeId = "A", Fx = 0, Fy = 0, Fz = -6 },
            new BridgeLoad { Id = "LB", NodeId = "B", X = 2, Fx = 0, Fy = 0, Fz = -6 }
        }
    };

    private static string Stock() => JsonIO.Serialize(new[] {
        new StockItem { Id = "Base", Length = 3.5, Width = .1, Height = .1, Count = 1 },
        new StockItem { Id = "New", Length = 3.5, Width = .1, Height = .1, Count = 3 }
    });

    private static void Configure(ApplyGrammarRuleComponent apply)
    {
        Text(apply, 0, JsonIO.Serialize(Source())); Text(apply, 1, Stock());
        Text(apply, 2, "Addnode"); Text(apply, 4, "A,B,C");
        ((Param_Point)apply.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1, 1, .5)));
        ((Param_Number)apply.Params.Input[6]).PersistentData.Clear();
        ((Param_Number)apply.Params.Input[6]).PersistentData.Append(new GH_Number(0));
    }

    public static void Run()
    {
        var fresh = new ApplyGrammarRuleComponent();
        Check(fresh.Params.Input[7] is Param_Boolean && fresh.Params.Input.Count == 8, "Average is not a Boolean input or an extra input was introduced");
        Check(((GH_Boolean)((Param_Boolean)fresh.Params.Input[7]).PersistentData.AllData(true).Single()).Value,
            "new components did not retain the previous default averaging mode");
        foreach (bool compact in new[] { false, true })
        foreach (int oldValue in new[] { 0, 1 }) LegacyPersistent(compact, oldValue);
        BooleanPersistence();
        SwitchRecompute();
        MissingOriginalLoadDiagnostics();
        OpposingLoadsDoNotDisappear();
        LegacySourceWires();
    }

    private static void LegacyPersistent(bool compact, int oldValue)
    {
        GH_Component old = compact ? (GH_Component)new LegacyCompactIntegerApply() : new LegacyApplyFixture();
        int port = compact ? 7 : 12;
        var legacy = (Param_Integer)old.Params.Input[port];
        legacy.PersistentData.Clear(); legacy.PersistentData.Append(new GH_Integer(oldValue), new Grasshopper.Kernel.Data.GH_Path(2));
        var saved = new GH_IO.Serialization.GH_LooseChunk("old-integer-average");
        Check(old.Write(saved), "cannot save legacy integer input");
        var current = new ApplyGrammarRuleComponent(); Check(current.Read(saved), "cannot load legacy integer input");
        var input = current.Params.Input[7] as Param_Boolean;
        Check(input != null && input.InstanceGuid == legacy.InstanceGuid, "legacy average parameter identity/type was lost");
        var data = input.PersistentData.AllData(true).ToList();
        Check(data.Count == 1 && data[0] is GH_Boolean && ((GH_Boolean)data[0]).Value == (oldValue == 1),
            "saved integer " + oldValue + " became the wrong Boolean value");
        Check(input.PersistentData.Paths.Single().ToString() == "{2}", "legacy average data branch was lost");
        var again = new GH_IO.Serialization.GH_LooseChunk("new-boolean-average");
        Check(current.Write(again), "cannot save migrated Boolean input");
        var loaded = new ApplyGrammarRuleComponent(); Check(loaded.Read(again), "cannot reload migrated Boolean input");
        Check(loaded.Params.Input[7].InstanceGuid == legacy.InstanceGuid &&
            ((GH_Boolean)((Param_Boolean)loaded.Params.Input[7]).PersistentData.AllData(true).Single()).Value == (oldValue == 1),
            "migrated average state changed on the second save/read");
        Console.WriteLine("PASS Average switch: " + (compact ? "compact" : "thirteen-port") + " integer " + oldValue + " migrates with GUID/path and Boolean round-trip");
    }

    private static void BooleanPersistence()
    {
        foreach (bool value in new[] { false, true })
        {
            var current = new ApplyGrammarRuleComponent();
            SetBoolean((Param_Boolean)current.Params.Input[7], value);
            var saved = new GH_IO.Serialization.GH_LooseChunk("boolean-average"); Check(current.Write(saved), "cannot write Boolean input");
            var loaded = new ApplyGrammarRuleComponent(); Check(loaded.Read(saved), "cannot read Boolean input");
            Check(((GH_Boolean)((Param_Boolean)loaded.Params.Input[7]).PersistentData.AllData(true).Single()).Value == value,
                "native Boolean value changed during save/read");
        }
        Console.WriteLine("PASS Average switch: native True/False values survive save/read");
    }

    private static void SwitchRecompute()
    {
        using (var doc = new GH_Document())
        {
            GH_Document.EnableSolutions = true; doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); var toggle = new Param_Boolean();
            doc.AddObject(apply, false); doc.AddObject(toggle, false); Configure(apply);
            apply.Params.Input[7].AddSource(toggle);
            var source = Source(); string original = JsonIO.Serialize(source);
            BridgeGraph firstAverage = null;
            foreach (bool enabled in new[] { true, false, true, false })
            {
                SetBoolean(toggle, enabled); apply.ExpireSolution(false); doc.NewSolution(true);
                Check(Status(apply) == "Applied", "a Boolean toggle did not execute Addnode");
                var result = Result(apply);
                Check(result.Nodes.Count == 4 && result.Members.Count == 4 && result.History.Count == 1 && result.Revision == 1,
                    "toggle recomputation accumulated geometry, history or revisions");
                Check(result.AnalysisState == "stale" && result.Members.All(m => m.Force == null && m.CheckStatus == null),
                    "geometry change retained old member forces/checks in one of the modes");
                Check(result.Members.Single(m => m.Id == "AB").AssignedStockPieceId == "Base#1",
                    "load-mode switch changed an old allocation");
                CutPlanAssertions.AssertValid(result, JsonIO.DeserializeStock(Stock()),
                    "load-mode switch spent the same stock interval twice");
                if (enabled)
                {
                    Check(result.Loads.Count == 3 && result.Loads.All(l => l.HasVector && l.Fz == -4), "True did not divide total 12 kN across the added point");
                    if (firstAverage == null) firstAverage = result;
                    else Check(JsonIO.Serialize(firstAverage.Loads) == JsonIO.Serialize(result.Loads), "switching back to True accumulated or altered loads");
                }
                else
                    Check(result.Loads.Count == 2 && JsonIO.Serialize(result.Loads) == JsonIO.Serialize(source.Loads),
                        "False added a load point or changed the original force vectors");
                Check(result.Loads.Sum(l => l.Fz.Value) == -12, "load-mode switch changed the total external force");
                Check(result.Members.OrderBy(m => m.Id).Select(m => m.AssignedStockPieceId).SequenceEqual(
                    firstAverage.Members.OrderBy(m => m.Id).Select(m => m.AssignedStockPieceId)), "load-mode switch changed the material plan");
                Check(apply.Params.Output[5].VolatileData.DataCount == 1, "toggle produced multiple timing outputs");
            }
            Check(JsonIO.Serialize(source) == original, "source graph was mutated by toggle recomputation");
            Console.WriteLine("PASS Average switch: True/False recomputation preserves total force, original loads, material allocations and single-operation history");
        }
    }

    private static void MissingOriginalLoadDiagnostics()
    {
        foreach (bool empty in new[] { true, false })
        using (var doc = new GH_Document())
        {
            GH_Document.EnableSolutions = true; doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent();
            doc.AddObject(apply, false); Configure(apply);
            var graph = Source();
            if (empty) graph.Loads.Clear(); else graph.Loads[0].Fx = null;
            string sourceLoads = JsonIO.Serialize(graph.Loads);
            Text(apply, 0, JsonIO.Serialize(graph));
            doc.NewSolution(true);
            var result = Result(apply);
            string report = string.Join(" ", apply.Params.Output[7].VolatileData.AllData(true));
            Check(Status(apply) == "Applied" && result.Nodes.Count == 4,
                "unavailable load averaging incorrectly rejected the independent geometry operation");
            Check(apply.Message.Contains("Average unavailable"), "canvas message falsely presents failed averaging as successful");
            Check(result.Loads.Count == (empty ? 1 : 3) && !result.Loads.Last().HasVector,
                "missing total was replaced by an invented force at the added load point");
            Check(JsonIO.Serialize(result.Loads.Take(graph.Loads.Count).ToList()) == sourceLoads,
                "failed average changed an existing load vector");
            if (empty)
                Check(report.Contains("input Graph contains 0 original load points") && report.Contains("ExtForceLn"),
                    "empty graph diagnostic did not identify missing original loads and the import connection");
            else
                Check(report.Contains("LA") && report.Contains("node A"),
                    "partial graph diagnostic did not identify the unknown load and its attachment");

            SetBoolean((Param_Boolean)apply.Params.Input[7], false);
            apply.ExpireSolution(false); doc.NewSolution(true);
            Check(apply.Message.Contains("Keep original") && !apply.Message.Contains("Average unavailable") &&
                JsonIO.Serialize(Result(apply).Loads) == sourceLoads,
                "Keep original mode retained the previous average-failure message or modified input loads");
        }
        Console.WriteLine("PASS Average diagnostics: zero or partial original loads identify the cause, preserve original vectors, and mark averaging unavailable");
    }

    private static void OpposingLoadsDoNotDisappear()
    {
        foreach (string rule in new[] { "Addnode", "Splitedge" })
        foreach (bool residual in new[] { false, true })
        using (var doc = new GH_Document())
        {
            GH_Document.EnableSolutions = true; doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false); Configure(apply);
            var graph = Source();
            for (int i = 3; i < 8; i++) graph.Nodes.Add(new BridgeNode { Id = "N" + i, X = 2 * i });
            graph.Loads = graph.Nodes.Select((n, i) => new BridgeLoad {
                Id = "L" + i, NodeId = n.Id, X = n.X, Y = n.Y, Z = n.Z,
                Fx = 0, Fy = 0, Fz = i < 4 ? 7.5 : -7.5
            }).ToList();
            if (residual) graph.Loads[0].Fz += 1e-12;
            string originalLoads = JsonIO.Serialize(graph.Loads);
            Text(apply, 0, JsonIO.Serialize(graph)); Text(apply, 2, rule);
            if (rule == "Splitedge")
            {
                Text(apply, 3, "AB"); Text(apply, 4, "C");
                var position = (Param_Point)apply.Params.Input[5];
                position.PersistentData.Clear(); position.PersistentData.Append(new GH_Point(new Point3d(1, 0, .5)));
                position.ExpireSolution(false);
            }
            apply.ExpireSolution(false); doc.NewSolution(true);
            Check(apply.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                "opposing load guard caused a component error: " + string.Join("; ", apply.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            Check(Status(apply) == "Applied", "mixed external loads incorrectly blocked the geometry rule");
            var result = Result(apply);
            Check(result.Nodes.Count == 9 && result.History.Count == 1,
                "mixed-load guard did not retain the successful geometry operation/history");
            Check(JsonIO.Serialize(result.Loads) == originalLoads && result.Loads.Count == 8,
                rule + " averaged the opposing eight-load model to zero or added an unknown ninth load");
            Check(apply.Message.Contains("Average unavailable"), "mixed-direction average was falsely presented as successful");
            string report = string.Join(" ", apply.Params.Output[7].VolatileData.AllData(true));
            Check(report.Contains("mixed directions") && report.Contains("cancel"), "the reason for refusing cancellation is not shown");
            Check(apply.Params.Output[3].VolatileData.DataCount == 8 && apply.Params.Output[4].VolatileData.DataCount == 8,
                "load points and vectors no longer forward the complete original model");
            var vectors = apply.Params.Output[4].VolatileData.AllData(true).Cast<GH_Vector>().Select(v => v.Value).ToList();
            Check(vectors.Count(v => v.Z > 0) == 4 && vectors.Count(v => v.Z < 0) == 4 && vectors.All(v => v.IsValid),
                "signed loads were lost, null or converted to zero at the output");
            Check(result.Loads.All(l => l.NodeId != result.History[0].AddedNodeIds[0]),
                "a refused average left the new geometry with an invented load");
            Check(Math.Abs(result.Loads.Sum(l => Math.Abs(l.Fz.Value)) - (residual ? 60 + 1e-12 : 60)) < 1e-10,
                "the original absolute applied load magnitude was lost");

            SetBoolean((Param_Boolean)apply.Params.Input[7], false);
            apply.ExpireSolution(false); doc.NewSolution(true);
            Check(apply.Message.Contains("Keep original") && JsonIO.Serialize(Result(apply).Loads) == originalLoads,
                "switching Average off changed the original opposing loads");
        }
        Console.WriteLine("PASS Average cancellation guard: actual Addnode/Splitedge retain eight signed ±7.5 kN loads, including near-zero-resultant input");
    }

    private sealed class ProbeInfo : GH_AssemblyInfo
    {
        public override string Name => "AverageLoadSwitchProbe";
        public override Guid Id => new Guid("7beff586-56a8-4fe2-97c4-068dc32e09df");
        public override string Description => "Average load switch compatibility checks";
        public override string AuthorName => "Tests";
        public override string AuthorContact => "";
        public override Bitmap Icon => null;
    }

    private static void LegacySourceWires()
    {
        bool enabled = GH_Document.EnableSolutions;
        var server = Grasshopper.Instances.ComponentServer;
        var proxyType = typeof(GH_Component).Assembly.GetType("Grasshopper.Kernel.GH_CompiledObjectProxy");
        var constructor = proxyType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(c => c.GetParameters().Length == 2);
        var info = new ProbeInfo(); server.AddProxyLibraryInfo(info);
        var proxies = (IDictionary)server.GetType().GetField("_proxies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        var previous = new Dictionary<Guid, object>();
        foreach (var instance in new IGH_DocumentObject[] { new ApplyGrammarRuleComponent(), new Param_Integer() })
        {
            previous[instance.ComponentGuid] = proxies.Contains(instance.ComponentGuid) ? proxies[instance.ComponentGuid] : null;
            proxies[instance.ComponentGuid] = constructor.Invoke(new object[] { instance, info });
        }
        try
        {
            foreach (int value in new[] { 0, 1 })
            using (var before = new GH_Document())
            using (var after = new GH_Document())
            {
                before.Enabled = false;
                var old = new LegacyCompactIntegerApply(); var source = new Param_Integer();
                ConfigureOld(old); source.PersistentData.Append(new GH_Integer(value));
                before.AddObject(old, false); before.AddObject(source, false); old.Params.Input[7].AddSource(source);
                var id = old.Params.Input[7].InstanceGuid;
                var saved = new GH_IO.Serialization.GH_LooseChunk("old-average-wire");
                Check(before.Write(saved) && after.Read(saved), "cannot round-trip the old numeric source wire");
                var current = after.Objects.OfType<ApplyGrammarRuleComponent>().Single();
                Check(current.Params.Input[7] is Param_Boolean && current.Params.Input[7].InstanceGuid == id &&
                    current.Params.Input[7].Sources.Single().InstanceGuid == source.InstanceGuid, "numeric-to-Boolean input migration lost its source/GUID");
                GH_Document.EnableSolutions = true; after.Enabled = true; after.NewSolution(true);
                Check(Status(current) == "Applied", "old numeric wire no longer drives the new switch");
                var graph = Result(current);
                Check(graph.Loads.Count == (value == 1 ? 3 : 2) && graph.Loads.All(l => l.Fz == (value == 1 ? -4 : -6)),
                    "legacy source " + value + " selects the wrong load mode");
            }
            Console.WriteLine("PASS Average switch: old 0/1 source wires retain GUIDs and drive the Boolean modes after full-document migration");
        }
        finally
        {
            foreach (var pair in previous) if (pair.Value == null) proxies.Remove(pair.Key); else proxies[pair.Key] = pair.Value;
            GH_Document.EnableSolutions = enabled;
        }
    }

    private static void ConfigureOld(LegacyCompactIntegerApply old)
    {
        Text(old, 0, JsonIO.Serialize(Source())); Text(old, 1, Stock()); Text(old, 2, "Addnode"); Text(old, 4, "A,B,C");
        ((Param_Point)old.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1, 1, .5)));
        ((Param_Number)old.Params.Input[6]).PersistentData.Clear(); ((Param_Number)old.Params.Input[6]).PersistentData.Append(new GH_Number(0));
    }

    private sealed class LegacyCompactIntegerApply : GH_Component
    {
        internal LegacyCompactIntegerApply() : base("StockBridge Apply Grammar Rule", "SBApplyRule", "Old integer Average", "Tests", "Tests") { }
        public override Guid ComponentGuid => new Guid("12345678-3333-3333-3333-300000000003");
        protected override Bitmap Icon => null;
        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddTextParameter("Graph", "G", "", GH_ParamAccess.item);
            p.AddTextParameter("Stock", "S", "", GH_ParamAccess.tree, "[]");
            p.AddTextParameter("Rule", "Rule", "", GH_ParamAccess.list);
            p.AddTextParameter("EdgeID", "EdgeID", "", GH_ParamAccess.list);
            p.AddTextParameter("NodeIDs", "NodeIDs", "", GH_ParamAccess.list);
            p.AddPointParameter("P", "P", "", GH_ParamAccess.item);
            p.AddNumberParameter("Radius", "Radius", "", GH_ParamAccess.item, .5);
            p.AddIntegerParameter("Average", "Average", "", GH_ParamAccess.item, 1);
        }
        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter("Graph", "G", "", GH_ParamAccess.item);
            p.AddLineParameter("Edges", "Edges", "", GH_ParamAccess.list);
            p.AddPointParameter("Nodes", "Nodes", "", GH_ParamAccess.list);
            p.AddPointParameter("LoadPts", "LoadPts", "", GH_ParamAccess.list);
            p.AddVectorParameter("Loads", "Loads", "", GH_ParamAccess.list);
            p.AddNumberParameter("ms", "ms", "", GH_ParamAccess.item);
            p.AddTextParameter("History", "History", "", GH_ParamAccess.list);
            p.AddTextParameter("Report", "Report", "", GH_ParamAccess.list);
            p.AddTextParameter("EdgeIDs", "EdgeIDs", "", GH_ParamAccess.list);
            p.AddTextParameter("NodeIDs", "NodeIDs", "", GH_ParamAccess.list);
        }
        public override bool Write(GH_IO.Serialization.GH_IWriter writer) { writer.SetInt32("CompactApplySchema", 1); return base.Write(writer); }
        protected override void SolveInstance(IGH_DataAccess data) { }
    }
}
