using System;
using System.Collections.Generic;
using System.Collections;
using System.Drawing;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using Newtonsoft.Json.Linq;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using StockBridgeGrammar.Utils;

internal static class ExternalLoadInputChecks
{
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception("External loads: " + message); }
    private static void Reject(Action action, string text)
    {
        try { action(); }
        catch (ArgumentException error) { Assert(error.Message.Contains(text), "wrong rejection: " + error.Message); return; }
        throw new Exception("External loads: expected rejection containing " + text);
    }
    private static List<IGH_Goo> Goo(params IGH_Goo[] values) => values.ToList();
    private static List<Point3d> Points(params Point3d[] points) => points.ToList();

    public static void Run()
    {
        var a = new Point3d(0, 0, 0); var b = new Point3d(2, 0, 0);
        var downA = new GH_Line(new Line(a, a + new Vector3d(0, 0, -6)));
        var downB = new GH_Line(new Line(b, b + new Vector3d(0, 0, -6)));
        var notes = new List<string>();
        var parsed = ExternalLoadInput.Convert(Goo(downA, downB), Points(a, b), .001, notes);
        Assert(parsed.FromLines && parsed.Points.Count == 2 && parsed.Vectors.All(v => v == new Vector3d(0, 0, -6)),
            "VGS line direction or original 6 kN magnitude was changed");
        Assert(parsed.Vectors.Aggregate(Vector3d.Zero, (sum, v) => sum + v) == new Vector3d(0, 0, -12), "line import lost total force");
        var inferred = ExternalLoadInput.Convert(Goo(downA, downB), new List<Point3d>(), .001, notes);
        Assert(inferred.Points.SequenceEqual(new[] { a, b }) && inferred.Vectors.SequenceEqual(parsed.Vectors), "line-only input did not use From");
        Assert(notes.Any(n => n.Contains("not supplied")), "inferred application points were not reported");
        var direct = ExternalLoadInput.Convert(Goo(new GH_Vector(new Vector3d(0, 0, -6))), Points(a), .001, null);
        Assert(!direct.FromLines && direct.Vectors.Single() == parsed.Vectors[0], "manual vectors changed");
        var wrappedLine = ExternalLoadInput.Convert(Goo(new GH_ObjectWrapper(downA.Value)), Points(a), .001, null);
        var wrappedVector = ExternalLoadInput.Convert(Goo(new GH_ObjectWrapper(new Vector3d(1, 2, -3))), Points(a), .001, null);
        Assert(wrappedLine.Vectors.Single().Z == -6 && wrappedVector.Vectors.Single() == new Vector3d(1, 2, -3), "wrapped geometry was not supported");
        var zero = ExternalLoadInput.Convert(Goo(new GH_Line(new Line(a, a))), Points(a), .001, null);
        Assert(zero.FromLines && zero.Vectors.Single() == Vector3d.Zero, "known zero line was mistaken for unknown force");
        var unknown = ExternalLoadInput.Convert(new List<IGH_Goo>(), Points(a), .001, null);
        Assert(unknown.Points.Count == 1 && unknown.Vectors.Count == 0 && !unknown.FromLines, "missing vector was fabricated as zero");
        var cast = new GH_Vector(); Assert(cast.CastFrom(downA) && cast.Value.Z == -6, "GH line-to-vector cast unitized the force");
        Console.WriteLine("PASS external loads: original VGS line direction/magnitude, paired points, line-only inference, vectors, wrappers and zero forces");

        Reject(() => ExternalLoadInput.Convert(Goo(downA, downB), Points(a), .001, null), "same number");
        Reject(() => ExternalLoadInput.Convert(Goo(downA, downB), Points(b, a), .001, null), "order");
        Reject(() => ExternalLoadInput.Convert(Goo(new GH_Line(new Line(downA.Value.To, downA.Value.From))), Points(a), .001, null), "reversed");
        Reject(() => ExternalLoadInput.Convert(Goo(downA, new GH_Vector(Vector3d.XAxis)), Points(a, b), .001, null), "either");
        Reject(() => ExternalLoadInput.Convert(Goo((IGH_Goo)null), Points(a), .001, null), "null");
        Reject(() => ExternalLoadInput.Convert(Goo(new GH_Vector(new Vector3d(double.NaN, 0, 0))), Points(a), .001, null), "non-finite");
        Reject(() => ExternalLoadInput.Convert(Goo(new GH_Vector(Vector3d.ZAxis)), new List<Point3d>(), .001, null), "require");
        Console.WriteLine("PASS external loads: count/order/reversed-line/mixed-type/null/nonfinite data reject without fabricating loads");
        ExternalLoadInput.ValidateSources(false, false, 0, 0);
        ExternalLoadInput.ValidateSources(false, true, 0, 2);
        ExternalLoadInput.ValidateSources(true, false, 2, 0);
        Reject(() => ExternalLoadInput.ValidateSources(false, true, 0, 0), "LV");
        Reject(() => ExternalLoadInput.ValidateSources(true, true, 2, 0), "LV");
        Reject(() => ExternalLoadInput.ValidateSources(true, false, 0, 0), "LP");
        Reject(() => ExternalLoadInput.ValidateSources(true, true, 0, 2), "LP");
        Console.WriteLine("PASS external loads: omitted optional inputs remain valid; connected-empty LP/LV fail before importing a graph");
        LiveLineInput();
        LiveEmptySources();
        LegacyVectorPersistence();
        LinePersistence();
        FullDocumentSources();
        ConvertedLoadsReachAddnode();
    }

    private static void LiveLineInput()
    {
        GH_Document.EnableSolutions = true;
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var source = new Param_Line(); var probe = new ConversionProbe();
            source.PersistentData.Append(new GH_Line(new Line(Point3d.Origin, new Point3d(0,0,-6))));
            doc.AddObject(source, false); doc.AddObject(probe, false);
            ((Param_Point)probe.Params.Input[0]).PersistentData.Append(new GH_Point(Point3d.Origin));
            probe.Params.Input[1].AddSource(source);
            doc.NewSolution(true);
            Assert(probe.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0 && probe.Result != null && probe.Result.Vectors.Single().Z == -6,
                "real GH line wire did not reach the generic input with its original magnitude");
        }
        Console.WriteLine("PASS external loads: actual GH Line source reaches the generic external-load input without unitizing");
    }

    private sealed class ConversionProbe : GH_Component
    {
        internal ExternalLoadData Result;
        internal ConversionProbe() : base("Load conversion probe", "Loads", "", "Tests", "Tests") { }
        public override Guid ComponentGuid => new Guid("70fc91e3-c622-4ca5-a6c6-1344c5b19c6a");
        protected override Bitmap Icon => null;
        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddPointParameter("LP", "LP", "", GH_ParamAccess.list); p[0].Optional = true;
            p.AddGenericParameter("Loads", "Loads", "", GH_ParamAccess.list); p[1].Optional = true;
        }
        protected override void RegisterOutputParams(GH_OutputParamManager p) { }
        protected override void SolveInstance(IGH_DataAccess data)
        {
            Result = null;
            var points = new List<Point3d>(); var values = new List<IGH_Goo>();
            data.GetDataList(0, points); data.GetDataList(1, values);
            try
            {
                ExternalLoadInput.ValidateSources(Params.Input[0].SourceCount > 0,
                    Params.Input[1].SourceCount > 0, points.Count, values.Count);
                Result = ExternalLoadInput.Convert(values, points, .01, new List<string>());
            }
            catch (ArgumentException error) { AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message); }
        }
    }

    private static void LiveEmptySources()
    {
        GH_Document.EnableSolutions = true;
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var source = new Param_Line(); var points = new Param_Point(); var probe = new ConversionProbe();
            doc.AddObject(source, false); doc.AddObject(points, false); doc.AddObject(probe, false);
            ((Param_Point)probe.Params.Input[0]).PersistentData.Append(new GH_Point(Point3d.Origin));
            probe.Params.Input[1].AddSource(source);
            doc.NewSolution(true);
            Assert(probe.Result == null && probe.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(e => e.Contains("LV")),
                "empty connected VGS line source silently imported point-only loads");

            source.PersistentData.Append(new GH_Line(new Line(Point3d.Origin, new Point3d(0,0,-6))));
            source.ExpireSolution(false); probe.ExpireSolution(false); doc.NewSolution(true);
            Assert(probe.Result != null && probe.Result.Vectors.Single().Z == -6 &&
                probe.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0, "import did not recover after the VGS source supplied loads");

            probe.Params.Input[0].AddSource(points);
            probe.ExpireSolution(false); doc.NewSolution(true);
            Assert(probe.Result == null && probe.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(e => e.Contains("LP")),
                "empty connected point source was silently ignored in favor of line inference");

            probe.Params.Input[0].RemoveSource(points);
            ((Param_Point)probe.Params.Input[0]).PersistentData.Clear();
            probe.ExpireSolution(false); doc.NewSolution(true);
            Assert(probe.Result != null && probe.Result.Points.Single() == Point3d.Origin && probe.Result.Vectors.Single().Z == -6,
                "omitting LP no longer infers the application point from a valid VGS line");
        }
        Console.WriteLine("PASS external loads: actual GH empty LP/LV wires reject clearly and recover once data is supplied or optional LP is disconnected");
    }

    private static void LegacyVectorPersistence()
    {
        var legacy = new LegacyVectorRecognize(); legacy.CreateAttributes();
        var old = (Param_Vector)legacy.Params.Input[6];
        old.PersistentData.Append(new GH_Vector(new Vector3d(0, 0, -6)), new GH_Path(3));
        old.PersistentData.Append(new GH_Vector(new Vector3d(1, 2, -3)), new GH_Path(3));
        var id = old.InstanceGuid;
        var archive = new GH_IO.Serialization.GH_LooseChunk("old-vector-recognize");
        Assert(legacy.Write(archive), "cannot write legacy vector parameter");
        var current = new RecognizeStructureComponent(); Assert(current.Read(archive), "cannot read legacy vector parameter");
        Assert(current.Params.Input.Count == 9 && current.Params.Input[6] is Param_GenericObject && current.Params.Input[6].InstanceGuid == id &&
            current.Params.Input[8].Optional && current.Params.Input[8].NickName == "Fix" &&
            current.Params.Input.Take(8).Select(p => p.InstanceGuid).SequenceEqual(legacy.Params.Input.Select(p => p.InstanceGuid)),
            "new external-load input lost old port identity");
        var input = (Param_GenericObject)current.Params.Input[6];
        var values = input.PersistentData.AllData(true).ToList();
        Assert(values.Count == 2 && values.All(v => v is GH_Vector) && ((GH_Vector)values[0]).Value.Z == -6 && ((GH_Vector)values[1]).Value.Y == 2,
            "legacy vector persistence was silently read as points or strings");
        Assert(input.PersistentData.Paths.Single().ToString() == "{3}", "legacy vector branch was lost");
        var again = new GH_IO.Serialization.GH_LooseChunk("new-generic-recognize");
        Assert(current.Write(again), "cannot resave new external-load input");
        var reload = new RecognizeStructureComponent(); Assert(reload.Read(again), "cannot reload new external-load input");
        var repeated = ((Param_GenericObject)reload.Params.Input[6]).PersistentData.AllData(true).ToList();
        Assert(repeated.Count == 2 && repeated.All(v => v is GH_Vector) && ((GH_Vector)repeated[0]).Value.Z == -6,
            "new external-load input changed persistent types on the second save");
        Console.WriteLine("PASS external loads: legacy vector GUIDs, values and branches survive generic-input migration and a second save/read");
    }

    private static void LinePersistence()
    {
        var current = new RecognizeStructureComponent(); current.CreateAttributes();
        var parameter = (Param_GenericObject)current.Params.Input[6];
        var original = new Line(new Point3d(2, 3, 4), new Point3d(2, 3, -2));
        parameter.PersistentData.Append(new GH_Line(original), new GH_Path(4, 2));
        var saved = new GH_IO.Serialization.GH_LooseChunk("line-input");
        Assert(current.Write(saved), "cannot serialize line input");
        var loaded = new RecognizeStructureComponent(); Assert(loaded.Read(saved), "cannot read line input");
        var restored = (Param_GenericObject)loaded.Params.Input[6];
        var line = restored.PersistentData.AllData(true).Single() as GH_Line;
        Assert(line != null && line.Value.From == original.From && line.Value.To == original.To &&
            restored.PersistentData.Paths.Single().ToString() == "{4;2}", "line endpoints, direction or branch changed after save/read");
        Console.WriteLine("PASS external loads: internalized line endpoints and branches survive generic input save/read");
    }

    private static void ConvertedLoadsReachAddnode()
    {
        var a = new Point3d(0, 0, 0); var b = new Point3d(2, 0, 0); var c = new Point3d(0, 2, 0);
        var parsed = ExternalLoadInput.Convert(Goo(new GH_Line(new Line(a, a + new Vector3d(0, 0, -6))),
            new GH_Line(new Line(b, b + new Vector3d(0, 0, -6)))), Points(a, b), .01, new List<string>());
        var graph = Recognizer.ImportAnalysisEdges(new List<Recognizer.EdgeData> {
            new Recognizer.EdgeData(a,b,2), new Recognizer.EdgeData(b,c,Math.Sqrt(8)), new Recognizer.EdgeData(c,a,2)
        }, new Recognizer.Options { Tolerance = .01 }, new[] { "AB", "BC", "CA" }, new double[0], null, parsed.Points, parsed.Vectors);
        for (int i = 0; i < graph.Members.Count; i++)
        {
            graph.Members[i].AssignedStockId = "Base";
            graph.Members[i].AssignedStockPieceId = "Base#" + (i + 1);
        }
        var stock = new List<StockItem> {
            new StockItem { Id="Base",Length=3.5,Width=.1,Height=.1,Count=3 },
            new StockItem { Id="New",Length=3.5,Width=.1,Height=.1,Count=3 }
        };
        var parameters = new JObject { ["corners"] = new JArray(graph.Nodes.Select(n => n.Id)),
            ["targetPoint"] = new JArray(1,1,.5), ["searchRadius"] = 1 };
        var result = GrammarRules.Apply(GraphWorkflow.Snapshot(graph), "Addnode", "", parameters, stock);
        Assert(result.Graph != null, "Addnode refused imported external-load graph");
        Assert(GraphWorkflow.ApplySuccessfulRule(graph, result, "Addnode", "", parameters.ToString(), true), "Addnode made no change");
        Assert(result.Graph.Loads.Count == 3 && result.Graph.Loads.All(l => l.HasVector && l.Fz == -4) &&
            result.Graph.Loads.Sum(l => l.Fz.Value) == -12, "converted VGS force was not preserved across three-point averaging");
        Assert(!result.Warnings.Any(w => w.Contains("original total external load is missing")), "valid converted loads triggered missing-total warning");
        Console.WriteLine("PASS external loads: VGS lines -> Recognizer -> Addnode retain 12 kN and average to three 4 kN loads");
    }

    private sealed class ProbeInfo : GH_AssemblyInfo
    {
        public override string Name => "ExternalLoadArchiveProbe";
        public override Guid Id => new Guid("5e26feae-0db9-4588-8a62-20a72ce78e66");
        public override string Description => "External-load archive regression";
        public override string AuthorName => "Tests";
        public override string AuthorContact => "";
        public override Bitmap Icon => null;
    }

    private static void FullDocumentSources()
    {
        bool solutionsEnabled = GH_Document.EnableSolutions;
        var server = Grasshopper.Instances.ComponentServer;
        var proxyType = typeof(GH_Component).Assembly.GetType("Grasshopper.Kernel.GH_CompiledObjectProxy");
        var constructor = proxyType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(x => x.GetParameters().Length == 2);
        var info = new ProbeInfo(); server.AddProxyLibraryInfo(info);
        var proxies = (IDictionary)server.GetType().GetField("_proxies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        var previous = new Dictionary<Guid, object>();
        foreach (var instance in new IGH_DocumentObject[] { new RecognizeStructureComponent(), new Param_Vector() })
        {
            previous[instance.ComponentGuid] = proxies.Contains(instance.ComponentGuid) ? proxies[instance.ComponentGuid] : null;
            proxies[instance.ComponentGuid] = constructor.Invoke(new object[] { instance, info });
        }
        try
        {
            using (var oldDoc = new GH_Document())
            using (var currentDoc = new GH_Document())
            {
                oldDoc.Enabled = false;
                var legacy = new LegacyVectorRecognize(); var source = new Param_Vector();
                source.PersistentData.Append(new GH_Vector(new Vector3d(0,0,-6)));
                oldDoc.AddObject(legacy, false); oldDoc.AddObject(source, false);
                legacy.Params.Input[6].AddSource(source);
                var id = legacy.Params.Input[6].InstanceGuid;
                var saved = new GH_IO.Serialization.GH_LooseChunk("external-source-document");
                Assert(oldDoc.Write(saved) && currentDoc.Read(saved), "cannot round-trip external-load source document");
                var loaded = currentDoc.Objects.OfType<RecognizeStructureComponent>().Single();
                Assert(loaded.Params.Input[6].InstanceGuid == id && loaded.Params.Input[6].Sources.Single().InstanceGuid == source.InstanceGuid,
                    "changing Vector to Generic lost the old input GUID or upstream wire");
            }
        }
        finally
        {
            foreach (var pair in previous)
                if (pair.Value == null) proxies.Remove(pair.Key); else proxies[pair.Key] = pair.Value;
            GH_Document.EnableSolutions = solutionsEnabled;
        }
        Console.WriteLine("PASS external loads: full old document preserves the vector input GUID and source wire after generic migration");
    }

    private sealed class LegacyVectorRecognize : GH_Component
    {
        internal LegacyVectorRecognize() : base("StockBridge Recognize Structure", "SBRecognize", "Legacy vector input fixture", "Tests", "Tests") { }
        public override Guid ComponentGuid => new Guid("12345678-1111-1111-1111-100000000001");
        protected override Bitmap Icon => null;
        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddCurveParameter("Edge Lines", "EdgeLn", "", GH_ParamAccess.list);
            p.AddNumberParameter("Tolerance", "Tol", "", GH_ParamAccess.item, .01);
            p.AddPointParameter("Support Points", "S", "", GH_ParamAccess.list);
            p.AddNumberParameter("Edge Forces", "EdgeMag", "", GH_ParamAccess.list);
            p.AddTextParameter("Edge IDs", "EdgeID", "", GH_ParamAccess.list);
            p.AddPointParameter("Load Points", "LP", "", GH_ParamAccess.list);
            p.AddVectorParameter("Load Vectors", "LV", "", GH_ParamAccess.list);
            p.AddTextParameter("Existing Graph", "G0", "", GH_ParamAccess.item);
        }
        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddPointParameter("Nodes", "N", "", GH_ParamAccess.list);
            p.AddTextParameter("Members", "M", "", GH_ParamAccess.list);
            p.AddLineParameter("Member Lines", "L", "", GH_ParamAccess.list);
            p.AddTextParameter("Graph JSON", "J", "", GH_ParamAccess.item);
            p.AddTextParameter("Report", "R", "", GH_ParamAccess.list);
            p.AddTextParameter("Warnings", "W", "", GH_ParamAccess.list);
        }
        public override bool Write(GH_IO.Serialization.GH_IWriter writer) { writer.SetInt32("CompactRecognizeSchema", 1); return base.Write(writer); }
        protected override void SolveInstance(IGH_DataAccess data) { }
    }
}
