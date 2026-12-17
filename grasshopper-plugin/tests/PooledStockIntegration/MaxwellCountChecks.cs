using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Newtonsoft.Json.Linq;
using Rhino.Geometry;
using StockBridgeGrammar.Components;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class MaxwellCountChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("Maxwell count: " + message); }

    // Four spatial nodes with four members have count balance 4 - (3*4-6) = -2.
    // This intentionally incomplete frame tests the diagnostic, not stability.
    private static BridgeGraph Source(bool supported = true) => new BridgeGraph {
        Nodes = new List<BridgeNode> {
            new BridgeNode { Id = "A", IsSupport = supported ? (bool?)true : null },
            new BridgeNode { Id = "B", X = 2 },
            new BridgeNode { Id = "C", Y = 2 },
            new BridgeNode { Id = "D", Z = 2 }
        },
        Members = new List<BridgeMember> {
            new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2 },
            new BridgeMember { Id = "AC", From = "A", To = "C", Length = 2 },
            new BridgeMember { Id = "AD", From = "A", To = "D", Length = 2 },
            new BridgeMember { Id = "BC", From = "B", To = "C", Length = Math.Sqrt(8) }
        }
    };

    private static List<StockItem> Stock() => new List<StockItem> {
        new StockItem { Id = "S", Length = 3.5, Width = .1, Height = .15, Count = 20 }
    };

    private static void Deficit(GrammarRuleResult result, bool supported)
    {
        Check(result.Graph != null, "rule refused: " + string.Join("; ", result.Warnings));
        Check(result.Graph.Nodes.Count == 5 && result.Graph.Members.Count == 7,
            "expected one new node and three net members");
        string diagnostic;
        if (supported)
        {
            Check(!result.Warnings.Any(w => w.StartsWith("Maxwell", StringComparison.Ordinal)),
                "support flags with unknown constraint directions were incorrectly treated as a structural deficit");
            diagnostic = string.Join(" ", result.Remarks);
            Check(diagnostic.Contains("n=5, m=7") && diagnostic.Contains("-2"),
                "raw supported-geometry counts were lost: " + diagnostic);
            Check(diagnostic.IndexOf("support", StringComparison.OrdinalIgnoreCase) >= 0 &&
                diagnostic.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0 &&
                diagnostic.IndexOf("not assessed", StringComparison.OrdinalIgnoreCase) >= 0,
                "supported count did not explain unknown constraints and absent assessment: " + diagnostic);
        }
        else
        {
            diagnostic = result.Warnings.Single(w => w.StartsWith("Maxwell member-count deficit", StringComparison.Ordinal));
            Check(diagnostic.Contains("3-D geometry") && diagnostic.Contains("n=5, m=7") &&
                diagnostic.Contains("count balance = -2 < 0"), "incorrect spatial deficit/counts: " + diagnostic);
            Check(diagnostic.Contains("Support constraints are excluded") && diagnostic.Contains("does not determine stability"),
                "count warning lost its limits");
        }
        Check(result.Step.Note.Contains("Δn=+1, Δm=+3") &&
            result.Step.Note.Contains("count balance -2 (3-D geometry) → -2 (3-D geometry)") &&
            result.Step.Note.Contains(supported ? "preserves the unrestrained reference balance" :
                "repeating it alone does not remove an existing deficit"),
            "history did not explain the unchanged deficit");
        Check(!diagnostic.Contains("DoF") && !result.Step.Note.Contains("DoF"),
            "member count was incorrectly labelled as degrees of freedom");
    }

    public static void Run()
    {
        foreach (bool supported in new[] { true, false })
        {
            var added = GrammarRules.Apply(Source(supported), "Addnode", "A,B,C",
                JObject.Parse("{\"targetPoint\":[1,1,0.5],\"searchRadius\":0}"), Stock());
            Deficit(added, supported);
            var split = GrammarRules.Apply(Source(supported), "Splitedge", "AB,C,D",
                JObject.Parse("{\"foldAt\":[1,0,0.5],\"searchRadius\":0}"), Stock());
            Deficit(split, supported);
        }
        Console.WriteLine("PASS Maxwell count: actual spatial Addnode/Splitedge retain raw -2; unknown support constraints produce information, unsupported deficits still warn");

        var tetrahedron = Source(false);
        tetrahedron.Members.Add(new BridgeMember { Id = "BD", From = "B", To = "D", Length = Math.Sqrt(8) });
        tetrahedron.Members.Add(new BridgeMember { Id = "CD", From = "C", To = "D", Length = Math.Sqrt(8) });
        tetrahedron.Members.Add(new BridgeMember { Id = "ABdup", From = "A", To = "B", Length = 2 });
        var balanced = GrammarRules.Apply(tetrahedron, "dedupeMembers", "*", new JObject(), Stock());
        Check(balanced.Graph != null && !balanced.Warnings.Any(w => w.StartsWith("Maxwell", StringComparison.Ordinal)),
            "balanced member count incorrectly warned of a deficit");
        Check(balanced.Step.Note.Contains("balanced member count") && balanced.Step.Note.Contains("not a stability"),
            "balanced count was presented as a stability result");

        var planar = Source(false); planar.Nodes.RemoveAll(n => n.Id == "D"); planar.Members.RemoveAll(m => m.Id == "AD");
        planar.Members.Add(new BridgeMember { Id = "ABdup", From = "A", To = "B", Length = 2 });
        var triangle = GrammarRules.Apply(planar, "dedupeMembers", "*", new JObject(), Stock());
        Check(triangle.Step.Note.Contains("2-D geometry, n=3, m=3") && triangle.Step.Note.Contains("Count excludes support constraints"),
            "planar geometry classification was presented as a restrained structural analysis");
        Console.WriteLine("PASS Maxwell count: balanced spatial and planar geometry counts remain explicitly separate from stability and support analysis");
        LegacySupportFlagsDoNotInventConstraints();
        SupportedApplyReport();
    }

    private static void LegacySupportFlagsDoNotInventConstraints()
    {
        var graph = new BridgeGraph();
        for (int i = 0; i < 10; i++)
            graph.Nodes.Add(new BridgeNode { Id = "N" + i, X = i % 3, Y = (i / 3) % 3,
                Z = i == 9 ? 1 : 0, IsSupport = i < 4 ? (bool?)true : null });
        for (int i = 0; i < 10 && graph.Members.Count < 22; i++)
        for (int j = i + 1; j < 10 && graph.Members.Count < 22; j++)
        {
            var a = graph.Nodes[i]; var b = graph.Nodes[j];
            graph.Members.Add(new BridgeMember { Id = "M" + graph.Members.Count, From = a.Id, To = b.Id,
                Length = new Point3d(a.X,a.Y,a.Z).DistanceTo(new Point3d(b.X,b.Y,b.Z)) });
        }
        // Old graphs carry Boolean support markers, without restraint directions
        // or any reaction/constraint count. Keep that schema readable.
        string legacy = new JObject { ["nodes"] = JArray.FromObject(graph.Nodes),
            ["members"] = JArray.FromObject(graph.Members) }.ToString();
        var restored = JsonIO.DeserializeGraph(legacy);
        Check(restored.Nodes.Count(n => n.IsSupport == true) == 4 && restored.Members.Count == 22,
            "legacy Boolean support markers or members were not preserved");
        Check(restored.Loads.Count == 0 && restored.History.Count == 0, "legacy omitted fields lost their defaults");
        restored.Members.Add(new BridgeMember { Id = "Duplicate", From = "N0", To = "N1", Length = 1 });
        var result = GrammarRules.Apply(restored, "dedupeMembers", "*", new JObject(), Stock());
        Check(result.Graph != null && result.Graph.Nodes.Count == 10 && result.Graph.Members.Count == 22,
            "legacy supported graph could not run an existing rule");
        Check(!result.Warnings.Any(w => w.StartsWith("Maxwell", StringComparison.Ordinal)),
            "four Boolean supports produced a fabricated full structural count");
        string remarks = string.Join(" ", result.Remarks);
        Check(remarks.Contains("n=10, m=22") && remarks.Contains("-2") &&
            remarks.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0 &&
            remarks.IndexOf("not assessed", StringComparison.OrdinalIgnoreCase) >= 0,
            "n=10/m=22 supported graph failed to retain raw count with an explicit unknown assessment: " + remarks);
        Check(!remarks.Contains("r=8") && !remarks.Contains("r=12") &&
            !remarks.Contains("8 constraints") && !remarks.Contains("12 constraints"),
            "Boolean support flags were multiplied into assumed constraint counts");
        Console.WriteLine("PASS Maxwell count: legacy n=10/m=22/four-support graph stays readable and does not invent restraint directions or a support constraint count");
    }

    private static void Text(GH_Component component, int port, string value)
    {
        var input = (Param_String)component.Params.Input[port];
        input.PersistentData.Clear(); input.PersistentData.Append(new GH_String(value));
    }

    private static void SupportedApplyReport()
    {
        GH_Document.EnableSolutions = true;
        using (var doc = new GH_Document())
        {
            doc.Enabled = true;
            var apply = new ApplyGrammarRuleComponent(); doc.AddObject(apply, false);
            Text(apply, 0, JsonIO.Serialize(Source())); Text(apply, 1, JsonIO.Serialize(Stock()));
            Text(apply, 2, "Addnode"); Text(apply, 4, "A,B,C");
            ((Param_Point)apply.Params.Input[5]).PersistentData.Append(new GH_Point(new Point3d(1,1,.5)));
            ((Param_Number)apply.Params.Input[6]).PersistentData.Clear();
            ((Param_Number)apply.Params.Input[6]).PersistentData.Append(new GH_Number(0));
            ((Param_Boolean)apply.Params.Input[7]).PersistentData.Clear();
            ((Param_Boolean)apply.Params.Input[7]).PersistentData.Append(new GH_Boolean(false));
            doc.NewSolution(true);
            Check(apply.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                "supported Addnode failed in the actual GH component");
            var report = apply.Params.Output[7].VolatileData.AllData(true).Select(x => x.ToString()).ToList();
            Check(report.First() == "Applied" && report.Any(r => r.Contains("n=5, m=7") && r.Contains("-2")),
                "informational supported Maxwell count did not reach Apply.Report");
            string warnings = string.Join(" ", apply.RuntimeMessages(GH_RuntimeMessageLevel.Warning));
            Check(!warnings.Contains("Maxwell"), "Apply promoted supported-count information back into a runtime warning");
            Check(warnings.Contains("4 unassigned existing member") &&
                new[] { "AB", "AC", "AD", "BC" }.All(id => warnings.Contains(id)),
                "removing the unsupported Maxwell conclusion also hid the separate inventory warning or its member IDs");
        }
        Console.WriteLine("PASS Maxwell count: actual Apply.Report retains supported count information without a Maxwell warning; inventory warnings remain visible");
    }
}
