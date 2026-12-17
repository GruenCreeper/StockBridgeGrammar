using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using StockBridgeGrammar.Components;

internal sealed class LegacyRecognizeFixture : GH_Component
{
    internal LegacyRecognizeFixture() : base("StockBridge Recognize Structure", "SBRecognize", "Old nine-input fixture", "Tests", "Tests") { }
    public override Guid ComponentGuid => new Guid("12345678-1111-1111-1111-100000000001");
    protected override Bitmap Icon => null;
    protected override void RegisterInputParams(GH_InputParamManager p)
    {
        p.AddCurveParameter("Edge Lines", "EdgeLn", "", GH_ParamAccess.list);
        p.AddNumberParameter("Tolerance", "Tol", "", GH_ParamAccess.item, .01);
        p.AddPointParameter("Support Points", "S", "", GH_ParamAccess.list);
        p.AddVectorParameter("Span Direction", "D", "", GH_ParamAccess.item, new Vector3d(1, 0, 0));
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
    protected override void SolveInstance(IGH_DataAccess data) { }
}

internal static class RecognizeCompactChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception("Compact Recognize: " + message); }
    public static void Run()
    {
        var old = new LegacyRecognizeFixture();
        ((Param_Number)old.Params.Input[1]).PersistentData.Clear();
        ((Param_Number)old.Params.Input[1]).PersistentData.Append(new GH_Number(.02));
        ((Param_Number)old.Params.Input[4]).PersistentData.Append(new GH_Number(-3));
        ((Param_String)old.Params.Input[5]).PersistentData.Append(new GH_String("AB"));
        ((Param_Point)old.Params.Input[6]).PersistentData.Append(new GH_Point(new Point3d(1, 0, 0)));
        ((Param_Vector)old.Params.Input[7]).PersistentData.Append(new GH_Vector(new Vector3d(0, 0, -12)));
        ((Param_String)old.Params.Input[8]).PersistentData.Append(new GH_String("{\"source\":\"preserve-me\"}"));
        var oldIds = old.Params.Input.Select(p => p.InstanceGuid).ToArray();
        var saved = new GH_IO.Serialization.GH_LooseChunk("old-recognize"); Check(old.Write(saved), "cannot write old nine-input fixture");
        var current = new RecognizeStructureComponent(); Check(current.Read(saved), "cannot migrate old fixture");
        int[] mapping = { 0, 1, 2, 4, 5, 6, 7, 8 };
        Check(current.Params.Input.Count == 9 && current.Params.Output.Count == 6 && !current.Params.Input.Any(p => p.Name == "Span Direction"),
            "unused Span Direction remains after migration");
        Check(current.Params.Input.Take(8).Select(p => p.InstanceGuid).SequenceEqual(mapping.Select(i => oldIds[i])), "retained input GUIDs were mapped by position");
        var fix = (Param_String)current.Params.Input[8];
        Check(fix.Optional && fix.Access == GH_ParamAccess.list && fix.NickName == "Fix" &&
            fix.PersistentData.DataCount == 0 && !oldIds.Contains(fix.InstanceGuid), "legacy graph invented or inherited support axes");
        fix.PersistentData.Append(new GH_String("Z,Z,XYZ,XYZ"));
        Check(((GH_Number)((Param_Number)current.Params.Input[1]).PersistentData.AllData(true).Single()).Value == .02 &&
            ((GH_Number)((Param_Number)current.Params.Input[3]).PersistentData.AllData(true).Single()).Value == -3,
            "tolerance or force value shifted during compaction");
        Check(((Param_String)current.Params.Input[4]).PersistentData.AllData(true).Single().ToString() == "AB" &&
            ((Param_String)current.Params.Input[7]).PersistentData.AllData(true).Single().ToString().Contains("preserve-me"),
            "EdgeID or Existing Graph value shifted during compaction");
        Check(current.Params.Input[3].Optional && current.Params.Input[4].Optional && current.Params.Input[5].Optional && current.Params.Input[6].Optional && current.Params.Input[7].Optional,
            "old required flags override optional analysis/load imports");
        var savedAgain = new GH_IO.Serialization.GH_LooseChunk("compact-recognize"); Check(current.Write(savedAgain), "cannot save compact version");
        var again = new RecognizeStructureComponent(); Check(again.Read(savedAgain), "cannot reread compact schema");
        Check(again.Params.Input.Count == 9 && again.Params.Input.Select(p => p.InstanceGuid).SequenceEqual(current.Params.Input.Select(p => p.InstanceGuid)),
            "compact roundtrip dropped or duplicated inputs");
        Check(((Param_String)again.Params.Input[8]).PersistentData.AllData(true).Single().ToString() == "Z,Z,XYZ,XYZ",
            "Fix codes did not survive roundtrip");
        Console.WriteLine("PASS compact Recognize: legacy direction removed, original GUIDs preserved, appended Fix survives roundtrip");
    }
}
