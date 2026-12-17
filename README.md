# StockBridgeGrammar

StockBridgeGrammar is a Rhino 8 / Grasshopper plugin for designing bridges with a finite supply of reclaimed timber. It converts member lines into a graph, matches members to available pieces, and applies shape-grammar rules to change the geometry. You can inspect which part of each piece is used and how much usable length remains.

**Version 1.6.0** · Windows · 16 components · 19 rules

[Download the plugin](https://github.com/GruenCreeper/StockBridgeGrammar/releases/download/v1.6.0/StockBridgeGrammar-1.6.0-plugin.zip) · [Release notes](https://github.com/GruenCreeper/StockBridgeGrammar/releases/tag/v1.6.0) · [English guide](grasshopper-plugin/StockBridgeGrammar/README_UserGuide_EN.md) · [中文使用说明](grasshopper-plugin/StockBridgeGrammar/使用说明_中文.md)

## Install

1. Close Rhino and extract the plugin archive.
2. Copy `StockBridgeGrammar.gha` to `%APPDATA%\Grasshopper\Libraries\`. Keep only one installed copy. If Windows shows **Unblock** in the file properties, select it and click **Apply**.
3. Start Rhino 8, open Grasshopper and look for the **StockBridge** tab.

## Try the triangle example

Open an empty Grasshopper definition in a Rhino document set to metres. Paste [build_workflow_canvas.py](grasshopper-plugin/StockBridgeGrammar/examples/workflow/build_workflow_canvas.py) into a Python component with a Boolean input named `Run`. Switch it on once, wait for the components to appear, then switch it off.

The example starts with three members and two downward loads of 6 kN each. **Addnode** connects a fourth node to the three original nodes. Check for six members and, with **Average** on, three downward loads of 4 kN each. Switch **Average** off to keep both original loads at their original positions.

This example leaves support directions and member forces unspecified. The expected messages are `Stock only` in Apply and `noForce` in Section Check. See the [wiring guide](grasshopper-plugin/StockBridgeGrammar/examples/workflow/README.md) and [other examples](grasshopper-plugin/StockBridgeGrammar/examples/README.md).

## Use your own structure

1. Supply member curves at **Recognize.EdgeLn** and any signed axial forces in the same order at **EdgeMag**. Connect **Recognize.J → Section Check.G** and **Section Check.G2 → Apply.G**.
2. Use the same inventory at **Section Check.S**, **Apply.S** and **Visualize Stock.S**. Select a rule at **Apply.Rule**. For **Addnode**, supply three non-collinear node IDs. For **Splitedge**, supply an edge ID and connection node IDs. Set the search centre and radius at **P** and **Radius**.
3. Read **Apply.Report** and connect **Apply.G** to **Visualize Diagrams** and **Visualize Stock**. After a change, reanalyse **Edges**, **LoadPts** and **Loads** from the same step. Import the results with the updated graph at **Recognize.G0**.

### How candidate positions are chosen

- **Stock only** ranks feasible positions by the number of occupied pieces, reuse of offcuts, length taken from newly opened pieces and distance to the search centre.
- **Force first** uses explicit support restraints at **Recognize.S / Fix** and complete external loads at **LP / LV**. A 3D pin-jointed truss model ranks positions by stress and buckling limits, then total axial strain energy. Stock usage and distance break remaining ties.

The position search samples a finite set of candidates. Check the reported utilisation, material properties and support assumptions independently. Allow for saw kerf and defect trimming when preparing stock. The plugin supports design exploration and does not certify a structure for construction.

## Build and test

On Windows, install a .NET SDK and the .NET Framework 4.8 targeting pack. Run these commands from the repository root. The first build needs NuGet access unless the pinned packages are cached.

```powershell
dotnet build grasshopper-plugin/StockBridgeGrammar/StockBridgeGrammar.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release.ps1
```

The build produces `grasshopper-plugin/StockBridgeGrammar/bin/Release/StockBridgeGrammar.gha`. Packaging writes the installation archive, source archive and SHA-256 checksums to `release/`. The [test guide](grasshopper-plugin/tests/README.md) lists the five regression suites and the Rhino 8 integration suite.

## Cite this version

GruenCreeper (2026). *StockBridgeGrammar* (Version 1.6.0) [Computer software]. [GitHub release](https://github.com/GruenCreeper/StockBridgeGrammar/releases/tag/v1.6.0). See [CITATION.cff](CITATION.cff) for citation metadata.

For reproducible results, record the plugin version, model units, member geometry, inventory, support restraints, loads, material properties, rule sequence and search settings.
