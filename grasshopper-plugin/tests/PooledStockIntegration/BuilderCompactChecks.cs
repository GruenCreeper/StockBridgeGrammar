using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using StockBridgeGrammar.Components;

internal sealed class LegacyParamsFixture : GH_Component
{
    internal LegacyParamsFixture() : base("StockBridge Rule Params Builder", "SBParams", "Old parameter fixture", "Tests", "Tests") { }
    public override Guid ComponentGuid => new Guid("12345678-aaaa-aaaa-aaaa-a00000000010");
    protected override Bitmap Icon => null;
    protected override void RegisterInputParams(GH_InputParamManager p)
    {
        p.AddTextParameter("Rule ID", "R", "", GH_ParamAccess.item);
        p.AddBooleanParameter("Use Defaults", "Def", "", GH_ParamAccess.item, false);
        p.AddIntegerParameter("DEPRECATED Split Count", "Sc", "", GH_ParamAccess.item, 2);
        p.AddNumberParameter("DEPRECATED Position Ratio", "Pr", "", GH_ParamAccess.item, .5);
        p.AddTextParameter("DEPRECATED Diagonal Direction", "Dd", "", GH_ParamAccess.item, "forward");
        p.AddTextParameter("DEPRECATED Target Stock ID", "Ts", "", GH_ParamAccess.item, "auto");
        p.AddNumberParameter("DEPRECATED Max Shift Distance", "Ms", "", GH_ParamAccess.item, .5);
        p.AddIntegerParameter("Fan Count", "Fc", "", GH_ParamAccess.item, 3);
        p.AddBooleanParameter("DEPRECATED Preserve Chords", "Pc", "", GH_ParamAccess.item, true);
        p.AddNumberParameter("DEPRECATED Cage Height", "Ch", "", GH_ParamAccess.item, 1);
        p.AddNumberParameter("DEPRECATED Amplitude", "Amp", "", GH_ParamAccess.item, .3);
        p.AddTextParameter("Extra Params JSON", "X", "", GH_ParamAccess.item, "{}");
    }
    protected override void RegisterOutputParams(GH_OutputParamManager p)
    {
        p.AddTextParameter("Params JSON", "P", "", GH_ParamAccess.item);
        p.AddTextParameter("Effective Params", "EP", "", GH_ParamAccess.item);
        p.AddTextParameter("Warnings", "W", "", GH_ParamAccess.list);
    }
    protected override void SolveInstance(IGH_DataAccess data) { }
}

