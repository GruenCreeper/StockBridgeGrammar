# Graph workflow regression

Runs without Rhino. Covers external load inheritance, adding only the main spatial node to load points, equal redistribution with vector-sum conservation, unknown vectors, removed-node loads, analysis invalidation, cumulative rule history, no-op behavior, and compatible JSON round-trips.

From the repository root:

```powershell
dotnet run --project grasshopper-plugin/tests/WorkflowRegression/WorkflowRegression.csproj -c Release
```

Equal redistribution preserves the total force vector. It deliberately changes where forces act; it does not promise preservation of the resulting moment and marks the analysis stale.
