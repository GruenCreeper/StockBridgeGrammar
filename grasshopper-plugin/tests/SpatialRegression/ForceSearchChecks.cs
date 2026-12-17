using Newtonsoft.Json.Linq;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;
using System.Globalization;
using System.Text.RegularExpressions;

internal static class ForceSearchChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static BridgeGraph Frame(bool split)
    {
        var g = new BridgeGraph { StressLimit = .5, BucklingLimit = .5, EffectiveLengthFactor = 1 };
        g.Nodes.AddRange(new[] {
            new BridgeNode { Id = "A", IsSupport = true, Restraints = "XYZ" },
            new BridgeNode { Id = "B", X = 2, IsSupport = true, Restraints = "XYZ" },
            new BridgeNode { Id = "C", Y = 2, IsSupport = true, Restraints = "XYZ" }
        });
        if (split) g.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 2 });
        g.Loads.Add(new BridgeLoad { Id = "L", NodeId = "A", Fx = 0, Fy = 0, Fz = -20 });
        return g;
    }
    static StockItem Stock(string id, double width, double length) =>
        new() { Id = id, Count = 5, Length = length, Width = width, Height = width };
    static GrammarRuleResult RunRule(bool split, BridgeGraph g, double z, double radius, List<StockItem> stock, bool average = true)
    {
        var p = new JObject { ["averageLoad"] = average, ["searchRadius"] = radius };
        p[split ? "to" : "corners"] = split ? new JArray("C") : new JArray("A", "B", "C");
        p[split ? "foldAt" : "targetPoint"] = new JArray(.5, .5, z);
        var r = GrammarRules.Apply(GraphWorkflow.Snapshot(g), split ? "Splitedge" : "Addnode", split ? "AB" : "", p, stock);
        if (r.Success) GraphWorkflow.ApplySuccessfulRule(g, r, r.Step.RuleId, r.Step.TargetId, p.ToString(), average);
        return r;
    }
    static double ReportedEnergy(GrammarRuleResult result)
    {
        Check(result.Success, string.Join(" ", result.Warnings));
        var report = result.Remarks.Single(line => line.StartsWith("Force first |", StringComparison.Ordinal));
        var match = Regex.Match(report, @"Total axial strain energy U=([\d.Ee+-]+) J");
        Check(match.Success, "whole-truss energy in joules missing from Report");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // Independent virtual-work sum. Join forces, actual section and the two
    // endpoint coordinates by member ID, preserving each physical pairing.
    static double CheckEnergy(GrammarRuleResult result, List<StockItem> stock, StockItem provisional = null)
    {
        Check(result.Success, string.Join(" ", result.Warnings));
        var g = result.Graph;
        var sections = g.Members.ToDictionary(m => m.Id, m => m.AssignedStockId == null
            ? provisional : stock.Single(s => s.Id == m.AssignedStockId));
        Check(TrussSolver.TrySolve(g, sections, out var f, out var why), why);
        var nodes = g.Nodes.ToDictionary(n => n.Id);
        double joules = 0;
        foreach (var m in g.Members)
        {
            var a = nodes[m.From];
            var b = nodes[m.To];
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            double length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            var section = sections[m.Id];
            double ea = (section.ElasticModulus ?? 11000000) * section.Width * section.Height;
            joules += 1000 * f[m.Id] * f[m.Id] * length / (2 * ea);
        }
        Check(Math.Abs(ReportedEnergy(result) - joules) <= 1e-8 * Math.Max(1, joules),
            $"reported energy does not agree with complete per-member calculation ({joules} J)");
        return joules;
    }

    // Two 5 m bays, two XYZ and two Z supports. Splitting M3 does not change
    // the controlling force in M13, even when local forces change considerably.
    static BridgeGraph TwoBays(List<StockItem> stock)
    {
        var g = new BridgeGraph { StressLimit = .5, BucklingLimit = .5, EffectiveLengthFactor = 1 };
        void Node(double x, double y, double z, string axes = null) =>
            g.Nodes.Add(new BridgeNode { Id = "N" + g.Nodes.Count, X = x, Y = y, Z = z,
                IsSupport = axes != null, Restraints = axes });
        Node(-5,2,0); Node(-5,0,0); Node(0,2,0,"XYZ"); Node(-10,2,0,"Z");
        Node(0,0,0,"XYZ"); Node(-10,0,0,"Z"); Node(-2.5,1,2); Node(-7.5,1,2);
        foreach (var pair in new[] { "01","20","03","41","15","46","26","60","61","75","73","17","70","67","35","12" })
        {
            var a = g.Nodes[pair[0]-'0']; var b = g.Nodes[pair[1]-'0'];
            double dx = a.X-b.X, dy = a.Y-b.Y, dz = a.Z-b.Z;
            g.Members.Add(new BridgeMember { Id="M"+g.Members.Count, From=a.Id, To=b.Id,
                Length=Math.Round(Math.Sqrt(dx*dx+dy*dy+dz*dz), 4) });
        }
        foreach (int i in new[] { 6,7,0,1 })
        {
            var n = g.Nodes[i];
            g.Loads.Add(new BridgeLoad { Id="L"+g.Loads.Count, NodeId=n.Id, X=n.X, Y=n.Y, Z=n.Z, Fx=0, Fy=0, Fz=-4 });
        }
        var assigned = new StockCutLedger(stock).PlanAdditional(g.Members.Where(m => m.Length <= 4).ToList());
        Check(assigned.Complete, "initial short members did not fit");
        assigned.ApplyTo(g.Members);
        return g;
    }

    internal static void Run(Action<string, Action> test)
    {
        test("energy matches load-displacement work in an indeterminate mixed-section truss", () => {
            var g = new BridgeGraph();
            g.Nodes.Add(new BridgeNode { Id = "A", IsSupport = true, Restraints = "XYZ" });
            g.Nodes.Add(new BridgeNode { Id = "B", X = 1, IsSupport = true, Restraints = "YZ" });
            g.Nodes.Add(new BridgeNode { Id = "C", X = 3, IsSupport = true, Restraints = "XYZ" });
            // Deliberately stale nominal lengths must not change the energy.
            g.Members.Add(new BridgeMember { Id = "AB", From = "A", To = "B", Length = 1.04 });
            g.Members.Add(new BridgeMember { Id = "BC", From = "B", To = "C", Length = 1.98 });
            g.Loads.Add(new BridgeLoad { Id = "L", NodeId = "B", Fx = -12, Fy = 0, Fz = 0 });
            var sections = new Dictionary<string, StockItem> {
                ["AB"] = new StockItem { Width = .1, Height = .1, ElasticModulus = 4000000 },
                ["BC"] = new StockItem { Width = .1, Height = .2, ElasticModulus = 8000000 }
            };
            Check(TrussSolver.TrySolveWithEnergy(g, sections, out var f, out var energy, out var error), error);
            // Nodal displacement = -12/(40000+80000) m. Half the load
            // times this displacement is 0.6 J, counting tension and compression.
            Check(Math.Abs(f["AB"] + 4) < 1e-9 && Math.Abs(f["BC"] - 8) < 1e-9 &&
                Math.Abs(energy - .6) < 1e-9, "wrong stiffness, geometric length, force sign or unit conversion");
        });
        foreach (bool split in new[] { false, true })
        {
            string rule = split ? "Splitedge" : "Addnode";
            test(rule + " honors an explicit radius around its automatic force search centre", () => {
                var p = new JObject { ["averageLoad"] = true, ["searchRadius"] = .3 };
                p[split ? "to" : "corners"] = split ? new JArray("C") : new JArray("A", "B", "C");
                var result = GrammarRules.Apply(Frame(split), rule, split ? "AB" : "", p,
                    new List<StockItem> { Stock("R", .1, 4) });
                Check(result.Success && result.Step.Note.Contains("Force first"), string.Join(" ", result.Warnings));
                var n = result.Graph.Nodes.Last();
                double dx = n.X - (split ? 1 : 2d/3), dy = n.Y - (split ? 0 : 2d/3);
                Check(Math.Sqrt(dx*dx + dy*dy + n.Z*n.Z) <= .30000001 && Math.Abs(n.Z) > 0,
                    "automatic centre or radius ignored");
            });
            test(rule + " ranks stress and buckling before savings and solves the committed Average load", () => {
                var stock = new List<StockItem> { Stock("R", .1, 4) };
                var baseline = RunRule(split, Frame(split), .1, 0, stock);
                var better = RunRule(split, Frame(split), .1, .8, stock);
                Check(CheckEnergy(better, stock) < CheckEnergy(baseline, stock), "the new position failed to reduce energy");
                Check(better.Graph.Loads.Count == 2 && better.Graph.Loads.All(l => l.Fz == -10), "load redistribution mismatch");
                Check(better.Graph.Members.Sum(m => m.Length) > baseline.Graph.Members.Sum(m => m.Length),
                    "expected a real trade-off against saving timber");
                Check(better.Graph.History.Last().Note.Contains("Force first") && better.Graph.AnalysisState == "stale",
                    "internal scoring was missing or incorrectly published as external analysis");
                var kept = RunRule(split, Frame(split), .1, .8, stock, false);
                Check(CheckEnergy(kept, stock) == 0 && kept.Graph.Loads.Count == 1 &&
                    kept.Step.Note.Contains("Peak |N|=0 kN"), "Keep original was scored with the wrong loads");
            });
            test(rule + " tries a stronger stock section even at fixed P", () => {
                var stock = new List<StockItem> { Stock("weak", .02, 2), Stock("strong", .15, 4) };
                var result = RunRule(split, Frame(split), .6, 0, stock);
                Check(result.Success && result.Graph.Members.All(m => m.AssignedStockId == "strong"),
                    "a weak best-fit piece displaced a passing section");
                Check(result.Step.Note.Contains("Within configured section limits") && result.Graph.Nodes.Last().Z == .6,
                    "fixed position or section report mismatch");
                var weak = RunRule(split, Frame(split), .6, 0, stock.Take(1).ToList());
                Check(weak.Success && weak.Step.Note.Contains("Needs improvement"), "did not mark an over-limit intermediate");
            });
            test(rule + " compares energy among passing materials even when tensile capacity is identical", () => {
                var soft = Stock("soft", .1, 2);
                soft.ElasticModulus = 4000000;
                var stiff = Stock("stiff", .1, 3.5);
                stiff.ElasticModulus = 12000000;
                // Below the anchor plane all three bars carry tension, so the
                // same area and allowable stress give identical section ratios.
                var baseline = RunRule(split, Frame(split), -.6, 0, new List<StockItem>{soft});
                var stock = new List<StockItem>{soft,stiff};
                var winner = RunRule(split, Frame(split), -.6, 0, stock);
                double energy = CheckEnergy(winner, stock);
                Check(winner.Graph.Members.All(m => m.AssignedStockId == "stiff") &&
                    Math.Abs(energy*3 - CheckEnergy(baseline, new List<StockItem>{soft})) < 1e-6,
                    "the shorter, more compliant stock won despite having three times the strain energy");
                stiff.Length = 1.8;
                stiff.Count = 1;
                var mixed = RunRule(split, Frame(split), -.6, 0, stock);
                CheckEnergy(mixed, stock);
                Check(mixed.Graph.Members.Select(m=>m.AssignedStockId).Distinct().Count() == 2,
                    "expected a mixed-section plan when stiff material is limited");
            });
            test(rule + " counts unassigned energy using common EA and rejects ambiguous EA", () => {
                var frame = Frame(split);
                frame.Nodes.Add(new BridgeNode { Id="D", X=10, IsSupport=true, Restraints="YZ" });
                frame.Nodes.Add(new BridgeNode { Id="E", X=5, IsSupport=true, Restraints="XYZ" });
                frame.Members.Add(new BridgeMember { Id="DE", From="E", To="D", Length=5 });
                frame.Loads.Add(new BridgeLoad { Id="pull", NodeId="D", X=10, Fx=9, Fy=0, Fz=0 });
                var stock = new List<StockItem>{Stock("A", .1, 4), Stock("B", .1, 3)};
                foreach (var s in stock) s.ElasticModulus = 9000000;
                var r = RunRule(split, frame, .6, 0, stock, false);
                Check(Math.Abs(CheckEnergy(r, stock, stock[0]) - 2.25) < 1e-8, "9 kN on an unassigned 5 m bar must contribute 2.25 J");
                Check(r.Graph.Members.Single(m=>m.Id=="DE").AssignedStockPieceId == null &&
                    r.Step.Note.Contains("Needs improvement"), "provisional energy claimed a physical stock assignment or full pass");
                // Keep EA but reduce the second shape's weak-axis inertia to
                // one quarter. A 9 kN compressive force meets the buckling
                // limit with the square shape and exceeds it with this one.
                stock[1].Width=.2;
                stock[1].Height=.05;
                frame.Loads.Last().Fx=-9;
                var compressed = RunRule(split, frame, .6, 0, stock, false);
                Check(Math.Abs(CheckEnergy(compressed,stock,stock[0])-2.25) < 1e-8 &&
                    compressed.Step.Note.Contains("above limits=1 [DE]"),
                    "equal axial stiffness incorrectly implied equal buckling capacity");
                stock[1].ElasticModulus *= 2;
                Check(!RunRule(split, frame, .6, 0, stock, false).Success,
                    "a whole-truss energy was invented from ambiguous unassigned EA");
            });
            test(rule + " still reuses offcuts and shares stock when both checks and energy tie", () => {
                // Only a fixed node carries a load. Every stable trial has the same zero member forces.
                var stock = new List<StockItem> { Stock("R", .1, 4.6) };
                var g = Frame(split);
                g.Nodes.Add(new BridgeNode { Id="D", Y=5, IsSupport=true, Restraints="XYZ" });
                g.Nodes.Add(new BridgeNode { Id="E", X=3.25, Y=5, IsSupport=true, Restraints="XYZ" });
                g.Members.Add(new BridgeMember { Id="DE", From="D", To="E", Length=3.25,
                    AssignedStockId="R", AssignedStockPieceId="R#1", AssignedStockStart=0 });
                var p = new JObject { ["averageLoad"]=false, ["searchRadius"]=.4 };
                p[split ? "to" : "corners"] = split ? new JArray("C") : new JArray("A","B","C");
                p[split ? "foldAt" : "targetPoint"] = new JArray(1,1,.5);
                var r = GrammarRules.Apply(g, rule, split ? "AB" : "", p, stock);
                Check(r.Success && r.Step.Note.Contains("Force first") && r.Step.Note.Contains("Peak |N|=0 kN"),
                    "expected structurally tied candidates");
                var ledger = new StockCutLedger(stock, r.Graph.Members);
                Check(ledger.Valid && ledger.Allocations.Count == 4, "overlapping or missing cuts");
                Check(ledger.Allocations.Values.Any(a => a.MemberId != "DE" && a.PieceId == "R#1" && a.Start >= 3.25),
                    "ignored the existing 1.35 m offcut");
                Check(ledger.Allocations.Values.Select(a => a.PieceId).Distinct().Count() == 2,
                    "remaining new members did not share the second piece");
            });
            test(rule + " rejects mechanisms and incomplete inputs without committing speculative cuts", () => {
                var stock = new List<StockItem> { Stock("R", .1, 4) };
                var frame = Frame(split);
                var frozen = JsonIO.Serialize(frame);
                Check(!RunRule(split, frame, 0, 0, stock).Success && JsonIO.Serialize(frame) == frozen,
                    "coplanar mechanism accepted or input changed");
                frame.Loads[0].Fz = null;
                Check(!RunRule(split, frame, .5, .2, stock).Success, "unknown load silently scored as zero");
                frame = Frame(split); frame.Nodes[0].Restraints = null;
                Check(!RunRule(split, frame, .5, .2, stock).Success, "incomplete supports silently scored");
                foreach (var n in frame.Nodes) n.Restraints = null;
                var legacy = RunRule(split, frame, .5, .2, stock);
                Check(legacy.Success && legacy.Step.Note.Contains("Stock only"), "legacy fallback not transparent");
            });
        }
        test("uncut Addnode compares equal-length stock by energy and leaves a matching offcut alone", () => {
            var g = Frame(false);
            g.Nodes[2].X = 1;
            g.Nodes[2].Y = Math.Sqrt(3);
            g.Nodes.Add(new BridgeNode { Id = "D", X = 5, IsSupport = true, Restraints = "XYZ" });
            g.Nodes.Add(new BridgeNode { Id = "E", X = 7.5, IsSupport = true, Restraints = "XYZ" });
            g.Members.Add(new BridgeMember { Id = "DE", From = "D", To = "E", Length = 2.5,
                AssignedStockId = "long", AssignedStockPieceId = "long#1", AssignedStockStart = 0 });
            var soft = Stock("a-soft", .1, 2);
            var stiff = Stock("z-stiff", .1, 2);
            var longStock = Stock("long", .1, 4.5);
            soft.ElasticModulus = 4000000;
            stiff.ElasticModulus = 12000000;
            longStock.ElasticModulus = 24000000;
            longStock.Count = 1;
            var stock = new List<StockItem> { soft, stiff, longStock };
            // Equilateral tripod with three equal, nonzero tensile forces.
            var p = new JObject { ["averageLoad"] = true, ["allowCutting"] = false, ["searchRadius"] = 0,
                ["corners"] = new JArray("A", "B", "C"), ["targetPoint"] = new JArray(1, 1/Math.Sqrt(3), -Math.Sqrt(8d/3)) };
            var result = GrammarRules.Apply(GraphWorkflow.Snapshot(g), "Addnode", "", p, stock);
            Check(result.Success, string.Join(" ", result.Warnings));
            GraphWorkflow.ApplySuccessfulRule(g, result, result.Step.RuleId, result.Step.TargetId, p.ToString(), true);
            var fresh = result.Graph.Members.Where(m => m.Id != "DE").ToList();
            Check(fresh.Count == 3 && fresh.All(m => m.AssignedStockId == stiff.Id && m.AssignedStockStart == 0 &&
                m.Length == 2) && fresh.Select(m => m.AssignedStockPieceId).Distinct().Count() == 3,
                "uncut mode lost the stiffer full-length stock, used a leftover or split a parent");
            CheckEnergy(result, stock);
        });
        test("the first M3 split retains the midpoint or improves its full 19-member energy", () => {
            var stock = new List<StockItem> { new() { Id="R", Count=24, Length=4, Width=.1, Height=.15 } };
            var g = TwoBays(stock);
            double Split(double radius)
            {
                var p = new JObject { ["averageLoad"]=false, ["to"]=new JArray("N2","N6"),
                    ["foldAt"]=new JArray(-2.5,0,0), ["searchRadius"]=radius };
                var r = GrammarRules.Apply(GraphWorkflow.Snapshot(g), "Splitedge", "M3", p, stock);
                Check(r.Success, string.Join(" ", r.Warnings));
                GraphWorkflow.ApplySuccessfulRule(g, r, r.Step.RuleId, r.Step.TargetId, p.ToString(), false);
                Check(r.Graph.Members.Count == 19 && r.Graph.Loads.Count == 4 && r.Graph.Loads.All(l => l.Fz == -4),
                    "first split changed the topology or loads unexpectedly");
                Check(new StockCutLedger(stock, r.Graph.Members).Valid, "first split introduced a stock conflict");
                Check(TrussSolver.TrySolve(r.Graph, null, out var f, out var why), why);
                string Display(double value) => value.ToString("G7", CultureInfo.InvariantCulture);
                var top = f.Values.Select(Math.Abs).OrderDescending().Take(3).Select(Display).ToArray();
                var report = r.Remarks.Single(x => x.StartsWith("Force first |", StringComparison.Ordinal));
                Check(report.Contains($"Peak |N|={top[0]} kN") &&
                    report.Contains($"Leading |N| (kN) = [{string.Join(", ", top)}]") &&
                    report.Contains($"Max tension={Display(f.Values.Max())} kN") &&
                    report.Contains($"max compression magnitude={Display(-f.Values.Min())} kN"),
                    "reported ranks or signed extrema differ from a fresh solution of the selected graph");
                Check(Math.Abs(f["M13"] + 15) < 1e-5, "expected the same governing compression");
                if (radius == 0)
                    Check(Math.Abs(f["M3.s2"] - 5) < 1e-5, "fixed midpoint disagrees with reference forces");
                return CheckEnergy(r, stock, stock.Single());
            }
            var centre = Split(0);
            // At the midpoint the two added braces are unloaded. The four
            // 5 m chords include a pair of 2.5 m halves in place of M3.
            double q = 1.5 * Math.Sqrt(5);
            double sumN2L = 2 * 4 * 2 + 4 * 25 * 5 + 5 * 225 + 4 * (4 + 1) * q * q * q;
            double expected = 1000 * sumN2L / (2 * 11000000 * .1 * .15);
            Check(Math.Abs(centre - expected) < 1e-6, $"expected {expected} J using all 19 bars, got {centre}");
            foreach (double radius in new[] { .5, 1.0 })
            {
                var selected = Split(radius);
                Check(selected <= centre + 1e-6, $"R={radius}: energy exceeded that of the tested centre");
            }
        });
        test("pass then overstress severity precede energy, passing ratios do not override energy", () => {
            ForceScore Score(double worst, int count, double excess, double energy) {
                var x = new ForceScore { Worst=worst, Excess=excess, EnergyJ=energy };
                for (int i=0;i<count;i++) x.Over.Add(i.ToString());
                return x;
            }
            var order = new[] { Score(.99,0,0,10), Score(.7,0,0,20),
                Score(1.2,1,.2,1), Score(1.2,1,.2,3), Score(1.2,2,.25,1),
                Score(1.2,2,.3,.1), Score(1.3,1,.3,.01) };
            for (int i=1;i<order.Length;i++)
                Check(order[i-1].CompareTo(order[i]) < 0 && order[i].CompareTo(order[i-1]) > 0, "bad order at " + i);
        });
        test("energy ties reach the stock comparison even if peak force and passing ratios differ", () => {
            var a = new ForceScore { Worst=.4, EnergyJ=42, RankedForces=new[]{10.0,4.0} };
            var b = new ForceScore { Worst=.9, EnergyJ=42 + 1e-10, RankedForces=new[]{20.0,3.0} };
            Check(a.CompareTo(b)==0 && b.CompareTo(a)==0, "rounded energy ties did not reach stock tie breakers");
            b.EnergyJ=41;
            Check(b.CompareTo(a)<0, "a higher peak force displaced a demonstrably lower full energy");
        });
    }
}
