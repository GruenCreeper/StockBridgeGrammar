using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

int passed = 0;
void Check(string name, Action run)
{
    run();
    Console.WriteLine("PASS " + name);
    passed++;
}
void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
void Near(double actual, double expected, string message) =>
    Require(Math.Abs(actual - expected) < 1e-8, message + $": expected {expected}, got {actual}");
List<StockItem> Inventory(int count = 3, double length = 5) => new()
{
    new StockItem { Id = "S", Length = length, Width = 0.1, Height = 0.2, Count = count }
};
BridgeGraph Graph(params double[] lengths)
{
    var graph = new BridgeGraph();
    for (int i = 0; i < lengths.Length; i++)
    {
        graph.Nodes.Add(new BridgeNode { Id = $"A{i}", Y = i });
        graph.Nodes.Add(new BridgeNode { Id = $"B{i}", X = lengths[i], Y = i });
        graph.Members.Add(new BridgeMember { Id = $"M{i}", From = $"A{i}", To = $"B{i}", Length = lengths[i] });
    }
    return graph;
}
void Assign(BridgeGraph graph, int member, string piece, string stock = "S")
{
    graph.Members[member].AssignedStockId = stock;
    graph.Members[member].AssignedStockPieceId = piece;
    graph.Members[member].Status = "ok";
}

Check("Inventory-only view expands physical pieces and preserves zero-count groups", () =>
{
    var stock = Inventory();
    stock.Add(new StockItem { Id = "Empty", Length = 2, Width = 0.1, Height = 0.2, Count = 0 });
    var result = StockUsage.Build(null, stock);
    Require(result.Pieces.Select(x => x.PieceId).SequenceEqual(new[] { "S#1", "S#2", "S#3" }), "Physical IDs must match assignment IDs");
    Require(result.Pieces.All(x => x.State == "available"), "Unassigned inventory should be available");
    Require(result.Groups.Count == 2 && result.Groups.Single(x => x.Stock.Id == "Empty").TotalCount == 0, "Zero-count inventory type lost");
    Require(result.Members.Count == 0, "Inventory-only view invented members");
});

Check("Exact fit, planned cut and unused piece reconcile with group counts", () =>
{
    var graph = Graph(5, 3);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#2");
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Pieces[0].State == "full" && result.Pieces[1].State == "cut" && result.Pieces[2].State == "available", "Wrong physical usage states");
    Near(result.Pieces[0].RemainingLength, 0, "Exact fit has leftover");
    Near(result.Pieces[1].UsedLength, 3, "Wrong cut position");
    Near(result.Pieces[1].RemainingLength, 2, "Wrong offcut length");
    Require(result.Pieces[1].MemberId == "M1", "Cut not linked to its target member");
    Require(result.Members.All(x => x.State == "matched"), "Valid assignments should match");
    var group = result.Groups.Single();
    Require(group.TotalCount == 3 && group.UsedCount == 2 && group.AvailableCount == 1 && group.CutCount == 1 && group.ConflictCount == 0, "Group totals inconsistent");
});

Check("Preview is repeatable and does not mutate input graph or inventory", () =>
{
    var graph = Graph(3); Assign(graph, 0, "S#1");
    graph.Members[0].Waste = 99;
    var stock = Inventory();
    string beforeGraph = JsonIO.Serialize(graph), beforeStock = JsonIO.Serialize(stock);
    var first = StockUsage.Build(graph, stock);
    var second = StockUsage.Build(graph, stock);
    Require(beforeGraph == JsonIO.Serialize(graph) && beforeStock == JsonIO.Serialize(stock), "Preview changed inputs");
    Require(first.Pieces.Select(x => x.State).SequenceEqual(second.Pieces.Select(x => x.State)), "Preview changed on repeat");
    Near(first.Pieces[0].RemainingLength, 2, "Cut must come from measured geometry, not stale waste metadata");
});

Check("Missing assignments remain visible as unmet demand without assigning stock", () =>
{
    var graph = Graph(3, 6);
    graph.Members[1].Status = "unresolved";
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.Count == 2 && result.Members.All(x => x.State == "missing" && x.Piece == null), "Missing members were silently reassigned");
    Require(result.Pieces.All(x => x.State == "available"), "Preview consumed stock for unassigned members");
});

Check("Empty inventory retains all unmet member demand", () =>
{
    var result = StockUsage.Build(Graph(1, 2), new List<StockItem>());
    Require(result.Pieces.Count == 0 && result.Groups.Count == 0, "Empty inventory produced stock");
    Require(result.Members.Count == 2 && result.Members.All(x => x.State == "missing"), "Empty inventory hid members");
});

