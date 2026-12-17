# Spatial grammar regressions

Run from the repository root with the .NET 9 SDK:

```powershell
dotnet run --project grasshopper-plugin/tests/SpatialRegression -c Release
```

Newtonsoft.Json 13.0.3 is restored through NuGet. Rhino is not required. The project compiles the plugin's core source and copies the published spatial JSON examples into its build output.

The suite checks analytical sphere intersections, both spatial mirror solutions, original stock lengths, anchor permutations, stock availability and physical-piece reservations, invalid and degenerate input, collision handling, unchanged input on refusal, transformed geometry, large inventory counts, candidate controls and metrics, and the published examples.

Default cutting-mode regressions cover fixed and bounded search radii, narrow and tangent feasible regions, minimum-height boundaries, continuous cuts and serial reuse of recorded offcuts. For both Addnode and Splitedge the tests compare a feasible fixed P with a positive-radius search. They check that the search can open fewer parents, use a previously inaccessible offcut, preserve more fresh stock, and leave an already optimal point in place. Every candidate chosen must honor the original spherical bound and the final cuts must conserve physical stock. Historical original-length cases explicitly set `allowCutting=false` so both modes remain independently checked.

Each check prints a result. A failed check produces a nonzero exit code. The detailed JSON report is written to `bin/Release/net9.0/results.json`; build output is excluded from the repository.