internal static class BuilderCompactChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception("Compact Params: " + message); }
    public static void Run()
    {
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var old = new LegacyParamsFixture();
            ((Param_String)old.Params.Input[0]).PersistentData.Append(new GH_String("Addnode"));
            ((Param_Integer)old.Params.Input[7]).PersistentData.Clear();
            ((Param_Integer)old.Params.Input[7]).PersistentData.Append(new GH_Integer(4));
            ((Param_String)old.Params.Input[11]).PersistentData.Clear();
            ((Param_String)old.Params.Input[11]).PersistentData.Append(new GH_String("{\"allowCutting\":false,\"minHeight\":0.02}"));
            var source = new Param_Integer(); source.PersistentData.Append(new GH_Integer(4));
            old.Params.Input[7].AddSource(source);
            var guids = new[] { old.Params.Input[0].InstanceGuid, old.Params.Input[1].InstanceGuid, old.Params.Input[7].InstanceGuid, old.Params.Input[11].InstanceGuid };
            var saved = new GH_IO.Serialization.GH_LooseChunk("old-params"); Check(old.Write(saved), "cannot write old 12-port fixture");
            var current = new RuleParamsBuilderComponent(); Check(current.Read(saved), "cannot read old fixture");
            Check(current.Params.Input.Count == 4 && current.Params.Output.Count == 3 && !current.Params.Input.Any(p => p.Name.Contains("DEPRECATED")),
                "retired controls remain in compact builder");
            Check(current.Params.Input.Select(p => p.InstanceGuid).SequenceEqual(guids), "retained parameter identities moved by index instead of meaning");
            Check(((Param_Integer)current.Params.Input[2]).PersistentData.AllData(true).Single().ToString() == "4", "Fan Count value was lost");
            Check(((Param_String)current.Params.Input[3]).PersistentData.AllData(true).Single().ToString().Contains("0.02"), "Extra Params value was lost");
            var compactSaved = new GH_IO.Serialization.GH_LooseChunk("compact-params"); Check(current.Write(compactSaved), "cannot resave compact builder");
            var again = new RuleParamsBuilderComponent(); Check(again.Read(compactSaved), "cannot reread compact schema");
            Check(again.Params.Input.Count == 4, "second read duplicated or removed inputs");
            // For solving, use the retained persistent data rather than an unresolved external proxy.
            again.Params.Input[2].RemoveAllSources();
            doc.AddObject(again, false); doc.NewSolution(true);
            Check(again.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0, string.Join("; ", again.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            string json = again.Params.Output[0].VolatileData.AllData(true).Single().ToString();
            Check(json.Contains("allowCutting") && json.Contains("false") && json.Contains("0.02"), "compact builder did not execute new Addnode alias or preserve overrides");
            Console.WriteLine("PASS compact Params Builder: 12-to-4 migration preserves values/GUIDs and Addnode advanced overrides");
        }
        DocumentWires();
    }

    private static void DocumentWires()
    {
        using (var proxies = new TestDocumentProxyScope(new RuleParamsBuilderComponent(), new Param_String(), new Param_Integer(), new Param_Boolean()))
        using (var oldDoc = new GH_Document())
        using (var newDoc = new GH_Document())
        {
            oldDoc.Enabled = false;
            var old = new LegacyParamsFixture(); oldDoc.AddObject(old, false);
            var rule = new Param_String(); rule.PersistentData.Append(new GH_String("fanOutLoadPath")); oldDoc.AddObject(rule, false);
            var fan = new Param_Integer(); fan.PersistentData.Append(new GH_Integer(4)); oldDoc.AddObject(fan, false);
            var extra = new Param_String(); extra.PersistentData.Append(new GH_String("{\"example\":true}")); oldDoc.AddObject(extra, false);
            old.Params.Input[0].AddSource(rule); old.Params.Input[7].AddSource(fan); old.Params.Input[11].AddSource(extra);
            var consumer = new Param_String(); oldDoc.AddObject(consumer, false); consumer.AddSource(old.Params.Output[0]);
            var saved = new GH_IO.Serialization.GH_LooseChunk("old-builder-document");
            Check(oldDoc.Write(saved) && newDoc.Read(saved), "cannot round-trip a full legacy builder canvas");
            var current = newDoc.Objects.OfType<RuleParamsBuilderComponent>().Single();
            Check(current.Params.Input[0].Sources.Single().InstanceGuid == rule.InstanceGuid &&
                current.Params.Input[2].Sources.Single().InstanceGuid == fan.InstanceGuid &&
                current.Params.Input[3].Sources.Single().InstanceGuid == extra.InstanceGuid, "full-document input wires mapped to wrong compact controls");
            var output = newDoc.Objects.OfType<Param_String>().Single(p => p.InstanceGuid == consumer.InstanceGuid);
            Check(output.Sources.Single().InstanceGuid == current.Params.Output[0].InstanceGuid, "full-document output wire lost");
            GH_Document.EnableSolutions = true; newDoc.Enabled = true; newDoc.NewSolution(true);
            string json = current.Params.Output[0].VolatileData.AllData(true).Single().ToString();
            Check(json.Contains("4") && json.Contains("example"), "full migrated builder did not use wired count/JSON");
            Console.WriteLine("PASS compact Params Builder: full old canvas preserves input/output wires and executes migrated controls");
        }
    }
}
