using System.Collections.Generic;

namespace StockBridgeGrammar.Models
{
    /// <summary>
    /// A read-only interpretation of the current assignment plan. These states
    /// describe proposed allocation and cuts, not completed workshop operations.
    /// </summary>
    public class StockUsageSnapshot
    {
        public List<StockPieceUsage> Pieces { get; } = new List<StockPieceUsage>();
        public List<StockMemberUsage> Members { get; } = new List<StockMemberUsage>();
        public List<StockGroupUsage> Groups { get; } = new List<StockGroupUsage>();
        public List<string> Warnings { get; } = new List<string>();
    }

    public class StockPieceUsage
    {
        public string PieceId { get; set; }
        public StockItem Stock { get; set; }
        public string MemberId { get; set; }
        public List<string> ClaimedMemberIds { get; } = new List<string>();
        // Explicit, non-overlapping planned cuts measured from the raw piece's
        // left end. Several members may share one physical piece.
        public List<StockCutUsage> Cuts { get; } = new List<StockCutUsage>();
        public List<StockRemainderUsage> RemainingSegments { get; } = new List<StockRemainderUsage>();
        public double UsedLength { get; set; }
        public double RemainingLength { get; set; }
        // available | full | cut | conflict
        public string State { get; set; } = "available";
        public bool IsUnsafe { get; set; }
    }

    public class StockMemberUsage
    {
        public BridgeMember Member { get; set; }
        public StockPieceUsage Piece { get; set; }
        // matched | missing | invalid
        public string State { get; set; } = "missing";
        public string Reason { get; set; }
        public double GeometricLength { get; set; }
        public bool InferredPiece { get; set; }
        public double StartOffset { get; set; }
        public double EndOffset { get; set; }
    }

    public class StockRemainderUsage
    {
        public double StartOffset { get; set; }
        public double EndOffset { get; set; }
        public double Length => EndOffset - StartOffset;
    }

    public class StockCutUsage
    {
        public string MemberId { get; set; }
        public double StartOffset { get; set; }
        public double EndOffset { get; set; }
        public double Length => EndOffset - StartOffset;
        public bool IsUnsafe { get; set; }
    }

    public class StockGroupUsage
    {
        public StockItem Stock { get; set; }
        public int TotalCount { get; set; }
        public int AvailableCount { get; set; }
        // Includes both full-length use and planned cuts; excludes conflicts.
        public int UsedCount { get; set; }
        public int CutCount { get; set; }
        public int ConflictCount { get; set; }
        public int AllocatedMemberCount { get; set; }
        public int ReusableOffcutCount { get; set; }
        public double ReusableOffcutLength { get; set; }
    }
}
