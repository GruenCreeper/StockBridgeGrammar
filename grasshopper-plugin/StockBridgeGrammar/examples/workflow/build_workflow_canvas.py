"""Create the StockBridge 1.6.0 graph/check/rule/load demonstration.

Run inside a GhPython or Rhino 8 Python 3 component with one Boolean input
named Run. Set Run=True once, wait for placement, then set Run=False.
The scheduled callback adds one example per script component per Rhino
session. It never deletes existing canvas objects or changes Rhino geometry.

Triangle: A=(0,0,0), B=(2,0,0), C=(0,2,0), in metres.
Two original external loads are (0,0,-6) kN. Addnode searches within
0.5 m of P=(1,1,sqrt(2)) to connect A/B/C using the available 2 m stock.
P is a search centre; stock allocation may favour a different feasible
point. After a successful operation, Average=True adds the actual new node
to LoadPts and redistributes the original total to three (0,0,-4) kN loads. Average=False retains the two original 6 kN loads and leaves the new
node unloaded. Splitedge applies the same switch to its main fold point;
additional support anchors are not load points. The original triangle has
its own reserved stock pieces.

This example leaves Fix empty and demonstrates Stock only mode.
EdgeMag deliberately has no fabricated structural analysis. Section Check
can match stock but reports noForce until actual forces are supplied.
The manual Addnode rule demonstrates geometry and load transfer
independently of Suggested Rule. VGS is not created or simulated here.
With real VGS Extract Form Diagram data, ExtForceLn connects directly to
Recognize.LV; ExtForceAppPt connects to LP or LP may be left empty to use
line starts. Do not normalize or rescale the original load lines.
"""
import json
import math
import System
import Grasshopper
import Grasshopper.Kernel as ghk
import Grasshopper.Kernel.Parameters as ghp
import Grasshopper.Kernel.Special as ghs
import Grasshopper.Kernel.Types as ght
import Rhino.Geometry as rg
import scriptcontext as sc
from Grasshopper.Kernel.Data import GH_Path
from System.Drawing import PointF, RectangleF


GUIDS = {
    "recognize": System.Guid("12345678-1111-1111-1111-100000000001"),
    "check": System.Guid("12345678-dddd-dddd-dddd-d00000000013"),
    "apply": System.Guid("12345678-3333-3333-3333-300000000003"),
    "stock_view": System.Guid("12345678-ffff-ffff-ffff-f00000000016"),
    "diagrams": System.Guid("12345678-ffff-ffff-ffff-f00000000015"),
    "panel": System.Guid("59e0b89a-e487-49f8-bab8-b5bab16be14c"),
}

SEED_GRAPH = {
    "source": "workflowDemo",
    "nodes": [
        {"id": "A", "x": 0, "y": 0, "z": 0},
        {"id": "B", "x": 2, "y": 0, "z": 0},
        {"id": "C", "x": 0, "y": 2, "z": 0},
    ],
    "members": [
        {"id": "AB", "from": "A", "to": "B", "length": 2,
         "assignedStockId": "Base2", "assignedStockPieceId": "Base2#1"},
        {"id": "BC", "from": "B", "to": "C", "length": math.sqrt(8),
         "assignedStockId": "BaseDiag", "assignedStockPieceId": "BaseDiag#1"},
        {"id": "CA", "from": "C", "to": "A", "length": 2,
         "assignedStockId": "Base2", "assignedStockPieceId": "Base2#2"},
    ],
    "loads": [], "revision": 0, "analysisState": "missing", "history": [],
}

STOCK = [
    {"id": "Base2", "type": "linear", "length": 2, "width": .1, "height": .15,
     "material": "demo timber", "count": 2, "allowableStress": 14000, "elasticModulus": 11000000},
    {"id": "BaseDiag", "type": "linear", "length": math.sqrt(8), "width": .1, "height": .15,
     "material": "demo timber", "count": 1, "allowableStress": 14000, "elasticModulus": 11000000},
    {"id": "New2", "type": "linear", "length": 2, "width": .1, "height": .15,
     "material": "demo timber", "count": 3, "allowableStress": 14000, "elasticModulus": 11000000},
]


def get_property(obj, name):
    """Support interface-wrapped objects in both GH Python runtimes."""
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


def place(obj, title, x, y):
    obj.CreateAttributes()
    set_property(obj, "NickName", title)
    obj.Attributes.Pivot = PointF(float(x), float(y))
    return obj


def instantiate(server, key, x, y):
    obj = server.EmitObject(GUIDS[key])
    if obj is None:
        raise RuntimeError("{0} is unavailable. Install StockBridgeGrammar 1.6.0 and restart Rhino.".format(key))
    obj.CreateAttributes()
    obj.Attributes.Pivot = PointF(float(x), float(y))
    return obj


