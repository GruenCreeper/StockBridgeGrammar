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

// This fixture models the actual pre-compact archive, independently of the
// current component's constructor and version/schema fields.
internal sealed class LegacyApplyFixture : GH_Component
{
    internal LegacyApplyFixture(bool eightInputs = false) : base("StockBridge Apply Grammar Rule", "SBApplyRule", "Legacy test fixture", "Tests", "Tests")
    {
        if (eightInputs)
        {
            while (Params.Input.Count > 8) Params.UnregisterInputParameter(Params.Input.Last());
            while (Params.Output.Count > 6) Params.UnregisterOutputParameter(Params.Output.Last());
            Params.OnParametersChanged();
        }
    }
    public override Guid ComponentGuid => new Guid("12345678-3333-3333-3333-300000000003");
    protected override Bitmap Icon => null;
    protected override void RegisterInputParams(GH_InputParamManager p)
    {
        p.AddTextParameter("Graph JSON", "G", "", GH_ParamAccess.item);
        p.AddTextParameter("Rule ID", "R", "", GH_ParamAccess.item);
        p.AddTextParameter("Target ID", "T", "", GH_ParamAccess.item);
        p.AddTextParameter("Params JSON", "Params", "", GH_ParamAccess.item, "{}");
        p.AddTextParameter("Stock JSON", "S", "", GH_ParamAccess.item, "[]");
        p.AddPointParameter("Position", "Pt", "", GH_ParamAccess.list);
        p.AddPointParameter("Fold Point", "Fp", "", GH_ParamAccess.item);
        p.AddPointParameter("Target Point", "Tp", "", GH_ParamAccess.item);
        p.AddTextParameter("Target Edge ID", "EdgeID", "", GH_ParamAccess.item);
        p.AddTextParameter("Target Node IDs", "NodeIDs", "", GH_ParamAccess.item);
        p.AddPointParameter("Desired Point", "P", "", GH_ParamAccess.item);
        p.AddNumberParameter("Search Radius", "Radius", "", GH_ParamAccess.item, .5);
        p.AddIntegerParameter("Average Load", "Average", "", GH_ParamAccess.item, 1);
    }
    protected override void RegisterOutputParams(GH_OutputParamManager p)
    {
        p.AddTextParameter("Updated Graph JSON", "G", "", GH_ParamAccess.item);
        p.AddLineParameter("Updated Member Lines", "L", "", GH_ParamAccess.list);
        p.AddPointParameter("Updated Node Points", "N", "", GH_ParamAccess.list);
        p.AddTextParameter("Rule History", "H", "", GH_ParamAccess.list);
        p.AddTextParameter("Effective Params", "EP", "", GH_ParamAccess.item);
        p.AddTextParameter("Warnings", "W", "", GH_ParamAccess.list);
        p.AddPointParameter("Updated Load Points", "LoadPts", "", GH_ParamAccess.list);
        p.AddVectorParameter("Updated Load Vectors", "Loads", "", GH_ParamAccess.list);
        p.AddNumberParameter("Calculating Time", "ms", "", GH_ParamAccess.item);
        p.AddTextParameter("Status", "Status", "", GH_ParamAccess.item);
        p.AddTextParameter("Load IDs", "LoadID", "", GH_ParamAccess.list);
        p.AddTextParameter("Updated Edge IDs", "EdgeIDs", "", GH_ParamAccess.list);
        p.AddTextParameter("Updated Node IDs", "NodeIDs", "", GH_ParamAccess.list);
    }
    protected override void SolveInstance(IGH_DataAccess data) { }
}