Check("Explicit physical claims reserve stock before inferred legacy assignments", () =>
{
    var graph = Graph(2, 4);
    Assign(graph, 0, null); Assign(graph, 1, "S#1");
    var result = StockUsage.Build(graph, Inventory(2));
    Require(result.Members[0].Piece?.PieceId == "S#2" && result.Members[1].Piece?.PieceId == "S#1", "Legacy inference stole an explicit piece");
    Require(result.Warnings.Count > 0, "Inferred physical mapping needs a warning");
});

Check("Legacy claims cannot consume a physical piece more than once", () =>
{
    var graph = Graph(2, 2); Assign(graph, 0, null); Assign(graph, 1, null);
    var result = StockUsage.Build(graph, Inventory(1));
    Require(result.Members.Count(x => x.State == "matched") == 1, "Legacy mapping overconsumed inventory");
    Require(result.Members.Count(x => x.State != "matched") == 1, "Exhausted legacy claim not reported");
    Require(result.Warnings.Count > 0, "Legacy shortage needs warning");
});

Check("Duplicate physical claims invalidate both members and flag the piece", () =>
{
    var graph = Graph(2, 3); Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.All(x => x.State == "invalid"), "One duplicate claim appeared valid");
    Require(result.Pieces[0].State == "conflict", "Conflicting piece appeared unused or safely assigned");
    Require(result.Groups.Single().ConflictCount == 1 && result.Groups.Single().AvailableCount == 2, "Conflict counts incorrect");
});

Check("One raw piece records multiple cuts and reusable remainder without double counting", () =>
{
    var graph = Graph(2.5, 1.2);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    graph.Members[0].AssignedStockStart = 0;
    graph.Members[1].AssignedStockStart = 2.5;
    string before = JsonIO.Serialize(graph);
    var result = StockUsage.Build(graph, Inventory(1, 4));
    var piece = result.Pieces.Single();
    Require(result.Members.All(x => x.State == "matched") && piece.State == "cut", "Disjoint shared cuts were rejected");
    Require(piece.Cuts.Count == 2 && piece.ClaimedMemberIds.Count == 2, "Physical piece lost one of its member cuts");
    Near(piece.UsedLength, 3.7, "Shared use is not the sum of member cuts");
    Near(piece.RemainingLength, .3, "Reusable remainder is wrong");
    Near(piece.RemainingSegments.Single().StartOffset, 3.7, "Remainder begins at the wrong cut boundary");
    Near(piece.RemainingSegments.Single().EndOffset, 4, "Remainder ends beyond the raw piece");
    Require(result.Groups.Single().UsedCount == 1 && result.Groups.Single().ConflictCount == 0, "Two cuts were counted as two raw pieces");
    Require(result.Groups.Single().AllocatedMemberCount == 2 && result.Groups.Single().ReusableOffcutCount == 1,
        "Member cuts and available offcuts were hidden by physical-piece counts");
    Near(result.Groups.Single().ReusableOffcutLength, .3, "Group reusable capacity differs from its cut intervals");
    Require(JsonIO.Serialize(graph) == before, "Read-only preview modified cut offsets");
    Require(JsonIO.Serialize(result).Contains("StartOffset"), "Cut-plan snapshot cannot serialize without cycles");
});

Check("A legacy zero-offset cut can share its remainder with a new explicit cut", () =>
{
    var graph = Graph(2.5, 1.2);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    graph.Members[1].AssignedStockStart = 2.5;
    var result = StockUsage.Build(graph, Inventory(1, 4));
    Require(result.Members.All(m => m.State == "matched"), "Legacy zero-offset claim incorrectly blocked a valid new remainder cut");
    Near(result.Pieces.Single().RemainingLength, .3, "Legacy remainder was counted twice");
});

Check("Non-contiguous cut ranges expose every reusable gap and conserve raw length", () =>
{
    var graph = Graph(1, 1);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    graph.Members[0].AssignedStockStart = .5; graph.Members[1].AssignedStockStart = 2;
    var piece = StockUsage.Build(graph, Inventory(1, 4)).Pieces.Single();
    Require(piece.Cuts.Count == 2 && piece.RemainingSegments.Count == 3, "A reusable head or interior gap was hidden");
    Near(piece.RemainingSegments.Sum(s => s.Length), 2, "Gap lengths are wrong");
    Near(piece.Cuts.Sum(c => c.Length) + piece.RemainingSegments.Sum(s => s.Length), 4, "Cuts plus gaps do not conserve raw stock length");
    Near(piece.UsedLength + piece.RemainingLength, 4, "Piece totals do not conserve raw stock length");
});

