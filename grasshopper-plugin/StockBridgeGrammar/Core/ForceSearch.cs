using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockBridgeGrammar.Models;
using Vec = StockBridgeGrammar.Core.SpatialStockNode.Vec;

namespace StockBridgeGrammar.Core
{
    // The same signed-force, weak-axis and effective-length convention is
    // used by the candidate search and by the independent Section Check.
    internal static class AxialCheck
    {
        internal static double Stress(double force, StockItem s, double defaultSigma)
        {
            double sigma = s.AllowableStress ?? defaultSigma;
            return s.Area > 1e-9 && Positive(sigma) ? Math.Abs(force) / s.Area / sigma : double.PositiveInfinity;
        }

        internal static double Buckling(double force, double length, StockItem s, double k)
        {
            if (force >= 0 || length < 1e-6) return -1;
            double inertia = Math.Min(s.Width * Math.Pow(s.Height, 3), s.Height * Math.Pow(s.Width, 3)) / 12;
            double modulus = s.ElasticModulus ?? 11000000;
            double critical = Math.PI * Math.PI * modulus * inertia / Math.Pow(k * length, 2);
            return Positive(modulus) && Positive(critical) && critical > 1e-9
                ? Math.Abs(force) / critical : double.PositiveInfinity;
        }

        internal static bool Positive(double value) => value > 0 && !double.IsInfinity(value);
    }

    internal sealed class ForceScore
    {
        internal double Worst, Excess, Stress, Buckling, MaxTension, MaxCompression, EnergyJ;
        // One magnitude per member, including repeated values and members
        // awaiting stock. Candidate plans for the same rule share a topology.
        internal double[] RankedForces = Array.Empty<double>();
        internal double Peak => RankedForces.Length == 0 ? 0 : RankedForces[0];
        internal int Provisional;
        internal readonly List<string> Over = new List<string>();
        internal bool NeedsImprovement => Over.Count > 0 || Provisional > 0;