def panel(server, title, text, x, y, width=300, height=100):
    obj = instantiate(server, "panel", x, y)
    set_property(obj, "NickName", title)
    set_property(obj, "UserText", text)
    obj.Attributes.Bounds = RectangleF(float(x), float(y), float(width), float(height))
    return obj


def data_parameter(param_type, title, values, x, y):
    obj = place(param_type(), title, x, y)
    for value in values:
        obj.PersistentData.Append(value, GH_Path(0))
    return obj


def populate(doc):
    server = Grasshopper.Instances.ComponentServer
    # Resolve every plugin component and required new port before touching
    # the document, so an older installed .gha cannot leave a partial example.
    recognize = instantiate(server, "recognize", 480, 150)
    check = instantiate(server, "check", 820, 150)
    apply = instantiate(server, "apply", 1190, 180)
    stock_view = instantiate(server, "stock_view", 1530, 50)
    diagrams = instantiate(server, "diagrams", 1530, 400)
    parameter(recognize, "Input", 7)
    parameter(apply, "Input", 7)
    parameter(apply, "Output", 9)
    parameter(diagrams, "Input", 12)

    a_pt = rg.Point3d(0, 0, 0)
    b_pt = rg.Point3d(2, 0, 0)
    c_pt = rg.Point3d(0, 2, 0)
    curves = data_parameter(ghp.Param_Curve, "Triangle AB / BC / CA", [
        ght.GH_Curve(rg.LineCurve(a_pt, b_pt)),
        ght.GH_Curve(rg.LineCurve(b_pt, c_pt)),
        ght.GH_Curve(rg.LineCurve(c_pt, a_pt)),
    ], 100, 60)
    edge_ids = data_parameter(ghp.Param_String, "Edge IDs: AB, BC, CA", [ght.GH_String(i) for i in ("AB", "BC", "CA")], 100, 125)
    load_points = data_parameter(ghp.Param_Point, "Original load points: A, B", [ght.GH_Point(a_pt), ght.GH_Point(b_pt)], 100, 190)
    load_vectors = data_parameter(ghp.Param_Vector, "Two external loads: -6 kN Z", [
        ght.GH_Vector(rg.Vector3d(0, 0, -6)), ght.GH_Vector(rg.Vector3d(0, 0, -6))
    ], 100, 255)
    seed = panel(server, "Seed Graph: A/B/C + reserved base pieces", json.dumps(SEED_GRAPH), 40, 355, 330, 155)
    stock = panel(server, "Stock: 3 base pieces + 3 available 2 m pieces", json.dumps(STOCK), 40, 565, 330, 170)

    rule = panel(server, "Manual rule for this demonstration", "Addnode", 780, 470, 240, 45)
    anchors = data_parameter(ghp.Param_String, "NodeIDs: A, B, C", [ght.GH_String(i) for i in ("A", "B", "C")], 845, 565)
    desired = data_parameter(ghp.Param_Point, "Search centre P: (1, 1, sqrt(2))", [ght.GH_Point(rg.Point3d(1, 1, math.sqrt(2)))], 845, 630)
    radius = data_parameter(ghp.Param_Number, "Radius: 0.5 m", [ght.GH_Number(.5)], 845, 695)
    average = place(ghs.GH_BooleanToggle(), "Average load", 845, 760)
    set_property(average, "Value", True)
    stock_on = data_parameter(ghp.Param_Boolean, "Show stock solids", [ght.GH_Boolean(True)], 1240, -45)

    diagnose = panel(server, "Check: noForce until actual analysis is connected", "", 440, 565, 330, 150)
    suggestion = panel(server, "Suggested Rule (not connected to Apply)", "", 440, 765, 330, 65)
    target = panel(server, "Suggested EdgeID (not connected to Apply)", "", 440, 865, 330, 65)
    load_out = panel(server, "Updated LoadPoints: A, B, new node", "", 1790, 45, 380, 125)
    vector_out = panel(server, "Updated Loads: three (0,0,-4) kN", "", 1790, 215, 380, 125)
    history = panel(server, "Rule History", "", 1790, 390, 560, 220)
    status = panel(server, "Apply Report (status, diagnostics, parameters)", "", 1790, 650, 560, 180)
    time_out = panel(server, "Calculation time (ms)", "", 1790, 870, 380, 60)
    notes = panel(server, "Workflow / VGS connection guide",
        "UNITS: geometry and stock in metres; external loads in kN.\n"
        "After successful Addnode: 4 nodes, 6 members, non-overlapping cuts on physical source pieces.\n"
        "P is the search centre; the selected node may be elsewhere within Radius.\n"
        "The new node becomes the third load point: total -12 kN Z -> 3 x -4 kN Z.\n"
        "Average=False keeps the two original -6 kN loads; the new node is not automatically loaded.\n"
        "Splitedge also adds its main fold point to LoadPts when Average=True; extra support anchors are excluded.\n"
        "Stock only demo. For force ranking, supply actual support points at Recognize.S and locked axes at Fix.\n"
        "No member forces are invented. Check initially reports noForce.\n"
        "Manual Addnode is wired so this example runs even without a suggested rule.\n"
        "For initial analysis: connect actual VGS EdgeMag to Recognize.EdgeMag in AB/BC/CA order.\n"
        "VGS Extract Form Diagram: ExtForceLn -> Recognize.LV directly (automatic To-From in kN).\n"
        "ExtForceAppPt -> Recognize.LP, or leave LP empty to use the line starts. Keep the original order/direction.\n"
        "For the next stage: Apply.Edges -> your VGS edge input; LoadPts / Loads -> your VGS load inputs.\n"
        "After solving: latest Apply.G -> a NEW Recognize.G0; VGS EdgeLn / EdgeMag / matching IDs -> that Recognize.\n"
        "Then connect its Graph JSON to the next Section Check. Do not wire a direct feedback loop.\n"
        "Apply.G may also feed the next Apply.G. Preserve the same Stock input and graph history.\n"
        "VGS components and complete analysis supports/constraints are supplied by your own model.",
        1040, 840, 690, 250)

    objects = [curves, edge_ids, load_points, load_vectors, seed, stock,
        recognize, check, apply, stock_view, diagrams, rule, anchors, desired,
        radius, average, stock_on, diagnose, suggestion, target, load_out,
        vector_out, history, status, time_out, notes]
    links = [
        (curves, parameter(recognize, "Input", 0)),
        (edge_ids, parameter(recognize, "Input", 4)),
        (load_points, parameter(recognize, "Input", 5)),
        (load_vectors, parameter(recognize, "Input", 6)),
        (seed, parameter(recognize, "Input", 7)),
        (parameter(recognize, "Output", 3), parameter(check, "Input", 0)),
        (stock, parameter(check, "Input", 1)),
        (parameter(check, "Output", 8), parameter(apply, "Input", 0)),
        (stock, parameter(apply, "Input", 1)),
        (rule, parameter(apply, "Input", 2)),
        (anchors, parameter(apply, "Input", 4)),
        (desired, parameter(apply, "Input", 5)),
        (radius, parameter(apply, "Input", 6)),
        (average, parameter(apply, "Input", 7)),
        (parameter(apply, "Output", 0), parameter(stock_view, "Input", 0)),
        (stock, parameter(stock_view, "Input", 1)),
        (stock_on, parameter(stock_view, "Input", 2)),
        (parameter(apply, "Output", 0), parameter(diagrams, "Input", 0)),
        (parameter(check, "Output", 6), diagnose),
        (parameter(check, "Output", 9), suggestion),
        (parameter(check, "Output", 10), target),
        (parameter(apply, "Output", 3), load_out),
        (parameter(apply, "Output", 4), vector_out),
        (parameter(apply, "Output", 6), history),
        (parameter(apply, "Output", 7), status),
        (parameter(apply, "Output", 5), time_out),
    ]
    for source, destination in links:
        connect(source, destination)
    for obj in objects:
        doc.AddObject(obj, False)
    for obj in (recognize, check, apply, stock_view, diagrams):
        obj.ExpireSolution(False)