Check("Several exact-fill cuts remain a cut piece even with no offcut", () =>
{
    var graph = Graph(2, 2);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    graph.Members[0].AssignedStockStart = 0; graph.Members[1].AssignedStockStart = 2;
    var piece = StockUsage.Build(graph, Inventory(1, 4)).Pieces.Single();
    Require(piece.State == "cut" && piece.Cuts.Count == 2 && piece.RemainingSegments.Count == 0, "Two fabricated cuts were shown as an uncut member");
    Near(piece.RemainingLength, 0, "Exact shared fill has a phantom offcut");
});

Check("Overlapping, negative or out-of-range cuts invalidate the whole claimed piece", () =>
{
    foreach (double start in new[] { 2.0, -1.0, 3.0, double.NaN })
    {
        var graph = Graph(2.5, 1.2);
        Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
        graph.Members[0].AssignedStockStart = 0; graph.Members[1].AssignedStockStart = start;
        var result = StockUsage.Build(graph, Inventory(1, 4));
        Require(result.Members.All(m => m.State == "invalid") && result.Pieces.Single().State == "conflict", "Invalid shared cut was silently accepted");
        Require(result.Pieces.Single().Cuts.Count == 0 && result.Pieces.Single().RemainingSegments.Count == 0,
            "A conflicting cut plan exposed trustworthy-looking used or remaining segments");
    }
});

Check("Shared-piece unsafe status stays attached to the individual cut", () =>
{
    var graph = Graph(2.5, 1.2);
    Assign(graph, 0, "S#1"); Assign(graph, 1, "S#1");
    graph.Members[0].AssignedStockStart = 0; graph.Members[1].AssignedStockStart = 2.5;
    graph.Members[1].Status = "unsafe";
    var piece = StockUsage.Build(graph, Inventory(1, 4)).Pieces.Single();
    Require(piece.IsUnsafe && piece.Cuts.Count(c => c.IsUnsafe) == 1 && !piece.Cuts[0].IsUnsafe,
        "One unsafe member contaminated all cuts from the shared raw piece");
});

Check("Decreased inventory keeps absent physical claims invalid until upstream replans", () =>
{
    var graph = Graph(1); Assign(graph, 0, "S#2"); graph.Members[0].AssignedStockStart = 0;
    var result = StockUsage.Build(graph, Inventory(1, 4));
    Require(result.Members.Single().State == "invalid" && result.Pieces.Single().State == "available",
        "Preview silently moved a missing raw-piece claim instead of showing the stale assignment");
});

Check("Unknown stock and missing physical IDs do not produce matched members", () =>
{
    var graph = Graph(2, 3);
    Assign(graph, 0, "Gone#1", "Gone"); Assign(graph, 1, "S#99");
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.All(x => x.State == "invalid"), "Unknown claims shown as valid");
    Require(result.Members.All(x => !string.IsNullOrWhiteSpace(x.Reason)), "Invalid claim needs explanatory reason");
    Require(result.Warnings.Count > 0, "Unknown claims need warning");
});

Check("A physical claim cannot cross inventory types", () =>
{
    var stock = Inventory();
    stock.Add(new StockItem { Id = "T", Length = 5, Width = 0.2, Height = 0.3, Count = 1 });
    var graph = Graph(2); Assign(graph, 0, "S#1", "T");
    var result = StockUsage.Build(graph, stock);
    Require(result.Members.Single().State == "invalid", "Contradictory type and piece accepted");
    Require(result.Pieces.Single(x => x.PieceId == "S#1").State == "conflict", "Identifiable conflicting piece appeared available");
});

Check("Stock shorter than its assigned member is flagged without negative offcuts", () =>
{
    var graph = Graph(6); Assign(graph, 0, "S#1");
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.Single().State == "invalid" && result.Pieces[0].State == "conflict", "Too-short stock visualized as fitting");
    Require(result.Pieces.All(x => x.RemainingLength >= 0), "Negative remainder generated");
});

Check("Changed endpoint geometry invalidates stale member-length assignments", () =>
{
    var graph = Graph(3); Assign(graph, 0, "S#1");
    graph.Nodes[1].X = 4;
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.Single().State == "invalid" && result.Pieces[0].State == "conflict", "Stale length produced a misleading cut plan");
    Require(result.Warnings.Count > 0, "Stale geometry needs warning");
});

