using System.Collections.Generic;
using Newtonsoft.Json;

namespace StockBridgeGrammar.Models
{
    // The graph also carries the external loads and workflow state needed to
    // pass a design through successive grammar operations without losing context.
    public class BridgeGraph
    {
        [JsonProperty("source")]
        public string Source { get; set; } = "rhinoRecognized";

        [JsonProperty("nodes")]
        public List<BridgeNode> Nodes { get; set; } = new List<BridgeNode>();

        [JsonProperty("members")]
        public List<BridgeMember> Members { get; set; } = new List<BridgeMember>();

        [JsonProperty("loads")]
        public List<BridgeLoad> Loads { get; set; } = new List<BridgeLoad>();

        [JsonProperty("revision")]
        public int Revision { get; set; }

        // current = forces belong to this revision; stale = the structure or
        // loads changed; missing = no complete analysis has been supplied.
        [JsonProperty("analysisState")]
        public string AnalysisState { get; set; } = "missing";

        [JsonProperty("analysisRevision", NullValueHandling = NullValueHandling.Ignore)]
        public int? AnalysisRevision { get; set; }

        // Inputs from the latest Section Check, carried through rule chains.
        [JsonProperty("stressLimit", NullValueHandling = NullValueHandling.Ignore)]
        public double? StressLimit { get; set; }

        [JsonProperty("bucklingLimit", NullValueHandling = NullValueHandling.Ignore)]
        public double? BucklingLimit { get; set; }

        [JsonProperty("effectiveLengthFactor", NullValueHandling = NullValueHandling.Ignore)]
        public double? EffectiveLengthFactor { get; set; }

        [JsonProperty("defaultAllowableStress", NullValueHandling = NullValueHandling.Ignore)]
        public double? DefaultAllowableStress { get; set; }

        [JsonProperty("history")]
        public List<GrammarRuleHistoryStep> History { get; set; } = new List<GrammarRuleHistoryStep>();

        [JsonProperty("report", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Report { get; set; }

        [JsonProperty("warnings", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Warnings { get; set; }
    }
}
