using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

int passed = 0;
void Check(string name, Action run)
{
    run();
    Console.WriteLine("PASS " + name);
    passed++;
}
void Require(bool ok) { if (!ok) throw new Exception("Assertion failed"); }
void Reject(Action run)
{
    bool rejected = false;
    try { run(); } catch (Exception) { rejected = true; }
    Require(rejected);
}
const string one = "{\"id\":\"S1\",\"length\":2,\"width\":0.08,\"height\":0.12,\"count\":4}";
List<StockItem> Fields(List<double> lengths, List<string> ids = null,
    List<double> widths = null, List<int> counts = null) =>
    StockInventory.FromFields(ids ?? new(), new(), lengths, widths ?? new(),
        new() { 0.12 }, new() { "timber" }, counts ?? new() { 4 });

Check("Merge of three default SBItem JSON outputs preserves all pieces", () => {
    var items = StockInventory.FromJson(new[] { one, one, one });
    var warnings = StockInventory.Normalize(items);
    Require(items.Count == 3 && items.Sum(x => x.Count) == 12);
    Require(items.Select(x => x.Id).SequenceEqual(new[] { "S1", "S1_2", "S1_3" }));
    Require(warnings.Count == 2);
});
Check("Individual item accepted by downstream parser", () => Require(JsonIO.DeserializeStock(one).Count == 1));
Check("Arrays, nested arrays, wrappers and individual items combine", () => {
    var items = StockInventory.FromJson(new[] { one, "[" + one + "]", "{\"items\":[[" + one + "]]}" });
    Require(items.Count == 3);
});
Check("Empty JSON entries do not discard valid items", () =>
    Require(StockInventory.FromJson(new[] { "", " ", one }).Count == 1));
Check("Bad JSON fails whole merge instead of emitting partial inventory", () =>
    Reject(() => StockInventory.FromJson(new[] { one, "SBItem description" })));
Check("Unknown object is not silently interpreted as empty inventory", () => Reject(() => JsonIO.DeserializeStock("{}")));
Check("Null array entry rejected", () => Reject(() => JsonIO.DeserializeStock("[null]")));
Check("Non-array wrapper rejected", () => Reject(() => JsonIO.DeserializeStock("{\"items\":null}")));
Check("Empty array remains supported", () => Require(JsonIO.DeserializeStock("[]").Count == 0));
Check("Single width, height, material and count broadcast to every length", () => {
    var items = Fields(new() { 1, 2, 3 }, widths: new() { 0.1 });
    StockInventory.Normalize(items);
    Require(items.Count == 3 && items.All(x => x.Width == 0.1 && x.Height == 0.12 && x.Count == 4 && x.Material == "timber"));
    Require(items.Select(x => x.Id).SequenceEqual(new[] { "S1", "S2", "S3" }));
});
Check("Single length broadcasts across explicit IDs", () => {
    var items = Fields(new() { 2 }, new() { "A", "B", "C" });
    Require(items.Count == 3 && items.All(x => x.Length == 2));
});
Check("Partial field lists rejected instead of filling with zero", () =>
    Reject(() => Fields(new() { 1, 2, 3 }, widths: new() { 0.1, 0.2 })));