def main():
    try:
        run = bool(Run)
    except NameError:
        return "Add a Boolean input named Run and connect a Boolean Toggle."
    if not run:
        return "Set Run=True once to build the StockBridge 1.6.0 workflow example."
    component = ghenv.Component
    doc = component.OnPingDocument()
    if doc is None:
        return "No active Grasshopper document."
    key = "StockBridgeWorkflowDemo:" + str(component.InstanceGuid)
    if key in sc.sticky:
        return sc.sticky[key]["status"]
    state = {"status": "Placement scheduled. Set Run=False after the example appears."}
    sc.sticky[key] = state

    def scheduled(document):
        try:
            populate(document)
            state["status"] = "Workflow canvas created. Check Apply.Report; after a successful operation, inspect LoadPts and Loads for three -4 kN Z loads. Use Rhino Zoom Extents, then set Run=False."
        except Exception as ex:
            state["status"] = "Workflow example failed: " + str(ex)
            component.AddRuntimeMessage(ghk.GH_RuntimeMessageLevel.Error, state["status"])
        finally:
            state.pop("callback", None)
        print(state["status"])

    callback = ghk.GH_Document.GH_ScheduleDelegate(scheduled)
    state["callback"] = callback
    doc.ScheduleSolution(1, callback)
    return state["status"]


a = main()