internal static class ApplyOptionalInputChecks
{
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception("Apply compact migration: " + message); }
    private static void Text(GH_Component c, int index, string value)
    { var p = (Param_String)c.Params.Input[index]; p.PersistentData.Clear(); p.PersistentData.Append(new GH_String(value)); }
    private static BridgeGraph Graph() => new BridgeGraph { Nodes = new List<BridgeNode> {
        new BridgeNode { Id = "A" }, new BridgeNode { Id = "B", X = 2 }, new BridgeNode { Id = "C", Y = 2 }
    }};
    private static string Stock() => JsonIO.Serialize(new StockItem { Id = "S", Length = 3.5, Width = .1, Height = .1, Count = 3 });
    private static string Status(GH_Component c) => c.Params.Output[7].VolatileData.AllData(true).First().ToString();

    public static void Run()
    {
        foreach (bool early in new[] { true, false })
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var old = new LegacyApplyFixture(early);
            Text(old, 0, JsonIO.Serialize(Graph())); Text(old, 1, "addNodeToStock"); Text(old, 4, Stock());
            Text(old, early ? 2 : 9, "A,B,C");
            ((Param_Point)old.Params.Input[early ? 7 : 10]).PersistentData.Append(new GH_Point(new Point3d(1, 1, .5)));
            if (!early)
            {
                ((Param_Number)old.Params.Input[11]).PersistentData.Clear();
                ((Param_Number)old.Params.Input[11]).PersistentData.Append(new GH_Number(1));
            }
            var oldInputGuids = old.Params.Input.Select(p => p.InstanceGuid).ToArray();
            var oldOutputGuids = old.Params.Output.Select(p => p.InstanceGuid).ToArray();
            var saved = new GH_IO.Serialization.GH_LooseChunk("old-apply");
            Assert(old.Write(saved), "cannot write actual legacy parameter layout");
            var current = new ApplyGrammarRuleComponent();
            Assert(current.Read(saved), "cannot read legacy component");
            Assert(current.Params.Input.Count == 8 && current.Params.Output.Count == 10, "retired ports were not removed");
            Assert(!current.Params.Input.Any(p => p.Name == "Target ID" || p.Name == "Position" || p.Name == "Fold Point" || p.Name == "Target Point"), "retired input returned after Read");
            Assert(!current.Params.Input[0].Optional && current.Params.Input.Skip(1).All(p => p.Optional), "old required flags override new input contract");
            Assert(current.Params.Input[1].Access == GH_ParamAccess.tree && current.Params.Input[4].Access == GH_ParamAccess.list, "stock pooling or grouped node access not restored");
            Assert(current.Params.Input[0].InstanceGuid == oldInputGuids[0] && current.Params.Input[1].InstanceGuid == oldInputGuids[4] &&
                current.Params.Input[2].InstanceGuid == oldInputGuids[1], "primary input identities were lost");
            Assert(current.Params.Output[0].InstanceGuid == oldOutputGuids[0] && current.Params.Output[6].InstanceGuid == oldOutputGuids[3] &&
                current.Params.Output[7].InstanceGuid == oldOutputGuids[5], "semantic output identities were lost");
            if (!early) Assert(current.Params.Output[3].InstanceGuid == oldOutputGuids[6] && current.Params.Output[5].InstanceGuid == oldOutputGuids[8], "load/time identities were not moved by meaning");
            doc.AddObject(current, false); doc.NewSolution(true);
            Assert(current.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0, string.Join("; ", current.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            Assert(Status(current) == "Applied", "only migrated NodeIDs did not execute Addnode");
            Assert(current.Params.Output[0].VolatileData.DataCount == 1 && current.Params.Output[5].VolatileData.DataCount == 1, "grouped IDs caused repeated graph/time output");
            var graph = JsonIO.DeserializeGraph(current.Params.Output[0].VolatileData.AllData(true).Single().ToString());
            Assert(graph.Nodes.Count == 4 && graph.Members.Count == 3, "migrated Addnode geometry is incorrect");
            Console.WriteLine("PASS compact Apply: " + (early ? "old eight-input" : "old thirteen-input") + " archive restores values, GUIDs and NodeIDs-only execution");
        }
        AdvancedParameters();
        CompactSplit();
        CompactRelocate();
        LegacyDedupe();
        MultipleRulesRejectOnce();
        DocumentWires();
    }

    private static void CompactRelocate()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            var graph = Graph(); graph.Nodes.Add(new BridgeNode { Id = "D", X = 2, Y = 2 });
            graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2 });
            Text(apply, 0, JsonIO.Serialize(graph)); Text(apply, 1, Stock()); Text(apply, 2, "relocateMember");
            Text(apply, 3, "AB"); Text(apply, 4, "C,D"); doc.NewSolution(true);
            Assert(Status(apply) == "Applied", "relocateMember cannot combine one EdgeID with two destination NodeIDs");
            var changed = JsonIO.DeserializeGraph(apply.Params.Output[0].VolatileData.AllData(true).Single().ToString());
            Assert(changed.Members.Count == 1 && changed.Members[0].From == "C" && changed.Members[0].To == "D", "compact relocate used wrong endpoints");
            Console.WriteLine("PASS compact Apply: relocateMember combines the chosen edge with two destination nodes");
        }
    }

    private static void LegacyDedupe()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var old = new LegacyApplyFixture(true); var graph = Graph();
            graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2 });
            graph.Members.Add(new BridgeMember { Id = "AB2", From = "B", To = "A", Length = 2 });
            Text(old, 0, JsonIO.Serialize(graph)); Text(old, 1, "dedupeMembers"); Text(old, 2, "*");
            var saved = new GH_IO.Serialization.GH_LooseChunk("legacy-dedupe"); Assert(old.Write(saved), "cannot save old wildcard target");
            var current = new ApplyGrammarRuleComponent(); Assert(current.Read(saved), "cannot migrate old wildcard target");
            doc.AddObject(current, false); doc.NewSolution(true);
            Assert(Status(current) == "Applied", "legacy dedupe wildcard became an invalid NodeID");
            var changed = JsonIO.DeserializeGraph(current.Params.Output[0].VolatileData.AllData(true).Single().ToString());
            Assert(changed.Members.Count == 1, "whole-graph cleanup did not remove the duplicate");
            Console.WriteLine("PASS compact Apply: migrated legacy wildcard still requests whole-graph dedupe");
        }
    }

    private static void MultipleRulesRejectOnce()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            var graph = Graph(); string original = JsonIO.Serialize(graph);
            Text(apply, 0, original); Text(apply, 1, Stock()); Text(apply, 2, "Addnode");
            ((Param_String)apply.Params.Input[2]).PersistentData.Append(new GH_String("Splitedge"));
            Text(apply, 4, "A,B,C");
            ((Param_Point)apply.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1, 1, .5)));
            doc.NewSolution(true);
            Assert(Status(apply) == "Rejected" && apply.Params.Output[5].VolatileData.DataCount == 1,
                "multiple Rule values silently ran multiple operations/timers");
            Assert(apply.Params.Output[0].VolatileData.AllData(true).Single().ToString() == original,
                "invalid multiple rules changed the graph");
            Console.WriteLine("PASS compact Apply: multiple Rule names reject as one operation and retain one time value");
        }
    }

    private static void CompactSplit()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            var graph = Graph(); graph.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2,
                AssignedStockId = "S", AssignedStockPieceId = "S#1" });
            Text(apply, 0, JsonIO.Serialize(graph)); Text(apply, 1, Stock()); Text(apply, 2, "Splitedge");
            Text(apply, 3, "AB"); Text(apply, 4, "C");
            ((Param_Point)apply.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1, 0, .5)));
            ((Param_Number)apply.Params.Input[6]).PersistentData.Clear();
            ((Param_Number)apply.Params.Input[6]).PersistentData.Append(new GH_Number(0));
            doc.NewSolution(true);
            Assert(Status(apply) == "Applied", "Splitedge alias with EdgeID/NodeIDs did not apply");
            var updated = JsonIO.DeserializeGraph(apply.Params.Output[0].VolatileData.AllData(true).Single().ToString());
            Assert(updated.Nodes.Count == 4 && updated.Members.Count == 3 && updated.Members.All(m => m.Id != "AB"),
                "compact Splitedge produced wrong topology");
            CutPlanAssertions.AssertValid(updated, JsonIO.DeserializeStock(Stock()),
                "compact Splitedge produced overlapping or unavailable cuts");
            Console.WriteLine("PASS compact Apply: Splitedge uses EdgeID and grouped NodeIDs without a legacy target port");
        }
    }

    private static void AdvancedParameters()
    {
        var old = new LegacyApplyFixture(); Text(old, 1, "addNodeToStock"); Text(old, 3, "{\"allowCutting\":false,\"minHeight\":0.02}");
        var id = old.Params.Input[3].InstanceGuid;
        var saved = new GH_IO.Serialization.GH_LooseChunk("old-advanced"); Assert(old.Write(saved), "cannot save old advanced params");
        var current = new ApplyGrammarRuleComponent(); Assert(current.Read(saved), "cannot migrate old advanced params");
        Assert(current.Params.Input.Count == 9 && current.Params.Input[8].InstanceGuid == id, "non-default advanced params were discarded");
        var text = ((Param_String)current.Params.Input[8]).PersistentData.AllData(true).Single().ToString();
        Assert(text.Contains("allowCutting") && text.Contains("0.02"), "advanced params value changed during migration");
        var compact = new GH_IO.Serialization.GH_LooseChunk("compact-again"); Assert(current.Write(compact), "cannot resave compact component");
        var reloaded = new ApplyGrammarRuleComponent(); Assert(reloaded.Read(compact), "cannot reload compact component");
        Assert(reloaded.Params.Input.Count == 9 && ((Param_String)reloaded.Params.Input[8]).PersistentData.AllData(true).Single().ToString() == text,
            "second save/read duplicated or lost advanced params");
        Console.WriteLine("PASS compact Apply: non-default advanced Params survive migration and a second save/read");
    }

    private sealed class TestInfo : GH_AssemblyInfo
    {
        public override string Name => "PooledStockIntegration";
        public override Guid Id => new Guid("d94ebf74-947d-4d70-8986-a209e37c8f48");
        public override string Description => "Component archive regression";
        public override string AuthorName => "Tests";
        public override string AuthorContact => "";
        public override Bitmap Icon => null;
    }

    // Register the source-under-test proxy only inside this headless process;
    // otherwise document loading could accidentally instantiate an installed GHA.
    private static void DocumentWires()
    {
        var server = Grasshopper.Instances.ComponentServer;
        var proxyType = typeof(GH_Component).Assembly.GetType("Grasshopper.Kernel.GH_CompiledObjectProxy");
        var constructor = proxyType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(c => c.GetParameters().Length == 2);
        var info = new TestInfo();
        server.AddProxyLibraryInfo(info);
        var proxies = (IDictionary)server.GetType().GetField("_proxies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        var id = new ApplyGrammarRuleComponent().ComponentGuid;
        // This host does not load the built-in GHA libraries. Register the
        // source/consumer types too, avoiding placeholder parameters on Read.
        var objects = new IGH_DocumentObject[] { new ApplyGrammarRuleComponent(), new Param_String(), new Param_GenericObject() };
        var previous = objects.ToDictionary(o => o.ComponentGuid, o => proxies.Contains(o.ComponentGuid) ? proxies[o.ComponentGuid] : null);
        foreach (var obj in objects)
            proxies[obj.ComponentGuid] = (IGH_ObjectProxy)constructor.Invoke(new object[] { obj, info });
        try
        {
            Assert(server.EmitObject(id) is ApplyGrammarRuleComponent, "document proxy is not the current source component");
            using (var oldDoc = new GH_Document())
            using (var newDoc = new GH_Document())
            {
                oldDoc.Enabled = false;
                var old = new LegacyApplyFixture(); oldDoc.AddObject(old, false);
                Text(old, 1, "Addnode");
                var sources = new[] { new Param_String(), new Param_String(), new Param_String() };
                foreach (var p in sources) oldDoc.AddObject(p, false);
                sources[0].PersistentData.Append(new GH_String(JsonIO.Serialize(Graph())));
                sources[1].PersistentData.Append(new GH_String(Stock()));
                sources[2].PersistentData.Append(new GH_String("A,B,C"));
                old.Params.Input[0].AddSource(sources[0]); old.Params.Input[4].AddSource(sources[1]); old.Params.Input[9].AddSource(sources[2]);
                ((Param_Point)old.Params.Input[10]).PersistentData.Append(new GH_Point(new Point3d(1, 1, .5)));
                int[] oldOutputs = { 0, 1, 2, 3, 5, 6, 7, 8, 11, 12 };
                int[] newOutputs = { 0, 1, 2, 6, 7, 3, 4, 5, 8, 9 };
                var consumers = oldOutputs.Select(index => {
                    var p = new Param_GenericObject(); oldDoc.AddObject(p, false); p.AddSource(old.Params.Output[index]); return p;
                }).ToArray();
                var archive = new GH_IO.Serialization.GH_LooseChunk("whole-document");
                Assert(oldDoc.Write(archive), "cannot write full old canvas");
                Assert(newDoc.Read(archive), "cannot read full old canvas");
                var migrated = newDoc.Objects.OfType<ApplyGrammarRuleComponent>().Single();
                Assert(migrated.Params.Input[0].Sources.Single().InstanceGuid == sources[0].InstanceGuid &&
                    migrated.Params.Input[1].Sources.Single().InstanceGuid == sources[1].InstanceGuid &&
                    migrated.Params.Input[4].Sources.Single().InstanceGuid == sources[2].InstanceGuid, "upstream wires moved to wrong inputs");
                for (int i = 0; i < consumers.Length; i++)
                {
                    var loaded = newDoc.Objects.OfType<IGH_Param>().SingleOrDefault(p => p.InstanceGuid == consumers[i].InstanceGuid);
                    Assert(loaded != null, "consumer " + consumers[i].InstanceGuid + " was not restored; objects=" +
                        string.Join("; ", newDoc.Objects.Select(o => o.GetType().FullName + "=" + o.InstanceGuid)));
                    Assert(loaded.Sources.Count == 1 && loaded.Sources[0].InstanceGuid == migrated.Params.Output[newOutputs[i]].InstanceGuid,
                        "downstream wire lost or mapped to wrong semantic output " + oldOutputs[i]);
                }
                GH_Document.EnableSolutions = true;
                newDoc.Enabled = true; newDoc.NewSolution(true);
                var report = migrated.Params.Output[7].VolatileData.AllData(true).FirstOrDefault();
                Assert(report != null && report.ToString() == "Applied" && migrated.Params.Output[5].VolatileData.DataCount == 1,
                    "full migrated canvas did not run once; errors=" + string.Join("; ", migrated.RuntimeMessages(GH_RuntimeMessageLevel.Error)) +
                    "; warnings=" + string.Join("; ", migrated.RuntimeMessages(GH_RuntimeMessageLevel.Warning)));
                Console.WriteLine("PASS compact Apply: full canvas round-trip preserves upstream wires and all retained downstream output wires");
            }
        }
        finally
        {
            foreach (var entry in previous)
                if (entry.Value != null) proxies[entry.Key] = entry.Value; else proxies.Remove(entry.Key);
        }
    }
}
