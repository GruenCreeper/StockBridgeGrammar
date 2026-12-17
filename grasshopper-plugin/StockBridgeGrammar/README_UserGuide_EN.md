# StockBridgeGrammar 1.6.0 — User guide

StockBridgeGrammar provides 16 components and 19 rules for stock-responsive structural geometry. The main workflow is **Recognize → Section Check → Apply → views / re-analysis**. Use the [complete wiring example](examples/workflow/README.md) to build a starting canvas.

## Installation and units

The installation archive includes `StockBridgeGrammar.gha` alongside this guide. Close Rhino, copy the file to `%APPDATA%\Grasshopper\Libraries\`, unblock it in Windows Properties if required, and restart Rhino 8. Keep one installed copy. Components appear under **StockBridge**. For source compilation, see [Build from source](README.md#build-from-source).

Use **metres** for geometry and stock dimensions, **kN** for forces, and **kPa** for stress and elastic modulus when using structural checks. Positive axial force means tension; negative means compression. Missing forces remain unknown.

## Wiring and ports

| Source | Destination |
| --- | --- |
| Curves / VGS member lines | Recognize.EdgeLn |
| Signed member forces in the same order | Recognize.EdgeMag |
| Support points and matching locked world axes | Recognize.S / Fix |
| External-load points and vectors, or original VGS load lines | Recognize.LP / LV |
| Recognize.J | Section Check.G |
| Complete shared inventory | Check.S, Apply.S and Visualize Stock.S |
| Check.G2 | Apply.G |
| One rule value | Apply.Rule |
| Target edge and connection node IDs | Apply.EdgeID / NodeIDs |
| Desired search centre | Apply.P |
| Apply.G | Visualize Diagrams.G, Visualize Stock.G or the next Apply.G |

Recognize inputs, in order, are **EdgeLn, Tol, S, EdgeMag, EdgeID, LP, LV, G0, Fix**. EdgeMag and optional EdgeID follow the exact EdgeLn order. When refreshing an analysis, connect the latest graph to G0 and provide its complete geometry. Explicit IDs and geometry must both match; without IDs, existing edges are matched uniquely by geometry.

Apply's eight main inputs are **G, S, Rule, EdgeID, NodeIDs, P, Radius, Average**. Right-click **Show advanced Params** to append the optional JSON input at index 8. P is a point input; do not connect parameter JSON to it.

Apply outputs are **G, Edges, Nodes, LoadPts, Loads, ms, History, Report, EdgeIDs, NodeIDs**. Nodes and Edges align with their ID outputs. Read Report for Applied / No change / Rejected and the reason; History records successful operations. A valid graph passed through a no-op or rejected rule still emits its geometry, loads and history.

## Addnode, Splitedge and position search

| Rule | Target inputs | Result |
| --- | --- | --- |
| Addnode | Exactly three distinct, non-collinear existing NodeIDs | Connects a new node to the three anchors |
| Splitedge | One EdgeID and connection NodeIDs | Splits/folds the edge and connects the new fold point to those nodes |

Supply the anchors as one NodeIDs group and one Rule value. External anchors must first be nodes in the graph. Target Picker.T can supply an existing edge or node ID; its Tp output forwards a coordinate to P. Rule names are case-insensitive and their long aliases remain accepted; graph and stock IDs are case-sensitive.

P is the search centre. **Radius=0** tests that centre alone; **Radius>0** in cutting mode samples within the ball, even when the centre can be allocated. The default radius with P is 0.5 model units. In force mode, omitting P uses the anchor centroid for Addnode or edge midpoint for Splitedge; an explicitly supplied radius still applies. Addnode needs a positive radius around its centroid to leave the anchor plane. In Stock only mode, an explicitly supplied Radius requires P.

Addnode requires a minimum distance from the anchor plane, `minHeight`, default 0.01 m. Cutting is enabled by default. Set advanced `{"allowCutting":false}` for original-length sphere intersections, as in the [spatial example](examples/add_node_spatial/README.md).

Each Apply changes the new node for its own step. To perform successive edits, pass each updated graph into a separate Apply. Multiple input items do not form a sequential rule loop. Sampling may select P itself and does not guarantee a global optimum.

## Support restraints and candidate ranking

For **Force first**, connect support points to Recognize.S and one locked-axis code per point to Fix, in the same order. For example, `Z,Z,XYZ,XYZ` locks Z at the first two supports and all three world-axis translations at the last two. Use codes matching the actual model. Each support must match one node within Tol. Omitting both S and Fix can preserve supports and restraints from G0; no directions are inferred.

Addnode and Splitedge use a 3D pin-jointed truss model when explicit restraints are present. Incomplete restraints or loads, unavailable redistribution with Average on, or no solvable candidate stops the force-mode operation. With no restraint directions, Report shows **Stock only**.

Force-mode candidates are ranked as follows:

1. Require valid geometry, a continuous stock segment for each new member, and a solvable truss.
2. Prefer assessed members meeting both stress limit SL and compression-buckling limit BL. If every candidate exceeds a limit, minimise the worst normalised utilisation, then the number of over-limit members, then total excess above 1. A member's normalised utilisation is the larger of its stress ratio divided by SL and its compression-buckling ratio divided by BL.
3. Among passing candidates, or candidates tied on those violations, prefer the lowest whole-truss axial strain energy under this step's loads:
   **U (J) = 1000 × Σ[N²L/(2EA)]**, using each member's N in kN, endpoint distance L in m, E in kPa, and A in m².
4. When energies tie within numerical tolerance, prefer fewer occupied pieces, more new members cut from existing offcuts, less total length cut from newly opened pieces, then proximity to the search centre. Stock only uses these four criteria directly.

A cut from a piece already supplying an existing member counts as offcut reuse. A second cut from a piece first opened during this step still counts toward fresh cut length. Lower total energy under the same loads may accompany a higher force in an individual member.

`Needs improvement` indicates exceeded limits or unassigned members. Provisional energy for an unassigned member requires the same axial rigidity EA across available stock types. If those types have different sections with the same EA, provisional checks use the highest stress ratio and highest buckling ratio across them. Ambiguous EA prevents ranking by whole-truss energy.

Section Check.G2 carries SL, BL, k and the default allowable stress to Apply.G. SL/BL default to 1.0, k to 1.0, missing allowable stress to 14,000 kPa, and missing E to 11,000,000 kPa (11 GPa). Confirm properties and end conditions for the material being used. See [section-check limits](examples/section_check_limits.md).

## External loads and Average

Member forces at EdgeMag are distinct from applied loads at LP/LV. For VGS, feed **Evaluate Equilibrium.Model → Extract Form Diagram.F** to preserve the distinction between loads and reactions. Evaluate.ExtForce includes both; rebuilding it through Assemble Form Diagram can place reactions in the extracted load list.

Connect **Extract Form Diagram.ExtForceLn → Recognize.LV**. LV accepts a homogeneous list of original load lines or manual vectors:

- Lines become `To − From` vectors in kN, without normalising or rescaling. LP may be omitted to use each line's From point.
- With supplied LP, points must match line starts within Tol, in the same order and count. Manual vectors require matching LP.
- Mixed types, null entries, mismatched counts/points, and connected LP/LV sources supplying no data are rejected. Reversed custom lines are not reoriented automatically.

See the [VGS wiring notes and source references](examples/workflow/README.md#直接读取-vgs-外荷载). Recognize displays `N load points | K known`; before averaging, both counts should be equal and greater than zero.

Connect a Boolean Toggle to Apply.Average:

| Value | Behaviour |
| --- | --- |
| True (default) | Requires complete vectors with all nonzero loads in the same direction. Adds Addnode's main node or Splitedge's main fold point and distributes the original total vector equally across updated unique load points. |
| False | Preserves original load points and vectors; the new node receives no automatic load. |

Exact zero vectors are allowed. Two downward 6 kN loads become three 4 kN loads after one addition, then four 3 kN loads after another. Additional support or anchor nodes do not become load points automatically.

Mixed or opposing directions make Average unavailable. In Stock only mode, geometry may still change while the complete original load set is retained and the new main node remains unloaded. Missing or incomplete original vectors can instead leave the new point with an unknown force. Unknown forces are never assumed to be zero. Force first rejects an operation when its requested averaging cannot be completed.

A zero resultant does not mean an unloaded structure. Separate loads from reactions in the original model; direction alone cannot identify a reaction. Average does not split direction groups or average absolute magnitudes.

## Re-analysis and section checks

Geometry, material allocation or load changes invalidate previous member forces and checks. Send **Edges, LoadPts and Loads from the same Apply step** to VGS, retaining the actual support conditions. Connect LoadPts → VGS Loads.Pt and Loads → VGS Loads.Vec. After solving, connect the latest Apply.G to a new Recognize.G0 and import the complete new EdgeLn/EdgeMag before checking again.

G0 preserves IDs, allocations, loads and history. Omitting LP/LV preserves its loads; a point-only refresh retains known vectors at uniquely matching old locations. Avoid direct feedback wiring between the same components.

For one suggested operation, connect **Section Check.G2/Nr/Nt → Apply.G/Rule/EdgeID**. Supply suitable NodeIDs/P for that rule. Ru/T are per-member reports, not an executable sequence. `noForce` or `staleForce` means checking is incomplete; suggestions do not guarantee a feasible or passing change.

## Inventory and views

Stock Item and Stock Inventory Builder create stock without manual JSON. All connected stock objects, arrays and branches form one shared inventory. Sigma and E specify material properties; a material name alone does not define them. See [custom stock input](examples/custom_stock_merge.md).

One physical piece may supply multiple non-overlapping continuous cuts, recorded through `assignedStockPieceId` and `assignedStockStart`. A 4 m piece can supply 2.5 m and 1.2 m members with 0.3 m remaining. When counts drop or IDs become unavailable, the planner attempts repacking within a search budget. It does not splice short segments or account for saw kerf, trimming or defects.

`Inventory scope` reports the count and up to twelve IDs of existing unassigned members. Those members reserve no stock. This diagnostic does not allocate them or establish inventory feasibility for the whole graph. Check Section Check.Detail (Dt) for each assignment reason.

**Visualize Stock** takes the latest graph at G and the shared inventory at S; omit G for inventory only. Gray means available, green full-length use, blue cut usage, amber offcut, and red invalid/missing allocation or unsafe status. CHECK PENDING means a current force check is required. T/K provide the piece ledger and counts. The button toggles solids/wireframe; V overrides it when connected. I/O/Gap/Labels control the inventory display. Geometry outputs remain available regardless of display switches. See the [stock preview example](examples/stock_preview/README.md).

**Visualize Diagrams** displays graph edges, nodes, IDs and external loads. Stale member forces are withheld. Decode Graph returns the full geometry and IDs.

## Reports, additional rules and compatibility

Apply.Report includes status, warnings, parameters and, in force mode, `Total axial strain energy U` in joules. `Leading |N|`, `Max tension` and `max compression magnitude` provide force summaries. `Stock search` reports offset from P and occupied-piece counts at P and the chosen position.

The spatial Maxwell `count balance`, `m − (3n − 6)`, excludes support constraints. Marked supports make this raw count informational; a deficit without marked supports remains a warning. The diagnostic uses the IsSupport marker, not the restraint directions, and does not establish rigidity or stability. Adding one node and three members leaves the balance unchanged. History records the before/after counts.

Rule Library lists all 19 rules. Rule Params Builder has four inputs: **R, Def, Fc, X** (Rule ID, Use Defaults, Fan Count, Extra Params JSON). Connect its P output to Apply's advanced Params. Def=true ignores Fc/X; Fan Count applies to fanOutLoadPath. [Parameter examples](examples/rule_params_examples.json) provide sample objects.

Generate Candidates.G connects directly to Candidate Selector.CG. Its branches are alternatives, not ordered operations. Max Iterations=0 preserves the base geometry.

Saved components migrate by GUID. Reconnect deleted diagnostic outputs to Report. Former Position anchors must first be graph nodes, then use NodeIDs. Target ID, Position, Fold Point and Target Point are not current Apply inputs. Saved 0/1 Average values remain compatible.

If a rule makes no change, read Report before adjusting inputs. For Addnode, check continuous stock segments, non-collinear anchors, Radius and minHeight. To inspect movement, compare Nodes with NodeIDs from the same Apply; the input P itself is unchanged. Multiple time values can indicate multiple Graph/P scenarios; supply one Rule and one anchor group.

Use truss screening to compare candidates. Reanalyse each modified structure under its actual support, material and loading conditions before relying on the member checks.
