using Newtonsoft.Json;

namespace StockBridgeGrammar.Models
{
    // One external load location. Coordinates are retained even if its node is
    // removed, so a rule can never silently discard an applied load.
    public class BridgeLoad
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("nodeId", NullValueHandling = NullValueHandling.Ignore)]
        public string NodeId { get; set; }
        [JsonProperty("x")] public double X { get; set; }
        [JsonProperty("y")] public double Y { get; set; }
        [JsonProperty("z")] public double Z { get; set; }

        // External force components in kN. Null means unknown, not zero.
        [JsonProperty("fx", NullValueHandling = NullValueHandling.Ignore)]
        public double? Fx { get; set; }
        [JsonProperty("fy", NullValueHandling = NullValueHandling.Ignore)]
        public double? Fy { get; set; }
        [JsonProperty("fz", NullValueHandling = NullValueHandling.Ignore)]
        public double? Fz { get; set; }

        [JsonIgnore]
        public bool HasVector => Fx.HasValue && Fy.HasValue && Fz.HasValue;
    }
}
