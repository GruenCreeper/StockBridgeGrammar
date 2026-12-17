using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vec = StockBridgeGrammar.Core.SpatialStockNode.Vec;

namespace StockBridgeGrammar.Core
{
    // Compare complete cut plans on the same set of surviving members. The
    // centre is always a candidate. No trial changes the shared reservation ledger.
    internal sealed class StockPositionSearch
    {
        private readonly Vec centre;
        private readonly double radius;
        private readonly StockCutLedger ledger;
        private readonly Func<Vec, StockCutPlan> evaluate;
        private readonly HashSet<(double, double, double)> visited = new HashSet<(double, double, double)>();
        private int parents, reused;
        private double freshLength;
        private int? centreParents;
        private readonly ForceSearch mechanics;
        private ForceScore structural;
        internal string ForceReport => structural == null ? null : mechanics.Describe(structural);
        internal Vec Position { get; private set; }
        internal StockCutPlan Plan { get; private set; }
        internal double Distance { get; private set; }

        internal StockPositionSearch(Vec centre, double radius, StockCutLedger ledger, Func<Vec, StockCutPlan> evaluate,
            ForceSearch mechanics = null)
        {
            this.centre = centre;
            this.radius = radius;
            this.ledger = ledger;
            this.evaluate = evaluate;
            this.mechanics = mechanics;
        }

        internal void Consider(Vec position)
        {
            if (!position.IsFinite) return;
            double offset = (position - centre).Length;
            if (double.IsInfinity(offset) || offset > radius + (radius == 0 ? 0 : 1e-9) ||
                !visited.Add((position.X, position.Y, position.Z))) return;
            var plan = evaluate(position);
            if (plan == null || !plan.Complete) return;
            if (mechanics == null) Rank(position, offset, plan, null);
            else mechanics.Evaluate(position, plan, (cuts, score) => Rank(position, offset, cuts, score));
        }

        private void Rank(Vec position, double offset, StockCutPlan plan, ForceScore score)
        {

            // A second cut on a newly opened bar is not an existing offcut.
            // After a repack, use the parents that actually hold surviving cuts.
            var occupied = new HashSet<string>(StringComparer.Ordinal);
            var prior = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cut in plan.Allocations.Values)
            {
                occupied.Add(cut.PieceId);
                if (ledger.Allocations.ContainsKey(cut.MemberId)) prior.Add(cut.PieceId);
            }
            int reuse = 0;
            double fresh = 0;
            foreach (var cut in plan.Allocations.Values)
            {
                if (ledger.Allocations.ContainsKey(cut.MemberId)) continue;
                if (prior.Contains(cut.PieceId)) reuse++;
                else fresh += cut.Length;
            }
            if (Plan != null && Compare(score, occupied.Count, reuse, fresh, offset) >= 0) return;
            if (offset == 0) centreParents = occupied.Count;
            structural = score;
            Position = position;
            Distance = offset;
            Plan = plan;
            parents = occupied.Count;
            reused = reuse;
            freshLength = fresh;
        }

        private int Compare(ForceScore score, int count, int reuse, double fresh, double offset)
        {
            int c = score?.CompareTo(structural) ?? 0;
            if (c == 0) c = count.CompareTo(parents);
            if (c == 0) c = reused.CompareTo(reuse);
            // Cutting unnecessarily long rods just to reduce reported waste
            // would destroy useful free length. Preserve it for the next rule.
            if (c == 0 && Math.Abs(fresh - freshLength) > StockCutLedger.LengthTolerance)
                c = fresh.CompareTo(freshLength);
            return c != 0 ? c : offset.CompareTo(Distance);
        }

        internal int CompareTo(StockPositionSearch other) =>
            other.Compare(structural, parents, reused, freshLength, Distance);

        internal void Run(Vec[] anchors, double longestStock)
        {
            Consider(centre);
            if (radius == 0) return;
            // Every feasible point must reach every anchor. Even a very large
            // user radius should sample at the scale of the actual inventory.
            double extent = Math.Min(radius, longestStock + anchors.Min(a => (a - centre).Length));
            var spans = ledger.FreeSegments.Select(s => s.Length).Distinct().OrderBy(x => x).ToArray();
            foreach (var anchor in anchors)
            {
                var delta = centre - anchor;
                double d = delta.Length;
                if (d <= 1e-12) continue;
                // Sample stock/offcut reach boundaries exactly, including
                // narrow tangencies that a fixed lattice can step over.
                foreach (var length in spans.Where(x => Math.Abs(x - d) <= radius + 1e-9)
                    .OrderBy(x => Math.Abs(x - d)).Take(8))
                    Consider(anchor + delta * (length / d));
                Consider(centre - delta * (extent / d));
            }
            Sample(centre, extent);
            Sample(centre, extent * .5);
            Refine(extent);
        }

        internal void Refine(double extent)
        {
            if (Plan == null || extent <= 0) return;
            for (int i = 0; i < 5; i++)
            {
                extent *= .5;
                Sample(Position, extent * .5);
            }
        }

        private void Sample(Vec origin, double step)
        {
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            for (int k = -1; k <= 1; k++)
            {
                if (i == 0 && j == 0 && k == 0) continue;
                var direction = new Vec(i, j, k);
                var point = origin + direction * (step / direction.Length);
                var delta = point - centre;
                double d = delta.Length;
                Consider(d > radius ? centre + delta * (radius / d) : point);
            }
        }

        internal string Summary => string.Format(CultureInfo.InvariantCulture,
            "Stock search: Radius={0:G6}m, offset from P={1:G6}m, {2} positions tested. " +
            "Occupied pieces (P -> selected): {3} -> {4}. New cuts using existing offcuts: {5}. " +
            "Cut length from fresh pieces: {6:G6}m.",
            radius, Distance, visited.Count, centreParents?.ToString(CultureInfo.InvariantCulture) ?? "infeasible",
            parents, reused, freshLength);
    }
}
