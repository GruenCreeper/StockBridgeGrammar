using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    // Positions and lengths below are a proposed zero-kerf cutting plan.
    // A cut always comes from one continuous interval of one physical piece.
    // No operation joins shorter pieces into a longer structural member.
    public class StockCutSegment
    {
        public StockItem Stock { get; set; }
        public string StockId { get; set; }
        public string PieceId { get; set; }
        public double Start { get; set; }
        public double Length { get; set; }
        public double End => Start + Length;
        public bool IsOffcut { get; set; }
    }

    public class StockCutAllocation : StockCutSegment
    {
        public string MemberId { get; set; }
        public double SourceLength { get; set; }
        // All allocations on the same parent report the same current free
        // total. SourceLength separately records the interval before this cut.
        public double RemainingLength { get; internal set; }
        public double Waste => RemainingLength;
    }

    public class StockCutIssue
    {
        public string Kind { get; set; }
        public string MemberId { get; set; }
        public string PieceId { get; set; }
        public string Message { get; set; }
    }

    public class StockCutPlan
    {
        public Dictionary<string, StockCutAllocation> Allocations { get; } =
            new Dictionary<string, StockCutAllocation>(StringComparer.Ordinal);
        public List<string> UnresolvedIds { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public bool Complete => UnresolvedIds.Count == 0;
        public bool Repacked { get; internal set; }
        public bool SearchLimitReached { get; internal set; }
        public double TotalStockUsed => Allocations.Values.GroupBy(a => a.PieceId, StringComparer.Ordinal)
            .Sum(g => g.First().Stock.Length);

        // A partial incremental plan never clears unrelated, unassigned
        // existing members: only the IDs explicitly listed as unresolved are
        // cleared. Existing reservations in Allocations get explicit offsets.
        public void ApplyTo(IEnumerable<BridgeMember> members)
        {
            var remaining = Allocations.Values.GroupBy(a => a.PieceId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => Math.Max(0, g.First().Stock.Length - g.Sum(a => a.Length)), StringComparer.Ordinal);
            var unresolved = new HashSet<string>(UnresolvedIds, StringComparer.Ordinal);
            foreach (var member in members ?? Enumerable.Empty<BridgeMember>())
            {
                if (member == null) continue;
                if (Allocations.TryGetValue(member.Id ?? "", out var allocation))
                {
                    member.AssignedStockId = allocation.StockId;
                    member.AssignedStockPieceId = allocation.PieceId;
                    member.AssignedStockStart = allocation.Start;
                    member.Waste = remaining[allocation.PieceId];
                }
                else if (unresolved.Contains(member.Id ?? ""))
                {
                    member.AssignedStockId = null;
                    member.AssignedStockPieceId = null;
                    member.AssignedStockStart = null;
                    member.Waste = null;
                }
            }
        }
    }

    public sealed class StockCutLedger
    {
        public const double LengthTolerance = 1e-8;
        private sealed class Range
        {
            public StockItem Stock;
            public string StockId;
            public int First;
            public int Count;
            public int Materialized;
        }
        private sealed class Piece
        {
            public StockItem Stock;
            public string StockId;
            public string Id;
            public readonly List<StockCutAllocation> Cuts = new List<StockCutAllocation>();
        }
        private readonly List<Range> ranges = new List<Range>();
        private readonly Dictionary<string, Piece> pieces = new Dictionary<string, Piece>(StringComparer.Ordinal);
        private readonly Dictionary<string, StockCutAllocation> allocations =
            new Dictionary<string, StockCutAllocation>(StringComparer.Ordinal);
        private readonly HashSet<string> legacyStarts = new HashSet<string>(StringComparer.Ordinal);
        public List<StockCutIssue> Issues { get; } = new List<StockCutIssue>();
        public List<string> Errors => Issues.Select(i => i.Message).ToList();
        public bool Valid => Issues.Count == 0;
        public bool CanRepackMissingPieces => Issues.Count > 0 && Issues.All(i => i.Kind == "missingPiece");
        public IReadOnlyDictionary<string, StockCutAllocation> Allocations => allocations;

        public StockCutLedger(List<StockItem> stock, IEnumerable<BridgeMember> existingMembers = null, int capacityHint = 64)
        {
            var next = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in stock ?? new List<StockItem>())
            {
                StockInventory.ValidateItem(item);
                string id = string.IsNullOrWhiteSpace(item.Id) ? "stock" : item.Id;
                int start = next.TryGetValue(id, out var previous) ? previous : 0;
                ranges.Add(new Range { Stock = item, StockId = id, First = checked(start + 1), Count = item.Count });
                next[id] = checked(start + item.Count);
            }
            var existing = (existingMembers ?? Enumerable.Empty<BridgeMember>()).Where(m => m != null).ToList();
            EnsureCapacity(Math.Max(1, existing.Count + Math.Max(0, capacityHint)));
            foreach (var member in existing.Where(m => !string.IsNullOrWhiteSpace(m.AssignedStockPieceId)))
                TryReserve(member, out _);
            // Old stock-type-only records are reconstructed on separate fresh
            // pieces; they never silently claim someone else's recorded cut.
            foreach (var member in existing.Where(m => string.IsNullOrWhiteSpace(m.AssignedStockPieceId) &&
                !string.IsNullOrWhiteSpace(m.AssignedStockId)))
            {
                var segment = FreeSegments.Where(s => !s.IsOffcut && s.StockId == member.AssignedStockId &&
                    s.Length + LengthTolerance >= member.Length).OrderBy(s => s.Length).ThenBy(s => s.PieceId, StringComparer.Ordinal).FirstOrDefault();
                if (segment == null)
                    Issue("missingPiece", member, "No current physical piece can reserve the stock-type-only assignment on member " + member.Id + ".");
                else Place(NewAllocation(member.Id, member.Length, segment));
            }
        }

        private StockCutLedger() { }

        // Each new member can consume at most one additional parent piece.
        // Materialize only a sufficient prefix plus explicitly recorded IDs,
        // so a stock count of a million does not create a million objects.
        public void EnsureCapacity(int potentialCuts)
        {
            foreach (var range in ranges)
            {
                int count = Math.Min(range.Count, Math.Max(1, potentialCuts));
                while (range.Materialized < count)
                {
                    int index = range.First + range.Materialized++;
                    Materialize(range, index);
                }
            }
        }

        private Piece Materialize(Range range, int index)
        {
            string id = range.StockId + "#" + index;
            if (!pieces.TryGetValue(id, out var piece))
                pieces[id] = piece = new Piece { Stock = range.Stock, StockId = range.StockId, Id = id };
            return piece;
        }

        private Piece FindPiece(string id)
        {
            if (id == null) return null;
            if (pieces.TryGetValue(id, out var known)) return known;
            int hash = id.LastIndexOf('#');
            if (hash <= 0 || !int.TryParse(id.Substring(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return null;
            string stockId = id.Substring(0, hash);
            if (id != stockId + "#" + index.ToString(CultureInfo.InvariantCulture)) return null;
            var range = ranges.FirstOrDefault(r => r.StockId == stockId && index >= r.First && (long)index < (long)r.First + r.Count);
            return range == null ? null : Materialize(range, index);
        }

        public StockItem FindStock(string pieceId) => FindPiece(pieceId)?.Stock;

        public bool TryReserve(BridgeMember member, out string error)
        {
            error = null;
            if (member == null || string.IsNullOrWhiteSpace(member.Id) || !Finite(member.Length) || member.Length <= 0)
            {
                error = "A recorded cut requires a member ID and a finite positive length.";
                Issue("invalidLength", member, error); return false;
            }
            var piece = FindPiece(member.AssignedStockPieceId);
            if (piece == null)
            {
                error = "Recorded piece " + member.AssignedStockPieceId + " on member " + member.Id + " is absent from the current inventory.";
                Issue("missingPiece", member, error); return false;
            }
            if (!string.IsNullOrWhiteSpace(member.AssignedStockId) && member.AssignedStockId != piece.StockId)
            {
                error = "Member " + member.Id + " has inconsistent stock type and physical piece IDs.";
                Issue("stockMismatch", member, error); return false;
            }
            double start = member.AssignedStockStart ?? 0;
            if (!Finite(start) || start < 0 || start + member.Length > piece.Stock.Length + LengthTolerance)
            {
                error = "Recorded cut on member " + member.Id + " lies outside piece " + piece.Id + ".";
                Issue("invalidStart", member, error); return false;
            }
            if (allocations.ContainsKey(member.Id))
            {
                error = "Member " + member.Id + " occurs more than once in the cut ledger.";
                Issue("overlap", member, error); return false;
            }
            var overlap = piece.Cuts.FirstOrDefault(c => start < c.End - LengthTolerance && start + member.Length > c.Start + LengthTolerance);
            if (overlap != null)
            {
                bool bothLegacy = !member.AssignedStockStart.HasValue && legacyStarts.Contains(overlap.MemberId);
                error = (bothLegacy ? "Duplicate legacy claims" : "Overlapping cuts") + " on physical piece " + piece.Id +
                    ": members " + overlap.MemberId + " and " + member.Id + ".";
                Issue(bothLegacy ? "legacyDuplicate" : "overlap", member, error); return false;
            }
            Place(new StockCutAllocation { MemberId = member.Id, Stock = piece.Stock, StockId = piece.StockId,
                PieceId = piece.Id, Start = start, Length = member.Length, SourceLength = piece.Stock.Length,
                IsOffcut = start > LengthTolerance });
            if (!member.AssignedStockStart.HasValue) legacyStarts.Add(member.Id);
            return true;
        }

        private void Issue(string kind, BridgeMember member, string message) => Issues.Add(new StockCutIssue {
            Kind = kind, MemberId = member?.Id, PieceId = member?.AssignedStockPieceId, Message = message });

        public List<StockCutSegment> FreeSegments
        {
            get
            {
                var result = new List<StockCutSegment>();
                foreach (var piece in pieces.Values.OrderBy(p => p.Id, StringComparer.Ordinal))
                {
                    double cursor = 0;
                    foreach (var cut in piece.Cuts.OrderBy(c => c.Start).ThenBy(c => c.MemberId, StringComparer.Ordinal))
                    {
                        if (cut.Start - cursor > LengthTolerance)
                            result.Add(Segment(piece, cursor, cut.Start - cursor));
                        cursor = Math.Max(cursor, cut.End);
                    }
                    if (piece.Stock.Length - cursor > LengthTolerance)
                        result.Add(Segment(piece, cursor, piece.Stock.Length - cursor));
                }
                return result;
            }
        }

        private static StockCutSegment Segment(Piece piece, double start, double length) => new StockCutSegment {
            Stock = piece.Stock, StockId = piece.StockId, PieceId = piece.Id, Start = start, Length = length,
            IsOffcut = piece.Cuts.Count > 0 };

        public bool TryAllocate(string memberId, double length, Func<StockItem, bool> eligible, out StockCutAllocation allocation)
        {
            allocation = null;
            if (!Valid) return false;
            ValidateRequest(memberId, length);
            EnsureCapacity(allocations.Count + 1);
            var candidate = Candidates(length, eligible).FirstOrDefault();
            if (candidate == null) return false;
            allocation = NewAllocation(memberId, length, candidate);
            Place(allocation); return true;
        }

        private void ValidateRequest(string memberId, double length)
        {
            if (string.IsNullOrWhiteSpace(memberId) || !Finite(length) || length <= 0)
                throw new ArgumentException("A cut requires a member ID and a finite positive length.");
            if (allocations.ContainsKey(memberId)) throw new ArgumentException("Member " + memberId + " already has a cut reservation.");
        }

        private IEnumerable<StockCutSegment> Candidates(double length, Func<StockItem, bool> eligible) => FreeSegments
            .Where(s => s.Length + LengthTolerance >= length && (eligible == null || eligible(s.Stock)))
            .OrderBy(s => s.IsOffcut ? 0 : 1).ThenBy(s => s.Length - length)
            .ThenBy(s => s.Stock.Length).ThenBy(s => s.PieceId, StringComparer.Ordinal).ThenBy(s => s.Start);

        private static StockCutAllocation NewAllocation(string memberId, double length, StockCutSegment segment) =>
            new StockCutAllocation { MemberId = memberId, Stock = segment.Stock, StockId = segment.StockId,
                PieceId = segment.PieceId, Start = segment.Start, Length = length, SourceLength = segment.Length,
                IsOffcut = segment.IsOffcut };

        private void Place(StockCutAllocation allocation)
        {
            var piece = pieces[allocation.PieceId];
            piece.Cuts.Add(allocation);
            allocations.Add(allocation.MemberId, allocation);
            RefreshRemaining(piece);
        }

        private static void RefreshRemaining(Piece piece)
        {
            double remaining = Math.Max(0, piece.Stock.Length - piece.Cuts.Sum(c => c.Length));
            foreach (var cut in piece.Cuts) cut.RemainingLength = remaining;
        }

        public bool Release(string memberId)
        {
            if (!allocations.TryGetValue(memberId, out var allocation)) return false;
            allocations.Remove(memberId);
            var piece = pieces[allocation.PieceId];
            piece.Cuts.RemoveAll(a => a.MemberId == memberId);
            RefreshRemaining(piece);
            legacyStarts.Remove(memberId);
            return true;
        }

        public StockCutLedger Clone()
        {
            var copy = new StockCutLedger();
            foreach (var range in ranges) copy.ranges.Add(new Range { Stock = range.Stock, StockId = range.StockId,
                First = range.First, Count = range.Count, Materialized = range.Materialized });
            foreach (var piece in pieces.Values) copy.pieces[piece.Id] = new Piece { Stock = piece.Stock, StockId = piece.StockId, Id = piece.Id };
            foreach (var allocation in allocations.Values) copy.Place(Copy(allocation));
            foreach (string id in legacyStarts) copy.legacyStarts.Add(id);
            copy.Issues.AddRange(Issues.Select(i => new StockCutIssue { Kind = i.Kind, MemberId = i.MemberId, PieceId = i.PieceId, Message = i.Message }));
            return copy;
        }

        private static StockCutAllocation Copy(StockCutAllocation a) => new StockCutAllocation { MemberId = a.MemberId,
            Stock = a.Stock, StockId = a.StockId, PieceId = a.PieceId, Start = a.Start, Length = a.Length,
            SourceLength = a.SourceLength, RemainingLength = a.RemainingLength, IsOffcut = a.IsOffcut };

        public StockCutPlan PlanAdditional(IList<BridgeMember> requests,
            Func<BridgeMember, StockItem, bool> eligible = null, int searchBudget = 30000) =>
            Clone().TryAllocateMany(requests, eligible, searchBudget);

        // Greedy best-fit is followed by bounded exact search only when the
        // first plan cannot fit every requested member. Failed searches leave
        // this ledger untouched; their partial result remains reviewable.
        public StockCutPlan TryAllocateMany(IList<BridgeMember> requests,
            Func<BridgeMember, StockItem, bool> eligible = null, int searchBudget = 30000)
        {
            requests = requests ?? new List<BridgeMember>();
            if (requests.Any(m => m == null) || requests.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != requests.Count)
                throw new ArgumentException("Cut requests require unique member IDs and non-null members.");
            foreach (var member in requests) ValidateRequest(member.Id, member.Length);
            if (!Valid)
            {
                var invalid = ToPlan(requests);
                invalid.Warnings.AddRange(Errors); return invalid;
            }
            EnsureCapacity(allocations.Count + requests.Count);
            var ordered = requests.OrderByDescending(m => m.Length).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
            var greedy = Clone();
            foreach (var member in ordered)
                greedy.TryAllocate(member.Id, member.Length, eligible == null ? (Func<StockItem, bool>)null : s => eligible(member, s), out _);
            var result = greedy.ToPlan(requests);
            if (!result.Complete && searchBudget > 0 && ordered.Count <= 32)
            {
                var search = Clone();
                int visits = 0;
                bool exhausted = false;
                if (Search(search, ordered, 0, eligible, Math.Max(1, searchBudget), ref visits, ref exhausted))
                { greedy = search; result = search.ToPlan(requests); }
                result.SearchLimitReached = exhausted;
            }
            else if (!result.Complete && (ordered.Count > 32 || searchBudget <= 0)) result.SearchLimitReached = true;
            if (result.Complete) ReplaceWith(greedy);
            else if (result.SearchLimitReached)
                result.Warnings.Add("Cut-plan search reached its limit; unmatched members are not proof that every possible cutting arrangement is infeasible.");
            return result;
        }

        private static bool Search(StockCutLedger ledger, List<BridgeMember> members, int index,
            Func<BridgeMember, StockItem, bool> eligible, int budget, ref int visits, ref bool exhausted)
        {
            if (index == members.Count) return true;
            if (++visits > budget) { exhausted = true; return false; }
            var member = members[index];
            var candidates = ledger.Candidates(member.Length, eligible == null ? (Func<StockItem, bool>)null : s => eligible(member, s)).ToList();
            var equivalent = new HashSet<string>(StringComparer.Ordinal);
            foreach (var segment in candidates)
            {
                // Equal free spans of the same stock entry are interchangeable
                // for length packing. Keep distinct material/section entries.
                string key = segment.StockId + "|" + segment.Stock.Length.ToString("R", CultureInfo.InvariantCulture) + "|" +
                    segment.Stock.Width.ToString("R", CultureInfo.InvariantCulture) + "|" + segment.Stock.Height.ToString("R", CultureInfo.InvariantCulture) + "|" +
                    segment.Stock.Material + "|" + segment.Stock.AllowableStress + "|" + segment.Stock.ElasticModulus + "|" +
                    segment.Length.ToString("R", CultureInfo.InvariantCulture) + "|" + segment.IsOffcut;
                if (eligible != null)
                    key += "|" + string.Concat(members.Skip(index + 1).Select(next => eligible(next, segment.Stock) ? "1" : "0"));
                if (!equivalent.Add(key)) continue;
                ledger.Place(NewAllocation(member.Id, member.Length, segment));
                if (Search(ledger, members, index + 1, eligible, budget, ref visits, ref exhausted)) return true;
                ledger.Release(member.Id);
                if (exhausted) return false;
            }
            return false;
        }

        private StockCutPlan ToPlan(IEnumerable<BridgeMember> requested)
        {
            var plan = new StockCutPlan();
            foreach (var pair in allocations) plan.Allocations.Add(pair.Key, Copy(pair.Value));
            plan.UnresolvedIds.AddRange(requested.Where(m => !allocations.ContainsKey(m.Id)).Select(m => m.Id));
            return plan;
        }

        private void ReplaceWith(StockCutLedger other)
        {
            pieces.Clear(); allocations.Clear(); legacyStarts.Clear();
            foreach (var piece in other.pieces.Values) pieces[piece.Id] = new Piece { Stock = piece.Stock, StockId = piece.StockId, Id = piece.Id };
            foreach (var allocation in other.allocations.Values) Place(Copy(allocation));
            foreach (string id in other.legacyStarts) legacyStarts.Add(id);
            for (int i = 0; i < ranges.Count; i++) ranges[i].Materialized = other.ranges[i].Materialized;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public static class StockCutPlanner
    {
        public static StockCutPlan Plan(IList<BridgeMember> members, List<StockItem> stock,
            Func<BridgeMember, StockItem, bool> eligible = null, bool preserveExisting = false, int searchBudget = 30000)
        {
            members = members ?? new List<BridgeMember>();
            if (members.Any(m => m == null || string.IsNullOrWhiteSpace(m.Id)) ||
                members.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != members.Count)
                throw new ArgumentException("A cut plan requires non-null members with unique IDs.");
            StockCutPlan preserved = null;
            if (preserveExisting)
            {
                var ledger = new StockCutLedger(stock, members, members.Count);
                if (ledger.Valid)
                {
                    foreach (var member in members)
                        if (ledger.Allocations.TryGetValue(member.Id, out var allocation) && eligible != null && !eligible(member, allocation.Stock))
                            ledger.Release(member.Id);
                    var pending = members.Where(m => !ledger.Allocations.ContainsKey(m.Id)).ToList();
                    preserved = ledger.TryAllocateMany(pending, eligible, searchBudget);
                    if (preserved.Complete) return preserved;
                }
                else if (!ledger.CanRepackMissingPieces)
                {
                    // An overlapping or contradictory recorded plan is not a
                    // reusable offcut. Keep it visible for review rather than
                    // silently treating its claims as separate pieces.
                    var invalid = new StockCutPlan();
                    invalid.UnresolvedIds.AddRange(members.Select(m => m.Id));
                    invalid.Warnings.AddRange(ledger.Errors);
                    return invalid;
                }
            }
            var freshLedger = new StockCutLedger(stock, null, members.Count);
            var fresh = freshLedger.TryAllocateMany(members, eligible, searchBudget);
            fresh.Repacked = preserveExisting;
            if (preserveExisting)
                fresh.Warnings.Add("Rebuilt the proposed cutting plan against the current inventory; physical piece IDs and cut offsets may change. No geometry or loads were changed.");
            if (preserved != null && (preserved.Allocations.Count > fresh.Allocations.Count ||
                (preserved.Allocations.Count == fresh.Allocations.Count && !fresh.Complete))) return preserved;
            return fresh;
        }
    }
}
