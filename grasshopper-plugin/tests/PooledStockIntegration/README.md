# Grasshopper component integration tests

This Windows x64 test harness starts Rhino 8 without a visible window, creates in-memory Grasshopper documents, and runs the actual component solution engine. Rhino 8 must be installed and able to initialize under the current user. No user canvas files are opened or changed.

From the repository root:

```powershell
dotnet build grasshopper-plugin/tests/PooledStockIntegration -c Release
& ./grasshopper-plugin/tests/PooledStockIntegration/bin/Release/net48/PooledStockIntegration.exe
```

The default installation path is `%ProgramFiles%\Rhino 8\System`. For another installation, supply its System directory both at build time and at runtime:

```powershell
dotnet build grasshopper-plugin/tests/PooledStockIntegration -c Release "-p:RhinoSystem=D:/Applications/Rhino 8/System"
& ./grasshopper-plugin/tests/PooledStockIntegration/bin/Release/net48/PooledStockIntegration.exe 'D:\Applications\Rhino 8\System'
```

The executable exits nonzero on failure. Checks cover:

- Splitedge main fold-point loading in Average mode, unchanged original loads in Keep mode, and Addnode-to-Splitedge sequential total-force conservation.
- Boolean Average load switch: True/False recomputation, original-load preservation, legacy integer 0/1 values and source wires, and Boolean save/read compatibility.
- Direct VGS external-load line import, original force magnitude/direction, optional point inference, pairing validation, legacy vector-to-generic persistence/wiring, and total-load conservation through Addnode.
- Apply compaction from independent historical eight- and thirteen-input fixtures into the default eight-input/ten-output layout, including old required flags, retained parameter GUIDs, advanced JSON, and a second save/read.
- Complete old-canvas write/read round-trips preserve retained upstream/downstream wires and execute the current source components. Test-only proxies avoid loading an installed older plugin; Rhino supplies resource-reader dependencies used by document loading.
- New Addnode / Splitedge names, grouped targets, one-time rejection of multiple Rule values, edge-plus-node relocation, legacy whole-graph dedupe, and NodeIDs-only execution.
- Params Builder twelve-to-four compaction preserves controls, values, identities and full-document wires; Recognize removes its unused direction input while preserving force/load imports.
- Graph force import/re-analysis through the production endpoint/length core, aligned IDs, preserved loads/history, and real Section Check graph-force/state behavior.
- Endpoint merging increases material demand when needed; impossible stored lengths are rejected while rounded diagonals and longer true curve lengths remain valid.
- Real Apply components with separate targets, two serial additions conserving external load (12/3 then 12/4), preserved output on rejection/no-op, and old eight-input component loading.
- Default cutting with three 3.5 m physical pieces recorded as 1.5 m members plus 2 m offcuts, matching Stock Preview records, serial stock conservation, cumulative history and average external loads.
- Visualize Diagrams geometry/loads, display controls, stale-force suppression and invalid-input preview clearing.
- Pooled stock objects and arrays across one or multiple Grasshopper branches, with one graph and six detail rows.
- Assignment and section checks sharing a 39-piece pool of glulam and reclaimed timber.
- Stock input access migration for all four stock-consuming components.
- Independent stress and buckling limits, boundary equality, tension, invalid values, live slider changes, and stock reselection.
- Target selection precedence, unknown IDs, explicit mode overrides, forwarded points, and saved component port indices.
- Deserialization of the original six-input Section Check and prior Target Picker, using the XML fixtures in [`fixtures`](fixtures/README.md).
- Stock Preview inventory-only and pooled inputs, cut/offcut length conservation, matched and missing geometry, vertical/sloped sections, canvas-button persistence, wired visibility overrides, and clearing stale previews after invalid or disconnected inputs.

The test project includes `App.config` to load Rhino's resource-reader assemblies during document archive checks. Keep this file with the test source and the generated executable configuration with the built test program.

Some headless Rhino hosts cannot construct native curves or meshes. The harness reports these limitations with `SKIP` messages. When native curves are unavailable, curve precedence is checked through the production mode resolver; the Grasshopper engine still tests ID, point, fallback, and explicit mode paths. When meshes are unavailable, stock usage and component state are still checked, while native mesh assertions are omitted. Verify actual curve selection, stock meshes, colors, and viewport drawing in an interactive Grasshopper session before a release.
