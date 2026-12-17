# Stock preview regression checks

This suite runs the inventory usage interpreter independently of Rhino. It checks the planned full-length/cut/available quantities, physical piece IDs, explicit-piece reservations before legacy assignment inference, and repeatable previews without changing inputs or rerunning allocation.

It also covers shortages, duplicate piece use, unknown inventory references, invalid or stale geometry, unsafe-member flags, and missing section dimensions. Planned offcuts remain separate from available stock.

Requirements: .NET 9 SDK and the project's Newtonsoft.Json dependency. From the repository root:

```powershell
dotnet run --project grasshopper-plugin/tests/StockPreviewRegression -c Release
```

The process returns nonzero if a check fails. These checks cover the usage data model; they do not exercise Rhino viewport drawing. Use the [stock preview example](../../StockBridgeGrammar/examples/stock_preview/README.md) to check the canvas button, colors, labels, shaded geometry, and saved view state interactively.
