using System;
using System.Collections.Generic;
using System.Linq;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    /// <summary>
    /// Interprets an existing graph allocation without running the assigner or
    /// modifying graph/stock inputs. Explicit cut offsets allow several members
    /// on one raw piece; every unclaimed interval remains reusable stock.
    /// </summary>
    public static class StockUsage
    {
        private const double LengthTolerance = 1e-6;
        // Recognizer and grammar rules round node coordinates and member lengths
        // to four decimals. Independent endpoint rounding can change their
        // distance by sqrt(3) * 0.0001, plus 0.00005 for length rounding.
        private const double GeometryRoundingTolerance = 0.00025;

        public static StockUsageSnapshot Build(BridgeGraph graph, List<StockItem> stock)
        {
            var result = new StockUsageSnapshot();
            var byPieceId = new Dictionary<string, StockPieceUsage>(StringComparer.Ordinal);
            var byStockId = new Dictionary<string, List<StockPieceUsage>>(StringComparer.Ordinal);
            var groupPieces = new List<List<StockPieceUsage>>();
            var nextIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var item in stock ?? new List<StockItem>())
            {
                StockInventory.ValidateItem(item);
                // Match Assigner's numbering, including pooled entries sharing an ID.
                string stockId = string.IsNullOrWhiteSpace(item.Id) ? "stock" : item.Id;
                if (string.IsNullOrWhiteSpace(item.Id))
                    result.Warnings.Add("An inventory entry has no ID; its physical pieces use the assigner's 'stock' prefix.");
                if (item.Width == 0 || item.Height == 0)
                    result.Warnings.Add(stockId + ": section dimensions are missing; no reliable solid section can be displayed.");
                int start = nextIndex.TryGetValue(stockId, out var previous) ? previous : 0;
                if (!byStockId.TryGetValue(stockId, out var typePieces))
                    byStockId[stockId] = typePieces = new List<StockPieceUsage>();
                else
                    result.Warnings.Add(stockId + ": repeated inventory ID; physical numbering follows the pooled input order.");

                var pieces = new List<StockPieceUsage>();
                for (int i = 0; i < item.Count; i++)
                {
                    var piece = new StockPieceUsage
                    {
                        PieceId = stockId + "#" + (start + i + 1),
                        Stock = item,
                        RemainingLength = item.Length,
                    };
                    piece.RemainingSegments.Add(new StockRemainderUsage { StartOffset = 0, EndOffset = item.Length });
                    result.Pieces.Add(piece);
                    pieces.Add(piece);
                    typePieces.Add(piece);
                    byPieceId.Add(piece.PieceId, piece);
                }
                nextIndex[stockId] = checked(start + item.Count);
                result.Groups.Add(new StockGroupUsage { Stock = item, TotalCount = item.Count });
                groupPieces.Add(pieces);
            }

            var nodes = new Dictionary<string, BridgeNode>(StringComparer.Ordinal);
            var duplicateNodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in graph?.Nodes ?? new List<BridgeNode>())
            {
                if (node == null || string.IsNullOrWhiteSpace(node.Id)) continue;
                if (nodes.ContainsKey(node.Id)) duplicateNodes.Add(node.Id);
                else nodes.Add(node.Id, node);
            }
            var members = graph?.Members ?? new List<BridgeMember>();
            if (members.Any(m => m == null))
                throw new ArgumentException("Graph contains a null member; supply a valid graph before previewing stock.");
            var duplicateMembers = new HashSet<string>(members
                .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                .GroupBy(m => m.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key),
                StringComparer.Ordinal);
            var claims = new Dictionary<StockPieceUsage, List<StockMemberUsage>>();

            foreach (var member in members)
            {
                var usage = new StockMemberUsage { Member = member };
                result.Members.Add(usage);
                usage.Reason = GeometryProblem(member, nodes, duplicateNodes, duplicateMembers, out var length);
                usage.GeometricLength = length;
                if (usage.Reason != null) usage.State = "invalid";

                if (!string.IsNullOrWhiteSpace(member.AssignedStockPieceId))
                {
                    // Reserve all explicit claims before considering any legacy IDs.
                    if (byPieceId.TryGetValue(member.AssignedStockPieceId, out var piece))
                    {
                        Claim(usage, piece, claims);
                        string expected = string.IsNullOrWhiteSpace(piece.Stock.Id) ? "stock" : piece.Stock.Id;
                        if (!string.Equals(member.AssignedStockId, expected, StringComparison.Ordinal))
                            Invalidate(usage, "The physical piece ID does not match the assigned stock ID.");
                    }
                    else Invalidate(usage, "The assigned physical piece is absent from the current inventory.");
                }
            }

            // Old graphs contain only the stock type ID. Infer the lowest unused
            // fitting physical slot, explicitly flagging this as a reconstruction.
            foreach (var usage in result.Members)
            {
                var member = usage.Member;
                if (!string.IsNullOrWhiteSpace(member.AssignedStockPieceId)) continue;
                if (string.IsNullOrWhiteSpace(member.AssignedStockId))
                {
                    if (usage.State != "invalid")
                        usage.Reason = "No matching stock has been assigned.";
                    continue;
                }
                if (!byStockId.TryGetValue(member.AssignedStockId, out var pieces))
                {
                    Invalidate(usage, "The assigned stock ID is absent from the current inventory.");
                    continue;
                }
                var free = pieces.Where(p => !claims.ContainsKey(p)).ToList();
                var inferred = free.FirstOrDefault(p => p.Stock.Length + LengthTolerance >= member.Length)
                    ?? free.FirstOrDefault();
                if (inferred == null)
                {
                    Invalidate(usage, "No unused physical piece remains for this legacy assignment.");
                    continue;
                }
                Claim(usage, inferred, claims);
                usage.InferredPiece = true;
                result.Warnings.Add(member.Id + ": inferred physical piece " + inferred.PieceId
                    + " from a legacy stock-only assignment. Run Assign Inventory to record explicit piece IDs.");
            }

            foreach (var pair in claims)
            {
                var piece = pair.Key;
                var owners = pair.Value;
                piece.MemberId = string.Join(", ", owners.Select(o => o.Member.Id));
                piece.ClaimedMemberIds.AddRange(owners.Select(o => o.Member.Id));
                foreach (var usage in owners)
                {
                    usage.StartOffset = usage.Member.AssignedStockStart ?? 0;
                    usage.EndOffset = usage.StartOffset + usage.Member.Length;
                    // Legacy claims begin at zero. One such claim can coexist
                    // with a later explicit cut; two legacy claims naturally
                    // overlap and are rejected below.
                    if (!Finite(usage.StartOffset) || !Finite(usage.EndOffset) || usage.StartOffset < -LengthTolerance)
                        Invalidate(usage, "The planned cut offset must be finite and non-negative.");
                    if (string.Equals(usage.Member.Status, "unresolved", StringComparison.OrdinalIgnoreCase))
                        Invalidate(usage, "The member is unresolved but still carries a stock assignment.");
                    if (usage.EndOffset > piece.Stock.Length + LengthTolerance)
                        Invalidate(usage, "The planned cut extends beyond the assigned stock length.");
                }
                var orderedCuts = owners.OrderBy(o => o.StartOffset).ThenBy(o => o.Member.Id, StringComparer.Ordinal).ToList();
                for (int cutIndex = 1; cutIndex < orderedCuts.Count; cutIndex++)
                    if (orderedCuts[cutIndex].StartOffset < orderedCuts[cutIndex - 1].EndOffset - LengthTolerance)
                    {
                        Invalidate(orderedCuts[cutIndex - 1], "Planned cuts overlap on the same physical piece.");
                        Invalidate(orderedCuts[cutIndex], "Planned cuts overlap on the same physical piece.");
                    }
                piece.RemainingSegments.Clear();
                if (owners.Any(o => o.State == "invalid"))
                {
                    foreach (var usage in owners.Where(o => o.State != "invalid"))
                        Invalidate(usage, "The physical piece contains an invalid or conflicting cut plan.");
                    piece.State = "conflict";
                    // A disputed allocation has no trustworthy cut or free remainder.
                    piece.UsedLength = 0;
                    piece.RemainingLength = 0;
                    continue;
                }

                double cursor = 0;
                foreach (var owner in orderedCuts)
                {
                    owner.State = "matched";
                    owner.Reason = owner.InferredPiece ? "Physical piece inferred from legacy assignment." : null;
                    owner.StartOffset = Math.Max(0, owner.StartOffset);
                    owner.EndOffset = Math.Min(piece.Stock.Length, owner.EndOffset);
                    if (owner.StartOffset > cursor + LengthTolerance)
                        piece.RemainingSegments.Add(new StockRemainderUsage { StartOffset = cursor, EndOffset = owner.StartOffset });
                    cursor = Math.Max(cursor, owner.EndOffset);
                    piece.Cuts.Add(new StockCutUsage { MemberId = owner.Member.Id,
                        StartOffset = owner.StartOffset, EndOffset = owner.EndOffset,
                        IsUnsafe = string.Equals(owner.Member.Status, "unsafe", StringComparison.OrdinalIgnoreCase) });
                }
                if (cursor < piece.Stock.Length - LengthTolerance)
                    piece.RemainingSegments.Add(new StockRemainderUsage { StartOffset = cursor, EndOffset = piece.Stock.Length });
                // Recorded material demand drives the cut plan; endpoint
                // distances only validate its geometric plausibility.
                piece.UsedLength = Math.Min(piece.Stock.Length, owners.Sum(o => o.Member.Length));
                piece.RemainingLength = Math.Max(0, piece.Stock.Length - piece.UsedLength);
                piece.State = owners.Count > 1 || piece.RemainingLength > LengthTolerance || orderedCuts[0].StartOffset > LengthTolerance ? "cut" : "full";
                if (piece.State == "full")
                {
                    piece.UsedLength = piece.Stock.Length;
                    piece.RemainingLength = 0;
                }
                piece.IsUnsafe = owners.Any(owner => string.Equals(owner.Member.Status, "unsafe", StringComparison.OrdinalIgnoreCase));
            }

            foreach (var member in result.Members.Where(m => m.State == "invalid"))
                result.Warnings.Add((member.Member.Id ?? "(unnamed member)") + ": " + member.Reason);

            for (int i = 0; i < result.Groups.Count; i++)
            {
                var group = result.Groups[i];
                var pieces = groupPieces[i];
                group.AvailableCount = pieces.Count(p => p.State == "available");
                group.CutCount = pieces.Count(p => p.State == "cut");
                group.UsedCount = pieces.Count(p => p.State == "full" || p.State == "cut");
                group.ConflictCount = pieces.Count(p => p.State == "conflict");
                group.AllocatedMemberCount = pieces.Sum(p => p.Cuts.Count);
                group.ReusableOffcutCount = pieces.Where(p => p.State == "cut").Sum(p => p.RemainingSegments.Count);
                group.ReusableOffcutLength = pieces.Where(p => p.State == "cut").Sum(p => p.RemainingLength);
            }
            return result;
        }

        private static void Claim(StockMemberUsage usage, StockPieceUsage piece,
            Dictionary<StockPieceUsage, List<StockMemberUsage>> claims)
        {
            usage.Piece = piece;
            if (!claims.TryGetValue(piece, out var owners))
                claims[piece] = owners = new List<StockMemberUsage>();
            owners.Add(usage);
        }

        private static void Invalidate(StockMemberUsage usage, string reason)
        {
            usage.State = "invalid";
            usage.Reason = string.IsNullOrEmpty(usage.Reason) ? reason : usage.Reason + " " + reason;
        }

        private static string GeometryProblem(BridgeMember member,
            Dictionary<string, BridgeNode> nodes, HashSet<string> duplicateNodes,
            HashSet<string> duplicateMembers, out double length)
        {
            length = 0;
            if (string.IsNullOrWhiteSpace(member.Id) || duplicateMembers.Contains(member.Id))
                return "The member ID is empty or duplicated.";
            if (string.IsNullOrWhiteSpace(member.From) || string.IsNullOrWhiteSpace(member.To)
                || !nodes.TryGetValue(member.From, out var a) || !nodes.TryGetValue(member.To, out var b))
                return "The member has missing endpoint nodes.";
            if (duplicateNodes.Contains(member.From) || duplicateNodes.Contains(member.To))
                return "The member refers to a duplicated node ID.";
            if (!Finite(a.X) || !Finite(a.Y) || !Finite(a.Z)
                || !Finite(b.X) || !Finite(b.Y) || !Finite(b.Z))
                return "The member endpoints contain non-finite coordinates.";
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!Finite(length) || length <= LengthTolerance)
            {
                length = 0;
                return "The member geometry is degenerate or non-finite.";
            }
            if (!Finite(member.Length) || member.Length <= 0)
                return "The stored member length must be finite and positive.";
            if (Math.Abs(member.Length - length) > GeometryRoundingTolerance + length * 1e-12)
                return "Straight stock placement cannot be verified: the stored member length differs from its endpoint distance beyond rounding tolerance. The member may be curved, merged, or stale; review its geometry and assignment.";
            return null;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
