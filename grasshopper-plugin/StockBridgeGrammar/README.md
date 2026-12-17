# StockBridgeGrammar 1.6.0

A Rhino 8 / Grasshopper plugin for stock-responsive bridge geometry. It recognises structural curves, assigns material stock, applies shape-grammar rules, and displays the resulting geometry and cut allocations. The plugin includes **16 components and 19 rules**.

## Install

The installation archive contains `StockBridgeGrammar.gha` alongside this README. No compilation is needed.

1. Close Rhino.
2. Copy the file to `%APPDATA%\Grasshopper\Libraries\`, keeping only one installed copy.
3. Unblock the file in Windows Properties if required.
4. Restart Rhino 8 and open the **StockBridge** tab in Grasshopper.

## Start a workflow

1. Import curves and any member forces with **Recognize Structure**.
2. Connect the shared inventory to **Section Check**, **Apply Grammar Rule**, and **Visualize Stock**.
3. Connect Check.G2 to Apply.G. Choose **Addnode** or **Splitedge**, then supply the target IDs, search point and radius.
4. Inspect Apply.Report and History; send Apply.G to **Visualize Diagrams** and **Visualize Stock**.
5. After a change, reanalyse the updated edges and external loads, then import the result with the latest graph connected to Recognize.G0.

With explicit support restraints and complete loads, Addnode and Splitedge compare candidates using a 3D pin-jointed truss model, stress and buckling limits, axial strain energy, and stock usage. Without restraint directions, they compare stock usage only. The guides explain these modes, units, load redistribution, and modelling limits.

- [English user guide](README_UserGuide_EN.md)
- [中文使用说明](使用说明_中文.md)
- [Complete wiring and workflow example](examples/workflow/README.md)
- [Example index](examples/README.md)
- [Original-length spatial example](examples/add_node_spatial/README.md)

## Build from source

This step applies to the source archive or a repository checkout. On Windows, install a .NET SDK and the .NET Framework 4.8 targeting pack. From the directory containing `StockBridgeGrammar.csproj`, run:

```powershell
dotnet build -c Release
```

Install `bin/Release/StockBridgeGrammar.gha` using the steps above. NuGet access is needed if the specified dependencies are not already cached. Rhino supplies the runtime assemblies.
