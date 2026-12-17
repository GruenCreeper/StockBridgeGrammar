using System;
using System.Collections.Generic;
using System.Linq;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

internal static class CutPlanAssertions
{
    internal static void AssertValid(BridgeGraph graph, List<StockItem> stock, string message)
    {
        var usage = StockUsage.Build(graph, stock);
        if (usage.Members.Any(m => m.State != "matched") ||
            usage.Pieces.Any(p => p.State == "conflict" ||
                Math.Abs(p.UsedLength + p.RemainingLength - p.Stock.Length) > 1e-7) ||
            graph.Members.Any(m => !m.AssignedStockStart.HasValue || m.AssignedStockStart.Value < 0))
            throw new Exception(message + ": " + string.Join("; ", usage.Warnings));
    }
}
