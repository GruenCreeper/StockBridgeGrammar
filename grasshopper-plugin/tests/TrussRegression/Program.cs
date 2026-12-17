using Newtonsoft.Json;
using StockBridgeGrammar.Core;
using StockBridgeGrammar.Models;

var n = 0;
void Test(string name, Action check)
{
    check();
    n++;
    Console.WriteLine("PASS " + name);
}

Test("two-bay truss agrees with joint equilibrium at all sixteen members", () => {
    var g = Example();
    var f = Solve(g);
    // Each inclined bar has length 1.5 sqrt(5) m. Joint equilibrium
    // gives the signed axial forces in the order used by Example().
    double q = 1.5 * Math.Sqrt(5);
    double[] expected = { -2, 5, 5, 5, 5, -2*q, -2*q, q, q, -2*q, -2*q, q, q, -15, 2, 0 };
    for (int i = 0; i < expected.Length; i++) Close(f["M" + i], expected[i]);
    var now = Solve(g, g.Members.ToDictionary(m => m.Id, _ => Section()));
    foreach (var pair in now) Close(f[pair.Key], pair.Value);
});

Test("one-bar sign, orientation, load superposition and distributed restraint directions", () => {
    var g = Bar();
    Close(Solve(g)["AB"], 5);
    g.Members[0].From = "B"; g.Members[0].To = "A";
    g.Loads.Add(Load("B", -12, 0, 0));
    g.Loads.Add(Load("A", 1, 2, 3));
    Close(Solve(g)["AB"], -7);
});
Test("three orthogonal bars map the free joint force to three signed axial forces", () => {
    var g = new BridgeGraph {
        Nodes = new() { Node("A",-1,0,0,"XYZ"), Node("B",0,-1,0,"XYZ"), Node("C",0,0,-1,"XYZ"), Node("D",0,0,0) },
        Members = new() { Member("AD","A","D"), Member("BD","B","D"), Member("CD","C","D") },
        Loads = new() { Load("D", 9, -11, 2.5) }
    };
    var f = Solve(g);
    Close(f["AD"],9); Close(f["BD"],-11); Close(f["CD"],2.5);
    g.Nodes[2].Z = 0;
    g.Nodes[2].Y = 2;
    Reject(g);
    g.Nodes[2].Z = 1e-10;
    Reject(g);
});
Test("redundant bars distribute load by EA/L and require every section", () => {
    var g = Bar();
    g.Nodes.Add(Node("C", 3, 0, 0, "XYZ"));
    g.Members.Add(Member("BC","B","C"));
    Reject(g);
    var s = new Dictionary<string,StockItem> { ["AB"] = Section() };
    Reject(g,s);
    s["BC"] = Section();
    s["BC"].ElasticModulus = 2 * 11000000;
    s["BC"].Width *= 3;
    var f = Solve(g,s);
    Close(f["AB"],1.25); Close(f["BC"],-3.75);
    s["BC"].Width = 0;
    Reject(g,s);
    s["BC"].Width = .1;
    s["BC"].ElasticModulus = double.PositiveInfinity;
    Reject(g,s);
});
Test("forces are not imputed for missing loads or unknown restraints", () => {
    var g = Bar();
    g.Loads.Clear(); Reject(g);
    g.Loads.Add(Load("unknown", 5,0,0)); Reject(g);
    g.Loads[0].NodeId = "B"; g.Loads[0].Fz = null; Reject(g);
    g.Loads[0].Fz = double.NaN; Reject(g);
    g.Loads[0].Fz = 0;
    g.Nodes[0].Restraints = null; Reject(g);
    g.Nodes[0].Restraints = "ZYXz"; Reject(g);
    g.Nodes[0].Restraints = "XQ"; Reject(g);
    g.Nodes[0].Restraints = "xyz"; Close(Solve(g)["AB"],5);
});
Test("mechanisms, bad IDs and invalid geometry fail without a partial answer", () => {
    var g = Bar();
    g.Nodes[1].Restraints = "Y"; Reject(g);
    g.Nodes[1].Restraints = "YZ"; g.Nodes[1].X = 0; Reject(g);
    g.Nodes[1].X = double.PositiveInfinity; Reject(g);
    g.Nodes[1].X = 1; g.Members[0].To = "Unknown"; Reject(g);
    g.Members[0].To = "B"; g.Nodes[1].Id = "A"; Reject(g);
    g.Nodes[1].Id = "B"; g.Members.Add(Member("AB","A","B")); Reject(g);
});
Test("explicit zero vector is valid on a stable truss only", () => {
    var g = Bar();
    g.Loads[0].Fx = 0; Close(Solve(g)["AB"],0);
    g.Nodes[1].Restraints = "XZ"; Reject(g);
});
Test("small inclinations are retained in the free joint equilibrium", () => {
    // With a shallow symmetric V each bar's vertical projection is tiny
    // but the pair must still balance the complete unit load at the apex.
    const double height = 2.46e-5;
    var g = new BridgeGraph {
        Nodes = new() { Node("A",-3,0,0,"XYZ"), Node("B",3,0,0,"XYZ"), Node("C",0,0,height,"Y") },
        Members = new() { Member("AC","A","C"), Member("BC","B","C") },
        Loads = new() { Load("C",0,0,-1) }
    };
    var f = Solve(g);
    Close(f["AC"],-Math.Sqrt(9 + height * height) / (2 * height));
    Close(f["BC"],f["AC"]);
});
Console.WriteLine($"{n} truss regression checks passed.");

