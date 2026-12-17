using Newtonsoft.Json;

namespace StockBridgeGrammar.Models
{
    // A member joins two nodes. Stock assignment and grammar rules use
    // geometry and topology without chord, diagonal, or bay classifications.
    public class BridgeMember
    {
        [JsonProperty("id")]      public string Id     { get; set; }
        [JsonProperty("from")]    public string From   { get; set; }
        [JsonProperty("to")]      public string To     { get; set; }
        [JsonProperty("length")]  public double Length { get; set; }

        // Assignment-side fields (filled by the Assigner).
        [JsonProperty("assignedStockId", NullValueHandling = NullValueHandling.Ignore)]
        public string AssignedStockId { get; set; }

        // Physical source piece (for example "S1#2"). Multiple members may
        // share it only through disjoint AssignedStockStart/Length intervals.
        // AssignedStockId remains the inventory type for older definitions.
        [JsonProperty("assignedStockPieceId", NullValueHandling = NullValueHandling.Ignore)]
        public string AssignedStockPieceId { get; set; }

        // Start of this proposed cut measured from the original physical
        // piece's first end. Explicit offsets distinguish several disjoint
        // cuts from an accidental duplicate claim. Null is a legacy single
        // member allocation, interpreted at zero until a new plan is recorded.
        [JsonProperty("assignedStockStart", NullValueHandling = NullValueHandling.Ignore)]
        public double? AssignedStockStart { get; set; }

        [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
        public string Status { get; set; }  // "ok" | "unsafe" | "unresolved"

        [JsonProperty("utilization", NullValueHandling = NullValueHandling.Ignore)]
        public double? Utilization { get; set; }

        [JsonProperty("waste", NullValueHandling = NullValueHandling.Ignore)]
        public double? Waste { get; set; }

        [JsonProperty("curveGuid", NullValueHandling = NullValueHandling.Ignore)]
        public string CurveGuid { get; set; }

        // Axial force (kN), signed: + tension / − compression.
        // Supplied directly or through VGS Force Adapter for Section Check.
        [JsonProperty("force", NullValueHandling = NullValueHandling.Ignore)]
        public double? Force { get; set; }

        [JsonProperty("checkStatus", NullValueHandling = NullValueHandling.Ignore)]
        public string CheckStatus { get; set; }

        [JsonProperty("stressRatio", NullValueHandling = NullValueHandling.Ignore)]
        public double? StressRatio { get; set; }

        [JsonProperty("bucklingRatio", NullValueHandling = NullValueHandling.Ignore)]
        public double? BucklingRatio { get; set; }

        [JsonProperty("checkRevision", NullValueHandling = NullValueHandling.Ignore)]
        public int? CheckRevision { get; set; }
    }
}