Check("Missing endpoints do not produce a valid stock placement", () =>
{
    var graph = Graph(3); Assign(graph, 0, "S#1"); graph.Nodes.RemoveAt(1);
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.Single().State == "invalid", "Missing geometry was accepted");
    Require(result.Pieces[0].State == "conflict", "Claim with missing geometry appeared available");
});

Check("Degenerate and nonfinite member geometry never appears matched", () =>
{
    foreach (double end in new[] { 0.0, double.NaN, double.PositiveInfinity })
    {
        var graph = Graph(3); Assign(graph, 0, "S#1"); graph.Nodes[1].X = end;
        var result = StockUsage.Build(graph, Inventory());
        Require(result.Members.Single().State == "invalid", $"Invalid coordinate {end} accepted");
    }
});

Check("Vertical and spatial diagonal members use full 3D lengths", () =>
{
    var graph = Graph(3, 5); Assign(graph, 0, "S#1"); Assign(graph, 1, "S#2");
    graph.Nodes[1].X = 0; graph.Nodes[1].Z = 3;
    graph.Nodes[3].X = 3; graph.Nodes[3].Z = 4;
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.All(x => x.State == "matched"), "Valid 3D geometry rejected");
    Near(result.Pieces[0].UsedLength, 3, "Wrong vertical length");
    Near(result.Pieces[1].UsedLength, 5, "Wrong diagonal length");
});

Check("Unsafe section status is preserved separately from stock fit", () =>
{
    var graph = Graph(3); Assign(graph, 0, "S#1"); graph.Members[0].Status = "unsafe";
    var result = StockUsage.Build(graph, Inventory());
    Require(result.Members.Single().State == "matched" && result.Pieces[0].IsUnsafe, "Unsafe stock-fit status was lost");
});

Check("Unknown section dimensions remain explicit and produce a warning", () =>
{
    var stock = Inventory(); stock[0].Width = 0;
    var graph = Graph(3); Assign(graph, 0, "S#1");
    var result = StockUsage.Build(graph, stock);
    Require(result.Pieces[0].Stock.Width == 0, "Preview invented section dimensions");
    Require(result.Warnings.Count > 0, "Missing width needs warning before solid rendering");
});

Check("Four-decimal diagonal demand fits exact recorded stock without false invalidation", () =>
{
    var graph = Graph(1.4142); Assign(graph, 0, "S#1");
    graph.Nodes[1].X = 1; graph.Nodes[1].Y = 1;
    var result = StockUsage.Build(graph, Inventory(1, 1.4142));
    Require(result.Members.Single().State == "matched", "Recognized diagonal was rejected because of four-decimal rounding");
    Require(result.Pieces.Single().State == "full", "Exact recorded fit became a false tiny cut");
    Near(result.Pieces.Single().UsedLength, 1.4142, "Exact fit must retain recorded stock length");
    Near(result.Pieces.Single().RemainingLength, 0, "Exact fit has phantom offcut");
});

Check("Independent rounding of endpoints and member demand remains a valid assignment", () =>
{
    // Original endpoints at (0.000049,...) and (1.000051,...) produce
    // separately rounded coordinates (0,...) and (1.0001,...), and length 1.7321.
    var graph = Graph(1.7321); Assign(graph, 0, "S#1");
    graph.Nodes[1].X = 1.0001; graph.Nodes[1].Y = 1.0001; graph.Nodes[1].Z = 1.0001;
    var result = StockUsage.Build(graph, Inventory(1, 1.7321));
    Require(result.Members.Single().State == "matched" && result.Pieces.Single().State == "full", "Valid independently rounded geometry appeared stale");
});

Check("Planned cut lengths follow recorded assignment demand despite endpoint rounding", () =>
{
    var graph = Graph(3); Assign(graph, 0, "S#1"); graph.Nodes[1].X = 3.00002;
    var cut = StockUsage.Build(graph, Inventory(1, 3.4));
    Require(cut.Members.Single().State == "matched" && cut.Pieces.Single().State == "cut", "Rounded geometry lost its valid cut allocation");
    Near(cut.Pieces.Single().UsedLength, 3, "Cut length drifted from assignment demand");
    Near(cut.Pieces.Single().RemainingLength, 0.4, "Offcut drifted from assignment demand");
    var full = StockUsage.Build(graph, Inventory(1, 3));
    Require(full.Pieces.Single().State == "full", "Rounded exact demand did not remain full length");
    Near(full.Pieces.Single().RemainingLength, 0, "Rounded exact fit generated tiny offcut");
});

Console.WriteLine($"{passed} stock preview regression checks passed.");
