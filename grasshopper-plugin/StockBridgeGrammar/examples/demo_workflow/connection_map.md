# Truss demo connection map — 1.6.0

The builder enables Apply's optional advanced Params input because this example uses Rule Params Builder. Standard Addnode/Splitedge need only the eight main inputs.

| Source | Destination |
| --- | --- |
| Curves | Recognize.EdgeLn |
| Recognize.J | Assign.G |
| Example Stock.J | Assign.S and Apply.S |
| Assign.G / Assign.M | Target Picker.G / M |
| Assign.G | Apply.G |
| Target Picker.T (member selection) | Apply.EdgeID |
| Rule Params Builder JSON | Apply.Params (right-click Show advanced Params) |
| One rule Panel | Apply.Rule and Rule Params Builder.R |
| Apply.G | Decode.G |
| Recognize.J / stock | Generate Candidates.G / S |
| Generate.G | Candidate Selector.CG |
| Candidate Selector.G | second Decode.G |

The demo starts with splitMemberByStockLength, an advanced rule distinct from Splitedge. Splitedge folds/splits an explicit target edge; Addnode adds a node connected to three existing anchors. Rule names and parameters are listed in Rule Library and the [shared parameter examples](../rule_params_examples.json).

For the main [Addnode workflow](../workflow/README.md), use three graph NodeIDs and desired P; Target Picker.Tp can forward P. For Splitedge, use one EdgeID, connection NodeIDs and P. Read Report and History. Section Check.G2/Nr/Nt → Apply.G/Rule/EdgeID is a single suggestion; reanalyse after each geometry/material/load change.
