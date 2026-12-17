"""Create the StockBridge 1.6.0 inventory/structure preview demonstration.

Run in a Grasshopper Python component with a Boolean input named Run.
Set Run=True once, then False. Install StockBridgeGrammar 1.6.0 first.
The script schedules placement after the active solution, does not delete
existing objects, and creates at most one example per script component per
Rhino session. Output a contains placement status; callback errors are also
shown as runtime messages. Units: metres.
"""
import json
import System
import Grasshopper
import Grasshopper.Kernel as ghk
import scriptcontext as sc
from System.Drawing import PointF, RectangleF


ASSIGN_GUID = System.Guid("12345678-2222-2222-2222-200000000002")
PREVIEW_GUID = System.Guid("12345678-ffff-ffff-ffff-f00000000016")
PANEL_GUID = System.Guid("59e0b89a-e487-49f8-bab8-b5bab16be14c")

GRAPH = {
    "source": "stockPreviewExample",
    "nodes": [
        {"id": "N0", "x": 0, "y": 0, "z": 0},
        {"id": "N1", "x": 3, "y": 0, "z": 0},
        {"id": "N2", "x": 3, "y": 0, "z": 2},
        {"id": "N3", "x": 7.5, "y": 0, "z": 2},
    ],
    "members": [
        {"id": "M-full", "from": "N0", "to": "N1", "length": 3},
        {"id": "M-cut", "from": "N1", "to": "N2", "length": 2},
        {"id": "M-missing", "from": "N2", "to": "N3", "length": 4.5},
    ],
}
STOCK = [
    {"id": "S-full", "length": 3, "width": 0.12, "height": 0.18,
     "material": "reclaimed timber", "count": 1},
    {"id": "S-cut", "length": 2.4, "width": 0.10, "height": 0.16,
     "material": "reclaimed timber", "count": 1},
    {"id": "S-spare", "length": 1, "width": 0.08, "height": 0.12,
     "material": "reclaimed timber", "count": 3},
]


def get_property(obj, name):
    """Handle interface-wrapped objects in both GhPython and Python 3."""
    try:
        return getattr(obj, name)
    except Exception:
        prop = obj.GetType().GetProperty(name)
        if prop is None:
            raise AttributeError(name)
        return prop.GetValue(obj, None)


def set_property(obj, name, value):
    try:
        setattr(obj, name, value)
    except Exception:
        prop = obj.GetType().GetProperty(name)
        if prop is None:
            raise AttributeError(name)
        prop.SetValue(obj, value, None)


def parameter(component, side, index):
    params = get_property(get_property(component, "Params"), side)
    try:
        return params[index]
    except Exception:
        prop = params.GetType().GetProperty("Item")
        return prop.GetValue(params, System.Array[System.Object]([index]))


def connect(source, target):
    try:
        target.AddSource(source)
    except AttributeError:
        import clr
        iface = clr.GetClrType(ghk.IGH_Param)
        method = iface.GetMethod("AddSource", System.Array[System.Type]([iface]))
        method.Invoke(target, System.Array[System.Object]([source]))


def instantiate(server, guid, x, y):
    obj = server.EmitObject(guid)
    if obj is None:
        raise RuntimeError("Component {0} is unavailable. Install StockBridgeGrammar 1.6.0 and restart Rhino.".format(guid))
    obj.CreateAttributes()
    obj.Attributes.Pivot = PointF(float(x), float(y))
    return obj


def panel(server, title, text, x, y, width=290, height=120):
    obj = instantiate(server, PANEL_GUID, x, y)
    set_property(obj, "NickName", title)
    set_property(obj, "UserText", text)
    obj.Attributes.Bounds = RectangleF(float(x), float(y), float(width), float(height))
    return obj


def populate(doc):
    server = Grasshopper.Instances.ComponentServer
    # Instantiate every required component before modifying the document.
    assign = instantiate(server, ASSIGN_GUID, 500, 180)
    preview = instantiate(server, PREVIEW_GUID, 760, 180)
    graph = panel(server, "Target graph (m)", json.dumps(GRAPH), 40, 60, 310, 170)
    stock = panel(server, "Inventory (m)", json.dumps(STOCK), 40, 290, 310, 170)
    ledger = panel(server, "Per-piece planned use", "", 1000, 50, 640, 220)
    summary = panel(server, "Inventory totals", "", 1000, 310, 640, 170)
    warnings = panel(server, "Warnings", "", 1000, 520, 640, 120)
    notes = panel(server, "Preview example",
        "Click the SBStockView button: stock solids / original wireframe.\n"
        "V is deliberately disconnected so the button controls the view.\n"
        "5 stock pieces: 2 assigned, 3 available; 1 cut; 1 target member missing.\n"
        "Green = full fit; blue = cut part; amber = offcut; grey = available; red = missing/invalid.\n"
        "This is a plan, not an actual fabrication record. Units: metres.",
        430, 540, 520, 160)

    links = [
        (graph, parameter(assign, "Input", 0)),
        (stock, parameter(assign, "Input", 1)),
        (parameter(assign, "Output", 0), parameter(preview, "Input", 0)),
        (stock, parameter(preview, "Input", 1)),
        (parameter(preview, "Output", 0), ledger),
        (parameter(preview, "Output", 1), summary),
        (parameter(preview, "Output", 7), warnings),
    ]
    for source, target in links:
        connect(source, target)
    for obj in (graph, stock, assign, preview, ledger, summary, warnings, notes):
        doc.AddObject(obj, False)
    assign.ExpireSolution(False)
    preview.ExpireSolution(False)


def main():
    try:
        run = bool(Run)
    except NameError:
        return "Add a Boolean input named Run and connect a Boolean Toggle."
    if not run:
        return "Set Run=True once to create the preview example."
    component = ghenv.Component
    doc = component.OnPingDocument()
    if doc is None:
        return "No active Grasshopper document."
    key = "StockBridgeStockPreviewDemo:" + str(component.InstanceGuid)
    if key in sc.sticky:
        return sc.sticky[key]["status"]
    state = {"status": "Placement scheduled. Set Run=False after the example appears."}
    sc.sticky[key] = state

    def scheduled(document):
        try:
            populate(document)
            state["status"] = "Preview example created. Click the SBStockView button; use Rhino Zoom Extents. Set Run=False."
        except Exception as ex:
            state["status"] = "Preview example failed: " + str(ex)
            component.AddRuntimeMessage(ghk.GH_RuntimeMessageLevel.Error, state["status"])
        finally:
            state.pop("callback", None)
        print(state["status"])

    # Retain the delegate until Grasshopper runs the scheduled callback.
    callback = ghk.GH_Document.GH_ScheduleDelegate(scheduled)
    state["callback"] = callback
    doc.ScheduleSolution(1, callback)
    return state["status"]


a = main()