Check("Missing lengths rejected", () => Reject(() => Fields(new(), new() { "A" })));
Check("Absent optional dimensions use SBItem defaults", () => {
    var items = Fields(new() { 2 }); Require(items[0].Width == 0.08 && items[0].Height == 0.12);
});
Check("Generated IDs avoid collisions with later explicit IDs", () => {
    var items = Fields(new() { 2, 2, 2, 2 }, new() { "S1", "S1", "S1_2", "" });
    StockInventory.Normalize(items);
    Require(items.Select(x => x.Id).SequenceEqual(new[] { "S1", "S1_3", "S1_2", "S2" }));
});
Check("Same ID with different dimensions preserves separate inventory entries", () => {
    var items = Fields(new() { 1, 3 }, new() { "S1", "S1" });
    StockInventory.Normalize(items);
    Require(items[0].Length == 1 && items[1].Length == 3 && items[0].Id != items[1].Id);
});
Check("Zero/negative/nonfinite length rejected", () => {
    foreach (double length in new[] { 0.0, -1, double.NaN, double.PositiveInfinity })
        Reject(() => StockInventory.Normalize(Fields(new() { length })));
});
Check("Negative count rejected, zero count retained with warning", () => {
    Reject(() => StockInventory.Normalize(Fields(new() { 2 }, counts: new() { -1 })));
    Require(StockInventory.Normalize(Fields(new() { 2 }, counts: new() { 0 })).Any(x => x.Contains("count is 0")));
});
Check("Negative or nonfinite section dimensions rejected", () => {
    foreach (double width in new[] { -1.0, double.NaN, double.PositiveInfinity })
        Reject(() => StockInventory.Normalize(Fields(new() { 2 }, widths: new() { width })));
});
Check("Material strength data survive merge and serialization", () => {
    var items = StockInventory.FromJson(new[] { "{\"id\":\"A\",\"length\":2,\"allowableStress\":14000,\"elasticModulus\":11000000}" });
    StockInventory.Normalize(items);
    var again = JsonIO.DeserializeStock(JsonIO.Serialize(items));
    Require(again[0].AllowableStress == 14000 && again[0].ElasticModulus == 11000000);
});
Check("Merged stock is usable by real assignment with distinct piece IDs", () => {
    var items = StockInventory.FromJson(new[] { one, one });
    StockInventory.Normalize(items);
    var graph = new BridgeGraph();
    for (int i = 0; i < 9; i++) graph.Nodes.Add(new BridgeNode { Id = "N" + i, X = i * 2 });
    for (int i = 0; i < 8; i++) graph.Members.Add(new BridgeMember {
        Id = "M" + i, From = "N" + i, To = "N" + (i + 1), Length = 2
    });
    var result = Assigner.Assign(graph, JsonIO.DeserializeStock(JsonIO.Serialize(items)));
    Require(result.assignment.UnresolvedIds.Count == 0);
    Require(result.assignment.Assignments.Select(x => x.AssignedStockPieceId).Distinct().Count() == 8);
});
BridgeGraph Demand(params double[] lengths)
{
    var graph = new BridgeGraph(); double x = 0;
    graph.Nodes.Add(new BridgeNode { Id = "N0" });
    for (int i = 0; i < lengths.Length; i++)
    {
        x += lengths[i]; graph.Nodes.Add(new BridgeNode { Id = "N" + (i + 1), X = x });
        graph.Members.Add(new BridgeMember { Id = "M" + i, From = "N" + i, To = "N" + (i + 1), Length = lengths[i] });
    }
    return graph;
}
List<StockItem> Raw(double length = 4, int count = 1) => new() {
    new StockItem { Id = "R", Length = length, Count = count, Width = .05, Height = .05 }
};
void Conserved(StockCutPlan plan)
{
    foreach (var group in plan.Allocations.Values.GroupBy(a => a.PieceId))
    {
        var cuts = group.OrderBy(a => a.Start).ToList();
        Require(cuts[0].Start >= 0 && cuts.Last().End <= cuts[0].Stock.Length + 1e-8);
        for (int i = 1; i < cuts.Count; i++) Require(cuts[i].Start >= cuts[i-1].End - 1e-8);
        Require(cuts.Sum(a => a.Length) <= cuts[0].Stock.Length + 1e-8);
    }
}
Check("One four-metre parent supplies 2.5m and 1.2m members with a 0.3m offcut", () => {
    var graph = Demand(2.5, 1.2); var plan = StockCutPlanner.Plan(graph.Members, Raw());
    Require(plan.Complete && plan.Allocations.Values.Select(a => a.PieceId).Distinct().Count() == 1);
    Require(plan.Allocations["M0"].Start == 0 && plan.Allocations["M1"].Start == 2.5);
    plan.ApplyTo(graph.Members); Conserved(plan);
    Require(graph.Members.All(m => Math.Abs(m.Waste.Value - .3) < 1e-9));
    var assigned = Assigner.Assign(Demand(2.5, 1.2), Raw());
    Require(assigned.assignment.TotalStockUsed == 4 && Math.Abs(assigned.assignment.MaterialUsageRate - .925) < 1e-9 &&
        Math.Abs(assigned.assignment.AvgWaste - .3) < 1e-9);
});
Check("Existing adequate offcuts are preferred over a fresh parent", () => {
    var graph = Demand(2.5, 1.2); graph.Members[0].AssignedStockId = "R"; graph.Members[0].AssignedStockPieceId = "R#1";
    var before = JsonIO.Serialize(graph);
    var plan = StockCutPlanner.Plan(graph.Members, Raw(4, 2), preserveExisting: true);
    Require(JsonIO.Serialize(graph) == before && plan.Complete);
    Require(plan.Allocations["M1"].PieceId == "R#1" && plan.Allocations["M1"].Start == 2.5);
    plan.ApplyTo(graph.Members); Require(graph.Members[0].AssignedStockStart == 0); Conserved(plan);
});
Check("Reducing count rebuilds removed piece IDs into a feasible shared cut plan", () => {
    var graph = Demand(2, 2, 2);
    for (int i = 0; i < graph.Members.Count; i++) {
        graph.Members[i].AssignedStockId = "R"; graph.Members[i].AssignedStockPieceId = "R#" + (i + 1);
    }
    var plan = StockCutPlanner.Plan(graph.Members, Raw(4, 2), preserveExisting: true);
    Require(plan.Complete && plan.Repacked && plan.Allocations.Values.All(a => a.PieceId != "R#3"));
    Require(plan.Allocations.Values.Select(a => a.PieceId).Distinct().Count() == 2); Conserved(plan);
});
Check("Bounded backtracking finds a packing missed by longest-first greedy", () => {
    var graph = Demand(6, 5, 3, 2, 2, 2);
    var plan = StockCutPlanner.Plan(graph.Members, Raw(10, 2));
    Require(plan.Complete && !plan.SearchLimitReached && plan.TotalStockUsed == 20); Conserved(plan);
    Require(plan.Allocations.Values.GroupBy(a => a.PieceId).All(g => g.Sum(a => a.Length) == 10));
});
Check("A long member cannot be assembled from several shorter offcuts", () => {
    var plan = StockCutPlanner.Plan(Demand(4.1).Members, Raw(4, 20));
    Require(!plan.Complete && plan.Allocations.Count == 0);
});
Check("Packing respects per-member material and section eligibility", () => {
    var stock = Raw(4, 1); stock.Add(new StockItem { Id = "Strong", Length = 4, Count = 1, Width = .1, Height = .1 });
    var plan = StockCutPlanner.Plan(Demand(3, 1).Members, stock,
        (member, item) => member.Id != "M0" || item.Width >= .1);
    Require(plan.Complete && plan.Allocations["M0"].StockId == "Strong" && plan.Allocations["M1"].PieceId == "Strong#1");
    Conserved(plan);
});
Check("Ambiguous duplicate legacy claims and overlapping explicit cuts remain invalid", () => {
    var graph = Demand(1, 1);
    foreach (var member in graph.Members) { member.AssignedStockId = "R"; member.AssignedStockPieceId = "R#1"; }
    var legacy = new StockCutLedger(Raw(), graph.Members);
    Require(!legacy.Valid && legacy.Issues.Any(i => i.Kind == "legacyDuplicate"));
    graph.Members[0].AssignedStockStart = 0; graph.Members[1].AssignedStockStart = .5;
    Require(!new StockCutLedger(Raw(), graph.Members).Valid);
    graph.Members[1].AssignedStockStart = 1;
    Require(new StockCutLedger(Raw(), graph.Members).Valid);
    graph.Members[1].AssignedStockStart = 3.5;
    Require(!new StockCutLedger(Raw(), graph.Members).Valid);
});
Check("Released intervals can be reused without spanning occupied cuts", () => {
    var graph = Demand(1, 1);
    for (int i = 0; i < 2; i++) { graph.Members[i].AssignedStockId = "R"; graph.Members[i].AssignedStockPieceId = "R#1"; graph.Members[i].AssignedStockStart = i * 2; }
    var ledger = new StockCutLedger(Raw(), graph.Members);
    Require(ledger.TryAllocate("Gap", .8, null, out var cut) && cut.Start == 1 && Math.Abs(cut.SourceLength - 1) < 1e-9);
    Require(!ledger.TryAllocate("TooLong", 1.5, null, out _));
    Require(ledger.Release("M1") && ledger.TryAllocate("AfterRelease", 1.5, null, out _));
});
Check("Failed incremental batches and speculative candidate plans do not consume material", () => {
    var ledger = new StockCutLedger(Raw());
    var requests = Demand(3, 2).Members;
    var failed = ledger.TryAllocateMany(requests);
    Require(!failed.Complete && ledger.Allocations.Count == 0);
    var probe = ledger.PlanAdditional(Demand(2, 2).Members);
    Require(probe.Complete && ledger.Allocations.Count == 0);
    Require(ledger.TryAllocateMany(Demand(2, 2).Members).Complete && ledger.Allocations.Count == 2);
});
Check("Huge counts remain compact while recorded high-index pieces are reservable", () => {
    var member = Demand(1).Members[0]; member.AssignedStockId = "R"; member.AssignedStockPieceId = "R#1000000";
    var ledger = new StockCutLedger(Raw(4, 1000000), new[] { member });
    Require(ledger.Valid && ledger.FreeSegments.Count < 100);
    Require(ledger.TryAllocate("Next", 2, null, out var cut) && cut.PieceId == "R#1000000" && cut.Start == 1);
});
Check("Legacy null start plus an explicit disjoint cut is valid and normalizes on apply", () => {
    var graph = Demand(1, 1);
    foreach (var member in graph.Members) { member.AssignedStockId = "R"; member.AssignedStockPieceId = "R#1"; }
    graph.Members[1].AssignedStockStart = 1;
    var plan = StockCutPlanner.Plan(graph.Members, Raw(), preserveExisting: true);
    Require(plan.Complete); plan.ApplyTo(graph.Members);
    Require(graph.Members[0].AssignedStockStart == 0 && graph.Members[1].AssignedStockStart == 1);
});
Console.WriteLine($"{passed} regression checks passed.");
