using System;
using System.Collections.Generic;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    // Small-displacement, pin-jointed 3D truss under explicit nodal loads.
    // Translational supports have zero prescribed displacement. No guessed
    // out-of-plane restraints, artificial springs or regularized mechanisms.
    internal static class TrussSolver
    {
        private const double DefaultE = 11000000.0; // kPa, as in Section Check
        private const double PivotTolerance = 1e-12;
        private const double ResidualTolerance = 1e-8;

        internal static double AxialRigidity(StockItem section)
        {
            if (section == null || !(section.Width > 0 && section.Height > 0)) return double.NaN;
            double ea = (section.ElasticModulus ?? DefaultE) * section.Area;
            return Finite(ea) && ea > 0 ? ea : double.NaN;
        }

        internal static bool TrySolve(BridgeGraph graph, IReadOnlyDictionary<string, StockItem> sections,
            out Dictionary<string, double> forces, out string error) =>
            Solve(graph, sections, false, out forces, out _, out error);

        internal static bool TrySolveWithEnergy(BridgeGraph graph, IReadOnlyDictionary<string, StockItem> sections,
            out Dictionary<string, double> forces, out double energyJ, out string error) =>
            Solve(graph, sections, true, out forces, out energyJ, out error);

        private static bool Solve(BridgeGraph graph, IReadOnlyDictionary<string, StockItem> sections,
            bool calculateEnergy, out Dictionary<string, double> forces, out double energyJ, out string error)
        {
            forces = null;
            energyJ = double.NaN;
            error = null;
            if (graph?.Nodes == null || graph.Nodes.Count == 0 || graph.Members == null || graph.Members.Count == 0)
                return Fail("A 3-D truss requires nodes and members.", out error);
            if (graph.Loads == null || graph.Loads.Count == 0)
                return Fail("No external loads were supplied.", out error);

            var index = new Dictionary<string, int>(graph.Nodes.Count, StringComparer.Ordinal);
            var dof = new int[3 * graph.Nodes.Count];
            int free = 0;
            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                if (node == null || string.IsNullOrWhiteSpace(node.Id) || index.ContainsKey(node.Id) ||
                    !Finite(node.X) || !Finite(node.Y) || !Finite(node.Z))
                    return Fail("Nodes need unique IDs and finite coordinates.", out error);
                index.Add(node.Id, i);
                string axes = node.Restraints?.Trim().ToUpperInvariant() ?? "";
                if (node.IsSupport == true && axes.Length == 0)
                    return Fail("Missing support restraint directions at " + node.Id + ".", out error);
                if (node.IsSupport == false && axes.Length != 0)
                    return Fail("Conflicting support marker and restraint directions at " + node.Id + ".", out error);
                int mask = 0;
                foreach (char axis in axes)
                {
                    int k = axis - 'X';
                    if (k < 0 || k > 2 || (mask & (1 << k)) != 0)
                        return Fail("Invalid support restraint directions at " + node.Id + ".", out error);
                    mask |= 1 << k;
                }
                for (int k = 0; k < 3; k++) dof[3 * i + k] = (mask & (1 << k)) != 0 ? -1 : free++;
            }
            if (free == dof.Length) return Fail("No explicit support restraint directions were supplied.", out error);
            int count = graph.Members.Count;
            if (count < free)
                return Fail("Too few truss members to restrain all free translations.", out error);

            var applied = new double[free];
            foreach (var load in graph.Loads)
            {
                if (load == null || load.NodeId == null || !index.TryGetValue(load.NodeId, out int i) ||
                    !load.HasVector || !Finite(load.Fx.Value) || !Finite(load.Fy.Value) || !Finite(load.Fz.Value))
                    return Fail("Each external load needs an existing node and a complete finite vector.", out error);
                for (int k = 0; k < 3; k++)
                {
                    int row = dof[3 * i + k];
                    // A load along a locked direction is carried by its reaction.
                    if (row >= 0) applied[row] += k == 0 ? load.Fx.Value : k == 1 ? load.Fy.Value : load.Fz.Value;
                }
            }

            // If the supported equilibrium matrix is square AND full rank,
            // member forces are independent of EA. Use a common unit EA for
            // that case so intermediate, still-unassigned members can take
            // part in equilibrium. Check rank even for zero applied loads.
            bool square = count == free;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var stiffness = new double[count];
            var flexibility = calculateEnergy ? new double[count] : null;
            var rows = new int[6 * count];
            var direction = new double[6 * count];
            for (int i = 0; i < count; i++)
            {
                var m = graph.Members[i];
                if (m == null || string.IsNullOrWhiteSpace(m.Id) || !ids.Add(m.Id) ||
                    m.From == null || m.To == null || !index.TryGetValue(m.From, out int a) || !index.TryGetValue(m.To, out int b))
                    return Fail("Members need unique IDs and valid endpoint IDs.", out error);
                var p = graph.Nodes[a];
                var q = graph.Nodes[b];
                double x = q.X - p.X, y = q.Y - p.Y, z = q.Z - p.Z;
                double length = Math.Sqrt(x * x + y * y + z * z);
                if (!Finite(length) || length <= 1e-9)
                    return Fail("Invalid or zero-length truss member " + m.Id + ".", out error);
                double ea = 1;
                if (sections != null && sections.TryGetValue(m.Id, out var section) && section != null)
                {
                    double realEA = AxialRigidity(section);
                    if (!Finite(realEA))
                        return Fail("Invalid section stiffness for " + m.Id + ".", out error);
                    if (!square) ea = realEA;
                    // Geometric endpoint distance in m, actual EA in kN.
                    // The unit EA used for determinate force recovery has no role in energy.
                    if (calculateEnergy) flexibility[i] = length / realEA;
                }
                else if (calculateEnergy)
                    return Fail("Strain energy requires a known axial rigidity EA for " + m.Id + ".", out error);
                else if (!square)
                    return Fail("Indeterminate truss requires a section for every member. Missing " + m.Id + ".", out error);
                stiffness[i] = ea / length;
                if (!Finite(stiffness[i]) || stiffness[i] <= 0)
                    return Fail("Invalid axial stiffness for " + m.Id + ".", out error);
                for (int k = 0; k < 3; k++)
                {
                    int t = 6 * i + k;
                    rows[t] = dof[3 * a + k];
                    rows[t + 3] = dof[3 * b + k];
                    direction[t + 3] = (k == 0 ? x : k == 1 ? y : z) / length;
                    direction[t] = -direction[t + 3];
                }
            }

            // Lower triangle of K = sum (EA/L) b b^T. Each b has at most six
            // nonzero entries, in the free world-coordinate translations.
            if ((long)free * free > int.MaxValue / sizeof(double))
                return Fail("The reduced stiffness matrix exceeds the supported array size.", out error);
            var matrix = new double[free * free];
            for (int i = 0; i < count; i++)
            for (int j = 6 * i; j < 6 * i + 6; j++)
            {
                int r = rows[j];
                if (r < 0 || direction[j] == 0) continue;
                double factor = stiffness[i] * direction[j];
                for (int k = 6 * i; k < 6 * i + 6; k++)
                {
                    int c = rows[k];
                    if (c >= 0 && c <= r) matrix[r * free + c] += factor * direction[k];
                }
            }
            var u = (double[])applied.Clone();
            if (!FactorAndSolve(matrix, u))
                return Fail("The supported 3-D truss stiffness is singular or ill-conditioned. Check geometry and restraints.", out error);

            // Recover signed axial forces (+ tension) and independently balance
            // the free nodal DOFs using those forces, not the factored matrix.
            var result = new Dictionary<string, double>(count, StringComparer.Ordinal);
            double loadScale = 0, totalJ = 0;
            for (int i = 0; i < free; i++) loadScale = Math.Max(loadScale, Math.Abs(applied[i]));
            for (int i = 0; i < count; i++)
            {
                double extension = 0;
                for (int j = 6 * i; j < 6 * i + 6; j++)
                    if (rows[j] >= 0) extension += direction[j] * u[rows[j]];
                double force = stiffness[i] * extension;
                if (!Finite(force)) return Fail("The computed member force is non-finite.", out error);
                result.Add(graph.Members[i].Id, force);
                if (calculateEnergy)
                    totalJ += 500.0 * force * (force * flexibility[i]); // N²L/(2EA), kN·m to J
                for (int j = 6 * i; j < 6 * i + 6; j++)
                    if (rows[j] >= 0) applied[rows[j]] -= direction[j] * force;
            }
            foreach (double imbalance in applied)
                if (!Finite(imbalance) || Math.Abs(imbalance) > ResidualTolerance * Math.Max(1e-8, loadScale))
                    return Fail("Computed axial forces do not balance the applied nodal loads.", out error);
            if (calculateEnergy && !Finite(totalJ)) return Fail("Non-finite total axial strain energy.", out error);
            if (calculateEnergy) energyJ = totalJ;
            forces = result;
            return true;
        }

        // In-place Cholesky on a symmetric matrix. Tiny/negative pivots are
        // failures; a mechanism must not receive a low score via a pseudo-solve.
        private static bool FactorAndSolve(double[] k, double[] u)
        {
            int n = u.Length;
            double scale = 0;
            for (int i = 0; i < n; i++) scale = Math.Max(scale, k[i * n + i]);
            if (!Finite(scale)) return false;
            for (int i = 0; i < n; i++)
            {
                int row = i * n;
                for (int j = 0; j <= i; j++)
                {
                    int other = j * n;
                    double value = k[row + j];
                    for (int t = 0; t < j; t++) value -= k[row + t] * k[other + t];
                    if (i == j)
                    {
                        if (!(value > scale * PivotTolerance)) return false;
                        k[row + j] = Math.Sqrt(value);
                    }
                    else k[row + j] = value / k[other + j];
                }
                for (int j = 0; j < i; j++) u[i] -= k[row + j] * u[j];
                u[i] /= k[row + i];
            }
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = i + 1; j < n; j++) u[i] -= k[j * n + i] * u[j];
                u[i] /= k[i * n + i];
                if (!Finite(u[i])) return false;
            }
            return true;
        }

        private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        private static bool Fail(string message, out string error) { error = message; return false; }
    }
}