        // Ignore floating point noise between statically equivalent solutions.
        private static int CompareValue(double a, double b) =>
            Math.Abs(a - b) <= 1e-8 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b))) ? 0 : a.CompareTo(b);

        internal int CompareTo(ForceScore other)
        {
            int c = (Over.Count > 0).CompareTo(other.Over.Count > 0);
            if (c != 0) return c;
            if (Over.Count > 0)
            {
                c = CompareValue(Worst, other.Worst);
                if (c == 0) c = Over.Count.CompareTo(other.Over.Count);
                if (c == 0) c = CompareValue(Excess, other.Excess);
            }
            return c != 0 ? c : CompareValue(EnergyJ, other.EnergyJ);
        }
    }

    // One evaluator per rule and anchor set. All trials have the same topology.
    // Reuse that topology, but solve afresh for each position and section plan.
    internal sealed class ForceSearch
    {
        private readonly BridgeGraph trial;
        private readonly BridgeNode node;
        private readonly BridgeMember[] additions;
        private readonly StockItem[] stock;
        private readonly StockItem provisionalSection;
        private readonly StockCutLedger ledger;
        private readonly double sl, bl, k, sigma;
        private readonly string invalid;
        internal string Failure { get; private set; }
        internal int Solved { get; private set; }
        internal int Rejected { get; private set; }
        internal static bool Enabled(BridgeGraph g) =>
            g.Nodes.Any(n => !string.IsNullOrWhiteSpace(n.Restraints));

        internal ForceSearch(BridgeGraph source, IEnumerable<BridgeMember> surviving,
            BridgeNode[] anchors, string newId, string[] newMembers, bool average, string rule,
            List<StockItem> items, StockCutLedger ledger)
        {
            this.ledger = ledger;
            sl = source.StressLimit ?? 1;
            bl = source.BucklingLimit ?? 1;
            k = source.EffectiveLengthFactor ?? 1;
            sigma = source.DefaultAllowableStress ?? 14000;
            stock = items.Where(s => s.Count > 0).ToArray();
            double referenceEA = TrussSolver.AxialRigidity(stock.FirstOrDefault());
            if (AxialCheck.Positive(referenceEA) && stock.All(s =>
                Math.Abs(TrussSolver.AxialRigidity(s) - referenceEA) <= 1e-12 * referenceEA))
                provisionalSection = stock[0];
            node = new BridgeNode { Id = newId };
            additions = anchors.Select((a, i) => new BridgeMember { Id = newMembers[i], From = a.Id, To = newId }).ToArray();
            trial = new BridgeGraph { Nodes = source.Nodes.Concat(new[] { node }).ToList(),
                Members = surviving.Concat(additions).ToList() };
            if (!new[] { sl, bl, k, sigma }.All(AxialCheck.Positive)) invalid = "Invalid section limits or effective length factor.";
            else if (source.Loads == null || source.Loads.Count == 0 || source.Loads.Any(l => l == null || !l.HasVector ||
                string.IsNullOrWhiteSpace(l.NodeId))) invalid = "Supply complete, node-attached applied loads through Recognize LP/LV.";
            else if (source.Nodes.Any(n => n.IsSupport == true && string.IsNullOrWhiteSpace(n.Restraints)))
                invalid = "Every support needs explicit translation restraints on Recognize.Fix.";
            else if (provisionalSection == null && trial.Members.Take(trial.Members.Count - additions.Length)
                .Any(m => !ledger.Allocations.ContainsKey(m.Id)))
                invalid = "Total axial strain energy unavailable: unassigned members have unknown axial rigidity EA. Assign their sections or supply stock with one common EA.";
            else
            {
                // Stage at a distinct location so merging coincident loads cannot
                // merge the new point into an existing application at the origin.
                node.X = source.Nodes.Max(n => n.X) + 1;
                var stage = new GrammarRuleResult { Graph = trial,
                    Step = new GrammarRuleHistoryStep { AddedNodeIds = new List<string> { newId } } };
                GraphWorkflow.PrepareRuleLoads(source, stage, rule, average, true);
                if (average && stage.Warnings.Any(w => w.StartsWith("Average Load could not", StringComparison.Ordinal)
                    || w.StartsWith("Average Load failed", StringComparison.Ordinal)
                    || w.StartsWith("Average Load requires", StringComparison.Ordinal)))
                    invalid = "Average unavailable. Check the applied load vectors or disable Average before force optimization.";
            }
            Failure = invalid;
        }

        internal bool Invalid => invalid != null;
        internal void Evaluate(Vec point, StockCutPlan first, Action<StockCutPlan, ForceScore> consider, bool fullLengthOnly = false)
        {
            if (invalid != null) return;
            node.X = point.X; node.Y = point.Y; node.Z = point.Z;
            foreach (var load in trial.Loads)
                if (load.NodeId == node.Id) { load.X = point.X; load.Y = point.Y; load.Z = point.Z; }
            foreach (var m in additions) m.Length = first.Allocations[m.Id].Length;
            var score = Score(first, out var forces);
            if (score != null) consider(first, score);
            if (stock.Length < 2) return;

            // A geometrically good stock fit can be a poor structural match.
            // Try a passing mix, the strongest available mix and upgrades on
            // individual critical cuts. Keep existing reservations intact.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string Key(StockCutPlan plan) => string.Join("|", plan.Allocations.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a =>
                a.Value.PieceId + ":" + a.Value.Start.ToString("R", CultureInfo.InvariantCulture)));
            seen.Add(Key(first));
            bool Fits(BridgeMember m, StockItem s) => fullLengthOnly
                ? Math.Abs(s.Length - m.Length) <= StockCutLedger.LengthTolerance
                : s.Length + StockCutLedger.LengthTolerance >= m.Length;
            bool TryMix(Func<BridgeMember, StockItem, bool> eligible)
            {
                var plan = ledger.PlanAdditional(additions, (m,s) => Fits(m,s) && eligible(m,s), 300);
                if (!plan.Complete || (fullLengthOnly && additions.Any(m => plan.Allocations[m.Id].IsOffcut))) return false;
                if (!seen.Add(Key(plan))) return true;
                var alternative = Score(plan, out _);
                if (alternative != null) consider(plan, alternative);
                return alternative != null;
            }
            if (score == null)
            {
                TryMix((m, s) => s.Area > 1e-9 && AxialCheck.Positive(s.ElasticModulus ?? 11000000)
                    && AxialCheck.Positive(s.AllowableStress ?? sigma));
                return;
            }
            double Demand(BridgeMember m, StockItem s) => Math.Max(AxialCheck.Stress(forces[m.Id], s, sigma) / sl,
                AxialCheck.Buckling(forces[m.Id], m.Length, s, k) / bl);
            var minimum = additions.ToDictionary(m => m.Id, m => stock
                .Where(s => Fits(m,s)).Min(s => Demand(m, s)));
            bool Best(BridgeMember m, StockItem s) => Demand(m, s) <= minimum[m.Id] + 1e-9;
            TryMix((m, s) => Demand(m, s) <= Math.Max(1, minimum[m.Id]) + 1e-9);
            TryMix(Best);
            foreach (var critical in additions.OrderByDescending(m => Demand(m, first.Allocations[m.Id].Stock)).Take(6))
                if (!Best(critical, first.Allocations[critical.Id].Stock))
                    TryMix((m, s) => m.Id != critical.Id || Best(m, s));

            if (stock.Select(TrussSolver.AxialRigidity).Distinct().Count() < 2) return;
            // Spend scarce high-EA pieces on the cuts with the most to gain.
            // Capacities estimated here only generate plans. Each actual plan
            // is solved again, including load redistribution in redundant trusses.
            var stiffness = additions.ToDictionary(m => m.Id, m => stock
                .Where(s => Fits(m,s) && Demand(m,s) <= Math.Max(1, minimum[m.Id]) + 1e-9)
                .Select(TrussSolver.AxialRigidity).Where(AxialCheck.Positive).Distinct().OrderByDescending(e => e).ToArray());
            var targets = new Dictionary<string, double>(StringComparer.Ordinal);
            bool StiffPlan(BridgeMember m, StockItem s) => !targets.TryGetValue(m.Id, out double ea)
                || (TrussSolver.AxialRigidity(s) >= ea && Demand(m,s) <= Math.Max(1, minimum[m.Id]) + 1e-9);
            double Gain(BridgeMember m) => stiffness[m.Id].Length == 0 ? 0 : forces[m.Id] * forces[m.Id] * m.Length *
                (1 / TrussSolver.AxialRigidity(first.Allocations[m.Id].Stock) - 1 / stiffness[m.Id][0]);
            foreach (var m in additions.OrderByDescending(Gain))
            {
                foreach (double ea in stiffness[m.Id])
                {
                    targets[m.Id] = ea;
                    if (TryMix(StiffPlan)) break;
                    targets.Remove(m.Id);
                }
            }
        }

        private ForceScore Score(StockCutPlan plan, out Dictionary<string, double> forces)
        {
            var sections = plan.Allocations.ToDictionary(a => a.Key, a => a.Value.Stock, StringComparer.Ordinal);
            foreach (var m in trial.Members)
                if (!sections.ContainsKey(m.Id)) sections.Add(m.Id, provisionalSection);
            if (!TrussSolver.TrySolveWithEnergy(trial, sections, out forces, out double energyJ, out var error))
            { Rejected++; Failure = error; return null; }
            var score = new ForceScore { RankedForces = new double[trial.Members.Count], EnergyJ = energyJ };
            int index = 0;
            foreach (var m in trial.Members)
            {
                double f = forces[m.Id];
                score.RankedForces[index++] = Math.Abs(f);
                score.MaxTension = Math.Max(score.MaxTension, f);
                score.MaxCompression = Math.Max(score.MaxCompression, -f);
                var s = sections[m.Id];
                double stress = AxialCheck.Stress(f, s, sigma);
                double buckling = AxialCheck.Buckling(f, m.Length, s, k);
                if (!plan.Allocations.ContainsKey(m.Id))
                {
                    score.Provisional++;
                    if (stock.Length > 1)
                    {
                        stress = stock.Max(item => AxialCheck.Stress(f, item, sigma));
                        buckling = stock.Max(item => AxialCheck.Buckling(f, m.Length, item, k));
                    }
                }
                double utilization = Math.Max(stress / sl, buckling / bl);
                if (double.IsNaN(utilization) || double.IsInfinity(utilization))
                { Rejected++; Failure = "Invalid section or material properties on " + m.Id; return null; }
                score.Stress = Math.Max(score.Stress, stress);
                score.Buckling = Math.Max(score.Buckling, buckling);
                score.Worst = Math.Max(score.Worst, utilization);
                if (stress > sl + 1e-6 || buckling > bl + 1e-6)
                {
                    score.Over.Add(m.Id);
                    score.Excess += utilization - 1;
                }
            }
            // Keep force magnitudes for the diagnostic report.
            Array.Sort(score.RankedForces);
            Array.Reverse(score.RankedForces);
            Solved++;
            return score;
        }

        internal string Describe(ForceScore score) => string.Format(CultureInfo.InvariantCulture,
            "Force first | {0} | 3D pin-jointed truss, {1} solved plans, {2} rejected. " +
            "Peak |N|={3:G7} kN, stress={4:G6} (SL={5:G6}), buckling={6:G6} (BL={7:G6}), " +
            "worst normalized ratio={8:G6}, above limits={9} [{10}]. k={11:G5}. " +
            "Total axial strain energy U={13:G9} J. " +
            "Leading |N| (kN) = [{14}]. Max tension={15:G7} kN, max compression magnitude={16:G7} kN. " +
            "Missing material values use sigma={12:G6} kPa and E=11000000 kPa. Recheck the final graph in VGS.",
            score.NeedsImprovement ? "Needs improvement" : "Within configured section limits",
            Solved, Rejected, score.Peak, score.Stress, sl, score.Buckling, bl, score.Worst,
            score.Over.Count, string.Join(", ", score.Over), k, sigma, score.EnergyJ,
            string.Join(", ", score.RankedForces.Take(3).Select(f => f.ToString("G7", CultureInfo.InvariantCulture))),
            score.MaxTension, score.MaxCompression) +
            (score.Provisional == 0 ? "" : $" {score.Provisional} unassigned member(s): " +
                "common stock EA used provisionally for energy and the least favorable stock section used for each ratio.");
    }
}
