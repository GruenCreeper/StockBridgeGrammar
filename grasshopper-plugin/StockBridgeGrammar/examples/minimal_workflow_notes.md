# Minimal workflow — 1.6.0

1. Connect curves / VGS member lines to Recognize.EdgeLn and matching signed member forces to EdgeMag. Import original applied loads at LP/LV. For Force first, provide support points at S and matching locked world-axis codes at Fix.
2. Recognize.J → Section Check.G. Connect the complete shared stock to Check.S, Apply.S and Visualize Stock.S.
3. Check.G2 → Apply.G. Supply one **Addnode** or **Splitedge** value to Apply.Rule.
4. Addnode uses three existing NodeIDs. Splitedge uses one EdgeID and connection NodeIDs. Supply P as the search centre and Radius to control the permitted movement.
5. Connect a Boolean Toggle to Average. True redistributes complete same-direction original loads after adding the main node; False retains the original load points and vectors.
6. Inspect Apply.Report and History. Send Apply.G to both views or to the next Apply.G.
7. After geometry, material or load changes, reanalyse that step's Edges/LoadPts/Loads. Import the full result through another Recognize with the latest Apply.G at G0 before checking again.

Use metres, kN and kPa for structural screening. Positive member force is tension; negative is compression. Applied loads must exclude support reactions.

Radius=0 tests the search centre alone. Positive Radius samples a ball and may still select the centre. With explicit restraints, omitting P uses the anchor centroid or edge midpoint; Addnode needs positive radius to leave its anchor plane. In Stock only mode, an explicitly supplied radius requires P. See the [guide](../README_UserGuide_EN.md#support-restraints-and-candidate-ranking) for force and stock ranking.

Apply has eight main inputs: **G, S, Rule, EdgeID, NodeIDs, P, Radius, Average**. Enable **Show advanced Params** only for JSON parameters; P accepts a point. One anchor group and one rule define an operation. Input lists do not create a sequential rule loop.

The [complete example](workflow/README.md) includes a canvas builder and expected load values. The [original-length example](add_node_spatial/README.md) uses advanced allowCutting=false for known mirror coordinates.

Section Check.G2/Nr/Nt → Apply.G/Rule/EdgeID executes one suggestion after its required NodeIDs/P are supplied; Ru/T are per-member reports.