// Optional independent force snapshots, supplied locally rather than bundled
// with the tests. For older graphs pass the actual restraints as nodeId=axes.
var specified = args.SingleOrDefault(a => a.StartsWith("--tolerance="));
double comparisonTolerance = specified == null ? 1e-6 :
    double.Parse(specified.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture);
if (!double.IsFinite(comparisonTolerance) || comparisonTolerance < 0) throw new ArgumentOutOfRangeException("tolerance");
foreach (var file in args.Where(a => !a.Contains('=')))
{
    var g = JsonConvert.DeserializeObject<BridgeGraph>(File.ReadAllText(file));
    foreach (var pair in args.Where(a => a.Contains('=') && a != specified).Select(a => a.Split('=')))
        g.Nodes.Single(node => node.Id == pair[0]).Restraints = pair[1];
    var f = Solve(g);
    double delta = g.Members.Max(m => Math.Abs(f[m.Id] - m.Force.Value));
    Console.WriteLine($"{Path.GetFileName(file)}: {f.Count} members, max force discrepancy {delta:G8} kN");
    Close(delta, 0, comparisonTolerance);
}

static BridgeGraph Example()
{
    // Two 5 m bays, a 2 m rise and four 4 kN downward loads.
    var g = new BridgeGraph { Nodes = new() {
        Node("0",-5,2,0), Node("1",-5,0,0), Node("2",0,2,0,"XYZ"), Node("3",-10,2,0,"Z"),
        Node("4",0,0,0,"XYZ"), Node("5",-10,0,0,"Z"), Node("6",-2.5,1,2), Node("7",-7.5,1,2)
    }};
    foreach (string edge in new[]{"01","20","03","41","15","46","26","60","61","75","73","17","70","67","35","12"})
        g.Members.Add(Member("M"+g.Members.Count,edge.Substring(0,1),edge.Substring(1,1)));
    foreach (var id in new[]{"0","1","6","7"}) g.Loads.Add(Load(id,0,0,-4));
    return g;
}

static BridgeGraph Bar() => new() {
    Nodes = new() { Node("A",0,0,0,"XYZ"), Node("B",1,0,0,"YZ") },
    Members = new() { Member("AB","A","B") },
    Loads = new() { Load("B",5,0,0) }
};
static BridgeNode Node(string id, double x, double y, double z, string locks = null)
    => new() { Id=id, X=x, Y=y, Z=z, IsSupport=locks!=null, Restraints=locks };
static BridgeMember Member(string id, string a, string b) => new() { Id=id, From=a, To=b };
static StockItem Section() => new() { Width=.1, Height=.15 };
static BridgeLoad Load(string id, double x, double y, double z) => new() { NodeId=id, Fx=x, Fy=y, Fz=z };
static void Close(double actual, double expected, double tol=1e-9)
{
    if (!double.IsFinite(actual) || Math.Abs(actual-expected)>tol) throw new Exception($"{actual} != {expected}");
}
static Dictionary<string,double> Solve(BridgeGraph g, Dictionary<string,StockItem> sections=null)
{
    var original = JsonConvert.SerializeObject(g);
    if (!TrussSolver.TrySolve(g, sections, out var forces, out var error) || error != null || forces.Count != g.Members.Count)
        throw new Exception("Unexpected rejection: " + error);
    if (JsonConvert.SerializeObject(g) != original) throw new Exception("Solver mutated its input");
    return forces;
}
static void Reject(BridgeGraph g, Dictionary<string,StockItem> sections=null)
{
    if (TrussSolver.TrySolve(g, sections, out var forces, out var error) || forces != null || string.IsNullOrEmpty(error))
        throw new Exception("Expected a diagnostic without partial forces");
}
