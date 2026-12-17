# Examples — StockBridgeGrammar 1.6.0

Start with the **[complete workflow](workflow/README.md)** and its **[canvas builder](workflow/build_workflow_canvas.py)**. It creates the input geometry, stock, load controls, and views without requiring Rhino curve selection.

With Average=True, the workflow should produce **4 nodes, 6 members, and 3 downward 4 kN loads** from two original downward 6 kN loads. Average=False keeps the original two loads. It demonstrates **Stock only** mode; Section Check reports noForce until real member forces are supplied.

Use metres for coordinates and stock dimensions, kN for forces, and kPa for material properties. Install the plugin first; see the [English guide](../README_UserGuide_EN.md) or [中文指南](../使用说明_中文.md).

## Choose an example

| Example | Purpose and expected result |
| --- | --- |
| [Complete workflow / 完整流程](workflow/README.md) | Recognize → Check → Addnode → views, with conserved total external load |
| [Minimal wiring](minimal_workflow_notes.md) | Short reference for the main workflow and re-analysis |
| [不手写 JSON 的配线](no_json_workflow_notes.md) | Build inventory and select targets using components |
| [Truss demo](demo_workflow/README_DEMO_EN.md) / [中文](demo_workflow/示例文件使用说明.md) | Create a 12 m × 1.6 m truss: 17 unique nodes and 31 non-duplicate members |
| [Original-length Addnode](add_node_spatial/README.md) | Three 2 m pieces give mirror solutions at (1,1,±√2); also includes cutting/search comparisons |
| [Stock preview / 库存预览](stock_preview/README.md) | 5 stock pieces: 2 used, 3 available; 1 of 3 target members remains unassigned |
| [Custom stock input](custom_stock_merge.md) | Combine three types into a 9-piece inventory |
| [Section-check limits](section_check_limits.md) | Set independent stress and buckling limits and apply one suggestion |
| [Glulam and reclaimed timber](stock_glulam_reclaimed.md) | Two stock types, 39 pieces, 148.5 m total length |

## Run a canvas builder

In a blank Grasshopper document, add a GhPython or Rhino 8 Python 3 component with one Boolean input named `Run`. Paste a builder script, set Run=True once, and set it back to False after placement. Read its output for placement or wiring problems.

| Script | Canvas |
| --- | --- |
| [build_workflow_canvas.py](workflow/build_workflow_canvas.py) | Main workflow with geometry, stock, loads, Average toggle and views |
| [build_stock_preview_canvas.py](stock_preview/build_stock_preview_canvas.py) | Full-length, cut, available and missing-stock examples |
| [build_demo_canvas.py](demo_workflow/build_demo_canvas.py) | Truss assignment, one advanced rule and candidate selection; see the [connection map](demo_workflow/connection_map.md) |
| [build_split_articulate_canvas.py](build_split_articulate_canvas.py) | Split a member by stock length, then articulate the resulting chain |
| [build_section_loop_canvas.py](build_section_loop_canvas.py) | One Section Check → Apply step with manual force inputs and a VGS adapter |

Use a new blank canvas for each builder. The split/articulate and section-check builders stop if their component types are already present; they do not remove existing components. The section-check example requires forces calculated for the input geometry and any NodeIDs/P required by the suggested rule. It is not a feedback solver.

Run [create_demo_truss_rhino.py](demo_workflow/create_demo_truss_rhino.py) inside Rhino with `_RunPythonScript`, after setting the document units to metres. Select its curves for the truss demo or split/articulate canvas.

## JSON inputs

Copy a complete JSON value into one Grasshopper Panel:

- [simple_graph.json](simple_graph.json): sample graph.
- [rule_params_examples.json](rule_params_examples.json): one sample parameter object per rule. Enable **Show advanced Params** and copy the chosen object's value into Apply.Params. Apply.P accepts a point.
- [stock_healthy.json](stock_healthy.json), [stock_short.json](stock_short.json), [stock_wasteful.json](stock_wasteful.json), [stock_mixed_reclaimed.json](stock_mixed_reclaimed.json): contrasting inventories.
- [stock_glulam_reclaimed.json](stock_glulam_reclaimed.json): the 39-piece inventory.

Example inputs demonstrate software behaviour. They are not measured research datasets or a complete structural design.
