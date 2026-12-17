# Truss solver regressions

Run from the repository root with the .NET 9 SDK:

```powershell
dotnet run --project grasshopper-plugin/tests/TrussRegression -c Release
```

Newtonsoft.Json 13.0.3 is restored through NuGet. The default run requires neither Rhino nor external data files. It compiles the production truss solver and uses graphs, restraints, and loads defined in the test source.

Checks cover all sixteen member forces in a two-bay spatial truss with a closed-form solution, analytical one-bar and orthogonal-bar equilibria, force sign and load superposition, stiffness-dependent force distribution in redundant members, missing sections, unknown loads or restraints, invalid geometry and identifiers, mechanisms, zero loads, and shallow members. The suite also verifies that solving does not mutate its input graph. Failed checks produce a nonzero exit code.

## Optional reference-force comparison

To compare against an independently calculated graph snapshot, pass a JSON file after `--`:

```powershell
dotnet run --project grasshopper-plugin/tests/TrussRegression -c Release -- reference-graph.json --tolerance=0.000001
```

The file must deserialize as a `BridgeGraph`, with valid node/member IDs, complete external load vectors, explicit node restraints, and a reference `Force` on every member. The solver's section-free comparison requires a statically determinate, stable graph; redundant graphs need section data and are covered by the built-in tests. Coordinates and forces must use the plugin's metre/kilonewton convention. `--tolerance` sets the maximum absolute force discrepancy in kilonewtons; its default is `0.000001`.

For a snapshot without saved restraints, append the actual constraints as `nodeId=axes`, for example `A=XYZ B=YZ`. These overrides apply to every supplied snapshot. Use known boundary conditions rather than inferred ones. The test prints each filename, the member count, and the largest force discrepancy; it does not modify the input files.
