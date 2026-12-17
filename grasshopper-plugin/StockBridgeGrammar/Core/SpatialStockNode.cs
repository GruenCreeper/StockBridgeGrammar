using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using StockBridgeGrammar.Models;

namespace StockBridgeGrammar.Core
{
    /// <summary>Place a spatial node with three continuous cut lengths, with optional full-length matching.</summary>
    internal static class SpatialStockNode
    {
        internal static GrammarRuleResult Apply(BridgeGraph graph, string targetId, JObject parameters, List<StockItem> stock)
        {
            var result = new GrammarRuleResult();
            var p = parameters ?? new JObject();
            if (graph?.Nodes == null || graph.Members == null)
                return Refuse(result, "addNodeToStock requires a graph with node and member lists.");
            if (graph.Nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id) || !Finite(n.X) || !Finite(n.Y) || !Finite(n.Z)) ||
                graph.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != graph.Nodes.Count ||
                graph.Members.Any(m => m == null))
                return Refuse(result, "addNodeToStock requires finite node coordinates and unique, non-empty node IDs.");
            if (!Number(p, "degree", 3, out var degree) || degree != 3)
                return Refuse(result, "addNodeToStock creates a spatial node with exactly 3 members; degree must be 3.");
            if (!Number(p, "minHeight", 0.01, out var minHeight) || minHeight <= 0 ||
                !Number(p, "snapTol", 0.25, out var snapTol) || snapTol < 0 ||
                !Number(p, "collisionTol", 0.001, out var collisionTol) || collisionTol < 0)
                return Refuse(result, "minHeight must be positive; snapTol and collisionTol must be non-negative finite distances in metres.");
            if (p["pointSupport"] != null && p["pointSupport"].Type != JTokenType.Boolean)
                return Refuse(result, "pointSupport must be true or false.");
            if (p["allowCutting"] != null && p["allowCutting"].Type != JTokenType.Boolean)
                return Refuse(result, "allowCutting must be true or false.");
            bool allowCutting = p["allowCutting"]?.Value<bool>() ?? true;
            bool pointSupport = p["pointSupport"]?.Value<bool>() ?? true;
            collisionTol = Math.Max(1e-8, collisionTol);

            BridgeNode hint = null;
            JToken hintToken = p["targetPoint"] ?? p["at"];
            if (hintToken != null && !Point(hintToken, out hint))
                return Refuse(result, "targetPoint (or legacy at) must contain exactly 3 finite coordinates [x,y,z].");
            if (p["targetPoint"] == null && p["at"] != null)
                result.Warnings.Add("Legacy 'at' is used as the approximate target point; use targetPoint for new definitions.");
            bool boundedSearch = p["searchRadius"] != null;
            if (!Number(p, "searchRadius", 0, out var searchRadius) || searchRadius < 0)
                return Refuse(result, "searchRadius must be a non-negative finite distance in metres.");
            if (boundedSearch && hint == null && (!allowCutting || !ForceSearch.Enabled(graph)))
                return Refuse(result, "searchRadius requires a targetPoint; supply P to define the search centre.");

            // Existing objects are read-only during search. New anchors and braces are
            // staged in private lists and committed only after a complete solution exists.
            var work = JsonIO.DeserializeGraph(JsonIO.Serialize(graph));
            var addedAnchors = new List<string>();
            if (!Anchors(work, targetId, p, hint, snapTol, pointSupport, addedAnchors, result, out var triples))
                return result;
            if (!Inventory(work, stock, result, out var groups, out var ledger, 3, allowCutting)) return result;

            bool forceFirst = ForceSearch.Enabled(work);
            bool average = p["averageLoad"]?.Value<bool>() ?? true;
            if (forceFirst && allowCutting && !boundedSearch)
            {
                searchRadius = groups.Max(group => group.Length) + (hint == null ? 0 :
                    triples.SelectMany(t => t).Max(n => (Vec.Of(n) - Vec.Of(hint)).Length));
                boundedSearch = true;
            }
            string forceError = null;
            Candidate best = null;
            int nonCollinear = 0;
            bool foundSpatialIntersection = false;
            bool foundWithinRadius = false;
            double nearestCutDistance = double.PositiveInfinity;
            if (allowCutting)
                best = FindCutCandidate(work, triples, groups, ledger, stock, hint, minHeight, collisionTol,
                    boundedSearch, searchRadius, average, out nonCollinear, out nearestCutDistance, out forceError);
            else foreach (var anchors in triples)
            {
                var a = Vec.Of(anchors[0]);
                var ab = Vec.Of(anchors[1]) - a;
                var ac = Vec.Of(anchors[2]) - a;
                double d = ab.Length, acLength = ac.Length;
                double bcLength = (Vec.Of(anchors[2]) - Vec.Of(anchors[1])).Length;
                double scale = Math.Max(d, Math.Max(acLength, bcLength));
                if (!Finite(scale) || scale <= 1e-8 || ab.Cross(ac).Length <= 1e-6 * scale * scale) continue;
                nonCollinear++;
                var ex = ab / d;
                double i = ex.Dot(ac);
                var transverse = ac - ex * i;
                double j = transverse.Length;
                var ey = transverse / j;
                var normal = ex.Cross(ey);
                var mechanics = forceFirst ? CreateEvaluator(work, anchors, average, stock, ledger) : null;
                if (mechanics?.Invalid == true) return Refuse(result, mechanics.Failure);

                foreach (var ga in groups)
                foreach (var gb in groups)
                {
                    if (!CanMeet(ga.Length, gb.Length, d) || (ga == gb && ga.Pieces.Count < 2)) continue;
                    double x = (ga.Length * ga.Length - gb.Length * gb.Length + d * d) / (2 * d);
                    foreach (var gc in groups)
                    {
                        int needC = 1 + (gc == ga ? 1 : 0) + (gc == gb ? 1 : 0);
                        if (gc.Pieces.Count < needC || !CanMeet(ga.Length, gc.Length, acLength) || !CanMeet(gb.Length, gc.Length, bcLength)) continue;
                        double y = (ga.Length * ga.Length - gc.Length * gc.Length + i * i + j * j - 2 * i * x) / (2 * j);
                        double heightSquared = ga.Length * ga.Length - x * x - y * y;
                        if (!Finite(heightSquared) || heightSquared < minHeight * minHeight) continue;
                        double height = Math.Sqrt(heightSquared);
                        var inPlane = a + ex * x + ey * y;
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            var position = inPlane + normal * (sign * height);
                            if (!position.IsFinite) continue;
                            var lengths = new[] { ga.Length, gb.Length, gc.Length };
                            bool exact = true;
                            for (int index = 0; index < 3; index++)
                                if (Math.Abs((position - Vec.Of(anchors[index])).Length - lengths[index]) > 1e-8 * Math.Max(1, lengths[index])) exact = false;
                            if (!exact) continue;
                            foundSpatialIntersection = true;
                            double targetDistance = hint == null ? 0 : (position - Vec.Of(hint)).Length;
                            if (boundedSearch && targetDistance > searchRadius + 1e-8) continue;
                            foundWithinRadius = true;
                            var slots = new[] { ga.Pieces[0], gb.Pieces[ga == gb ? 1 : 0], gc.Pieces[needC - 1] };
                            var candidate = new Candidate
                            {
                                Position = position, Anchors = anchors, Slots = slots, Height = height,
                                Distance = targetDistance,
                                TotalLength = lengths.Sum()
                            };
                            if (work.Nodes.Any(n => (position - Vec.Of(n)).Length <= collisionTol)) continue;
                            if (mechanics != null)
                            {
                                var fixedLedger = ledger.Clone();
                                var cuts = CutRequests(work, anchors, position);
                                for (int iCut = 0; iCut < 3; iCut++)
                                {
                                    cuts[iCut].Length = slots[iCut].Length;
                                    cuts[iCut].AssignedStockPieceId = slots[iCut].PieceId;
                                    cuts[iCut].AssignedStockStart = 0;
                                    fixedLedger.TryReserve(cuts[iCut], out _);
                                }
                                if (!fixedLedger.Valid) continue;
                                candidate.Plan = fixedLedger.PlanAdditional(new List<BridgeMember>());
                                mechanics.Evaluate(position, candidate.Plan, (plan, score) =>
                                {
                                    if (candidate.Score != null && score.CompareTo(candidate.Score) >= 0) return;
                                    candidate.Score = score;
                                    candidate.Plan = plan;
                                    candidate.Slots = SlotsFor(cuts, plan);
                                }, fullLengthOnly: true);
                                if (candidate.Score == null) { forceError = mechanics.Failure; continue; }
                                candidate.ForceReport = mechanics.Describe(candidate.Score);
                            }
                            if (best != null && Compare(candidate, best) >= 0) continue;
                            best = candidate;
                        }
                    }
                }
            }
            if (best == null)
            {
                if (forceError != null) return Refuse(result, "No structurally solvable candidate found. " + forceError);
                if (nonCollinear == 0)
                    return Refuse(result, "The 3 anchors are coincident or nearly collinear; choose a triangle with a non-zero area.");
                if (allowCutting)
                {
                    if (boundedSearch && Finite(nearestCutDistance))
                        return Refuse(result, $"No cut-to-fit spatial solution was found within searchRadius {Format(searchRadius)}m of targetPoint. The nearest feasible candidate is {Format(nearestCutDistance)}m from P; increase the radius to at least that distance or adjust P/anchors. Every member needs one continuous, non-overlapping cut, and minHeight is {Format(minHeight)}m.");
                    return Refuse(result, $"No cut-to-fit spatial solution was found{(boundedSearch ? " within searchRadius " + Format(searchRadius) + "m of P" : " for these anchors")}. The original pieces and reusable offcuts must provide all three continuous, non-overlapping cuts, the node must clear existing nodes, and minHeight is {Format(minHeight)}m. Change the anchors, P/radius or available lengths.");
                }
                if (foundSpatialIntersection && boundedSearch && !foundWithinRadius)
                    return Refuse(result, $"No stock-length spatial solution lies within searchRadius {Format(searchRadius)}m of targetPoint. Move P, enlarge the radius, or supply different stock.");
                if (foundSpatialIntersection)
                    return Refuse(result, "Every stock-length spatial solution collides with an existing node; change anchors or stock.");
                return Refuse(result, $"No available combination of 3 distinct stock pieces forms a spatial node at least {minHeight:G6}m from the anchor plane. Stock lengths are used in full; planar/cut-to-fit substitutes are not generated.");
            }

            var node = new BridgeNode { Id = NextId(work.Nodes.Select(n => n.Id), "H", work.Nodes.Count), X = best.Position.X, Y = best.Position.Y, Z = best.Position.Z };
            work.Nodes.Add(node);
            var addedMembers = new List<string>();
            for (int index = 0; index < 3; index++)
            {
                var slot = best.Slots[index];
                string memberId = NextId(work.Members.Select(m => m.Id), best.Anchors[0].Id + ".h", 1);
                work.Members.Add(new BridgeMember
                {
                    Id = memberId, From = node.Id, To = best.Anchors[index].Id,
                    Length = allowCutting ? (best.Position - Vec.Of(best.Anchors[index])).Length : slot.Length,
                    AssignedStockId = slot.StockId, AssignedStockPieceId = slot.PieceId,
                    AssignedStockStart = slot.Start,
                    Waste = allowCutting ? Math.Max(0, slot.Length - (best.Position - Vec.Of(best.Anchors[index])).Length) : 0
                });
                addedMembers.Add(memberId);
            }
            if (best.Plan != null) best.Plan.ApplyTo(work.Members);
            else
            {
                var previous = ledger.PlanAdditional(new List<BridgeMember>());
                previous.ApplyTo(work.Members.Where(member => previous.Allocations.ContainsKey(member.Id)).ToList());
            }
            if (best.Search != null) result.Remarks.Add(best.Search.Summary);
            if (best.ForceReport != null) result.Remarks.Add(best.ForceReport);
            if (best.Plan?.Repacked == true) result.Remarks.AddRange(best.Plan.Warnings);
            graph.Nodes = work.Nodes;
            graph.Members = work.Members;
            result.Graph = graph;
            result.Step = new GrammarRuleHistoryStep
            {
                RuleId = "addNodeToStock", RuleName = "Add Spatial Node to Stock", TargetId = targetId ?? string.Join(",", best.Anchors.Select(n => n.Id)),
                AddedNodeIds = new List<string> { node.Id }.Concat(addedAnchors).ToList(), AddedMemberIds = addedMembers,
                Note = $"Added spatial node {node.Id} at ({Format(node.X)},{Format(node.Y)},{Format(node.Z)}) using 3 continuous cut segments ({(allowCutting ? "cut-to-fit with offcut reuse; zero kerf assumed" : "distinct full-length pieces only")}); " +
                    $"height from anchor plane = {Format(best.Height)}m. Anchors: [{string.Join(",", best.Anchors.Select(n => n.Id))}]. " +
                    $"Reserved pieces: [{string.Join(", ", best.Slots.Select((s, index) => {
                        double used = allowCutting ? (best.Position - Vec.Of(best.Anchors[index])).Length : s.Length;
                        return s.PieceId + ": cut=[" + Format(s.Start) + "," + Format(s.Start + used) + "]m, used=" + Format(used) + "m";
                    }))}]. " +
                    $"Final reusable offcuts: [{string.Join(", ", best.Slots.Select(s => s.PieceId).Distinct(StringComparer.Ordinal).Select(id =>
                        id + ": offcut=" + Format(best.Plan == null ? 0 : Remaining(best.Plan, id)) + "m"))}]. " +
                    (hint == null && forceFirst ? (allowCutting
                        ? $"No P supplied. Force search centred on the anchor centroid, radius {Format(searchRadius)}m."
                        : "No P supplied. Force ranking used feasible full-length intersections.") :
                    hint == null ? (allowCutting
                        ? "No target point supplied; the anchor centroid supplies a deterministic placement preference, with stock and offcuts breaking distance ties."
                        : "No target point supplied; shortest total stock, then stable coordinate order selects the solution.") :
                        $"Approximate target point ({Format(hint.X)},{Format(hint.Y)},{Format(hint.Z)}); selected feasible solution is {Format(best.Distance)}m away.")
            };
            return result;
        }

        // For a fixed three-piece assignment the cut-to-fit region is convex:
        // three closed reach balls and one side of the min-height plane. Its
        // closest point to P is either P or lies on one, two, or three active
        // boundaries. Keep this geometric fallback for narrow feasible regions
        // missed by the active stock search.
        private static Candidate FindCutCandidate(BridgeGraph work, List<BridgeNode[]> triples,
            List<LengthGroup> groups, StockCutLedger ledger, List<StockItem> stock, BridgeNode hint, double minHeight, double collisionTol,
            bool bounded, double radius, bool average, out int nonCollinear, out double nearestDistance, out string forceError)
        {
            forceError = null;
            Candidate best = null;
            nonCollinear = 0;
            nearestDistance = double.PositiveInfinity;
            foreach (var anchors in triples)
            {
                var points = anchors.Select(Vec.Of).ToArray();
                var ab = points[1] - points[0]; var ac = points[2] - points[0];
                double scale = Math.Max(ab.Length, Math.Max(ac.Length, (points[2] - points[1]).Length));
                var cross = ab.Cross(ac);
                if (!Finite(scale) || scale <= 1e-8 || cross.Length <= 1e-6 * scale * scale) continue;
                nonCollinear++;
                var normal = cross / cross.Length;
                var target = hint == null ? (points[0] + points[1] + points[2]) / 3 : Vec.Of(hint);
                StockPositionSearch search = null;
                if (bounded)
                {
                    double longest = groups.Max(g => g.Length);
                    StockCutPlan Evaluate(Vec point)
                    {
                        if (Math.Abs((point - points[0]).Dot(normal)) < minHeight - 1e-9 ||
                            points.Any(anchor => (point - anchor).Length > longest + StockCutLedger.LengthTolerance) ||
                            work.Nodes.Any(n => (point - Vec.Of(n)).Length <= collisionTol)) return null;
                        var demands = CutRequests(work, anchors, point);
                        return demands == null ? null : PlanCuts(work, ledger, stock, demands);
                    }
                    var mechanics = ForceSearch.Enabled(work) ? CreateEvaluator(work, anchors, average, stock, ledger) : null;
                    if (mechanics?.Invalid == true) { forceError = mechanics.Failure; return null; }
                    search = new StockPositionSearch(target, radius, ledger, Evaluate, mechanics);
                    search.Run(points, longest);
                    // Include the two height limits even for a tilted triangle.
                    double elevation = (target - points[0]).Dot(normal);
                    search.Consider(target + normal * (minHeight - elevation));
                    search.Consider(target + normal * (-minHeight - elevation));
                    if (mechanics?.Failure != null) forceError = mechanics.Failure;
                }
                else if (hint != null && Math.Abs((target - points[0]).Dot(normal)) >= minHeight - 1e-9 &&
                    !work.Nodes.Any(n => (target - Vec.Of(n)).Length <= collisionTol) &&
                    TryCutAllocation(work, anchors, target, ledger, stock, out var directSlots, out var directPlan, out var directCapacity))
                    return new Candidate { Position = target, Anchors = anchors, Slots = directSlots, Plan = directPlan,
                        Height = Math.Abs((target - points[0]).Dot(normal)), Distance = 0,
                        TotalLength = directCapacity, Waste = CutWaste(directPlan) };
                bool needBoundaries = search?.Plan == null;
                if (needBoundaries)
                foreach (var ga in groups)
                foreach (var gb in groups)
                {
                    if (ab.Length > ga.Length + gb.Length + 1e-8) continue;
                    foreach (var gc in groups)
                    {
                        if (ga.Length < minHeight || gb.Length < minHeight || gc.Length < minHeight ||
                            ac.Length > ga.Length + gc.Length + 1e-8 || (points[2] - points[1]).Length > gb.Length + gc.Length + 1e-8) continue;
                        var reachLengths = new[] { ga.Length, gb.Length, gc.Length };
                        var reach = points.Select((point, k) => new Sphere(point, reachLengths[k])).ToArray();
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            var sideNormal = normal * sign;
                            var boundaries = reach.ToList();
                            var blockerIds = new HashSet<string>(StringComparer.Ordinal);
                            // Existing-node exclusion is non-convex. Add the
                            // collision surfaces actually encountered, then
                            // enumerate their active intersections as well.
                            for (int pass = 0; pass < 4; pass++)
                            {
                                var newBlockers = new List<BridgeNode>();
                                foreach (var position in BoundaryCandidates(target, boundaries, points[0], sideNormal, minHeight))
                                {
                                    if (!position.IsFinite || (position - points[0]).Dot(sideNormal) < minHeight - 1e-9 ||
                                        reach.Any(s => (position - s.Center).Length > s.Radius + 1e-8)) continue;
                                    var blockers = work.Nodes.Where(n => (position - Vec.Of(n)).Length <= collisionTol).ToList();
                                    if (blockers.Count > 0)
                                    {
                                        foreach (var blocker in blockers)
                                            if (blockerIds.Add(blocker.Id)) newBlockers.Add(blocker);
                                        continue;
                                    }
                                    double distance = (position - target).Length;
                                    if (bounded && distance <= radius + (radius == 0 ? 0 : 1e-9))
                                    {
                                        search.Consider(position);
                                        continue;
                                    }
                                    if (bounded && (search.Plan != null || distance >= nearestDistance)) continue;
                                    if (!TryCutAllocation(work, anchors, position, ledger, stock, out var slots, out var plan, out var stockLength)) continue;
                                    nearestDistance = Math.Min(nearestDistance, distance);
                                    if (bounded) continue;
                                    var candidate = new Candidate { Position = position, Anchors = anchors, Slots = slots, Plan = plan,
                                        Height = Math.Abs((position - points[0]).Dot(normal)), Distance = distance,
                                        TotalLength = stockLength, Waste = CutWaste(plan) };
                                    if (best == null || Compare(candidate, best) < 0) best = candidate;
                                }
                                if (newBlockers.Count == 0) break;
                                foreach (var blocker in newBlockers)
                                    boundaries.Add(new Sphere(Vec.Of(blocker), collisionTol + 1e-7));
                            }
                        }
                    }
                }
                if (search?.Plan != null)
                {
                    if (needBoundaries) search.Refine(radius);
                    if (best != null && search.CompareTo(best.Search) >= 0) continue;
                    var pos = search.Position;
                    var selected = SlotsFor(CutRequests(work, anchors, pos), search.Plan);
                    best = new Candidate { Position = pos, Anchors = anchors, Slots = selected, Plan = search.Plan,
                        Height = Math.Abs((pos - points[0]).Dot(normal)), Distance = search.Distance,
                        TotalLength = search.Plan.TotalStockUsed, Waste = CutWaste(search.Plan), Search = search,
                        ForceReport = search.ForceReport };
                }
            }
            return best;
        }

        private static bool TryCutAllocation(BridgeGraph work, BridgeNode[] anchors, Vec position,
            StockCutLedger ledger, List<StockItem> stock, out Slot[] slots, out StockCutPlan plan, out double capacity)
        {
            slots = null; plan = null; capacity = 0;
            var requests = CutRequests(work, anchors, position);
            if (requests == null) return false;
            plan = PlanCuts(work, ledger, stock, requests);
            if (!plan.Complete) return false;
            slots = SlotsFor(requests, plan);
            capacity = plan.TotalStockUsed;
            return true;
        }

        private static ForceSearch CreateEvaluator(BridgeGraph work, BridgeNode[] anchors, bool average,
            List<StockItem> stock, StockCutLedger ledger) =>
            new ForceSearch(work, work.Members, anchors, NextId(work.Nodes.Select(n => n.Id), "H", work.Nodes.Count),
                CutIds(work, anchors), average, "addNodeToStock", stock, ledger);

        private static string[] CutIds(BridgeGraph work, BridgeNode[] anchors)
        {
            var ids = new HashSet<string>(work.Members.Select(member => member.Id), StringComparer.Ordinal);
            return anchors.Select(_ => {
                string id = NextId(ids, anchors[0].Id + ".h", 1);
                ids.Add(id);
                return id;
            }).ToArray();
        }

        private static List<BridgeMember> CutRequests(BridgeGraph work, BridgeNode[] anchors, Vec position)
        {
            var ids = CutIds(work, anchors);
            var requests = new List<BridgeMember>();
            for (int i = 0; i < anchors.Length; i++)
            {
                string id = ids[i];
                double length = (position - Vec.Of(anchors[i])).Length;
                if (!Finite(length) || length <= 1e-8) return null;
                requests.Add(new BridgeMember { Id = id, Length = length });
            }
            return requests;
        }

        private static Slot[] SlotsFor(List<BridgeMember> requests, StockCutPlan plan)
        {
            var slots = new Slot[requests.Count];
            for (int i = 0; i < requests.Count; i++)
            {
                var allocation = plan.Allocations[requests[i].Id];
                slots[i] = new Slot { StockId = allocation.StockId, PieceId = allocation.PieceId,
                    Length = allocation.SourceLength, Start = allocation.Start,
                    Index = PieceIndex(allocation.PieceId) };
            }
            return slots;
        }

        internal static StockCutPlan PlanCuts(BridgeGraph work, StockCutLedger ledger, List<StockItem> stock,
            IList<BridgeMember> requests)
        {
            if (requests.Sum(request => request.Length) > ledger.FreeSegments.Sum(segment => segment.Length) + 1e-8)
            {
                var insufficient = new StockCutPlan();
                insufficient.UnresolvedIds.AddRange(requests.Select(request => request.Id));
                return insufficient;
            }
            var plan = ledger.PlanAdditional(requests, searchBudget: 2000);
            if (plan.Complete) return plan;
            var recorded = work.Members.Where(member => !string.IsNullOrWhiteSpace(member.AssignedStockId) ||
                !string.IsNullOrWhiteSpace(member.AssignedStockPieceId)).ToList();
            if (recorded.Count == 0) return plan;
            var types = recorded.ToDictionary(member => member.Id, member => !string.IsNullOrWhiteSpace(member.AssignedStockId)
                ? member.AssignedStockId : member.AssignedStockPieceId.Substring(0, member.AssignedStockPieceId.LastIndexOf('#')), StringComparer.Ordinal);
            // A failed incremental fit may be fragmentation rather than a true
            // stock shortage. Repack the recorded subset plus this operation,
            // retaining its original material types and leaving geometry alone.
            return StockCutPlanner.Plan(recorded.Concat(requests).ToList(), stock,
                (member, item) => !types.TryGetValue(member.Id, out var type) ||
                    type == (string.IsNullOrWhiteSpace(item.Id) ? "stock" : item.Id),
                preserveExisting: true, searchBudget: 4000);
        }

        internal static double Remaining(StockCutPlan plan, string pieceId)
        {
            var cuts = plan.Allocations.Values.Where(a => a.PieceId == pieceId).ToList();
            return cuts.Count == 0 ? 0 : Math.Max(0, cuts[0].Stock.Length - cuts.Sum(a => a.Length));
        }
        private static double CutWaste(StockCutPlan plan) => Math.Max(0,
            plan.TotalStockUsed - plan.Allocations.Values.Sum(allocation => allocation.Length));

        private static IEnumerable<Vec> BoundaryCandidates(Vec target, List<Sphere> spheres,
            Vec planeOrigin, Vec normal, double height)
        {
            yield return target;
            var planePoint = planeOrigin + normal * height;
            yield return target + normal * (height - (target - planeOrigin).Dot(normal));
            for (int i = 0; i < spheres.Count; i++)
            {
                var sphere = spheres[i];
                var delta = target - sphere.Center;
                if (delta.Length > 1e-12) yield return sphere.Center + delta * (sphere.Radius / delta.Length);
                else
                {
                    yield return sphere.Center + new Vec(sphere.Radius, 0, 0);
                    yield return sphere.Center - new Vec(sphere.Radius, 0, 0);
                    yield return sphere.Center + new Vec(0, sphere.Radius, 0);
                    yield return sphere.Center - new Vec(0, sphere.Radius, 0);
                    yield return sphere.Center + new Vec(0, 0, sphere.Radius);
                    yield return sphere.Center - new Vec(0, 0, sphere.Radius);
                }
                if (SpherePlaneCircle(sphere, planePoint, normal, out var planeCircle))
                {
                    foreach (var point in CircleNearest(planeCircle, target)) yield return point;
                    for (int j = i + 1; j < spheres.Count; j++)
                        foreach (var point in CircleSphere(planeCircle, spheres[j], target)) yield return point;
                }
                for (int j = i + 1; j < spheres.Count; j++)
                {
                    if (!SphereSphereCircle(sphere, spheres[j], out var circle)) continue;
                    foreach (var point in CircleNearest(circle, target)) yield return point;
                    for (int k = j + 1; k < spheres.Count; k++)
                        foreach (var point in CircleSphere(circle, spheres[k], target)) yield return point;
                }
            }
        }

        private static bool SpherePlaneCircle(Sphere sphere, Vec planePoint, Vec normal, out Circle circle)
        {
            circle = default;
            double offset = (sphere.Center - planePoint).Dot(normal);
            double radiusSquared = sphere.Radius * sphere.Radius - offset * offset;
            if (radiusSquared < -1e-10 * Math.Max(1, sphere.Radius * sphere.Radius)) return false;
            circle = new Circle(sphere.Center - normal * offset, normal, Math.Sqrt(Math.Max(0, radiusSquared)));
            return true;
        }

        private static bool SphereSphereCircle(Sphere a, Sphere b, out Circle circle)
        {
            circle = default;
            var delta = b.Center - a.Center;
            double distance = delta.Length;
            if (distance <= 1e-12 || distance > a.Radius + b.Radius + 1e-9 ||
                distance < Math.Abs(a.Radius - b.Radius) - 1e-9) return false;
            var normal = delta / distance;
            double along = (a.Radius * a.Radius - b.Radius * b.Radius + distance * distance) / (2 * distance);
            double radiusSquared = a.Radius * a.Radius - along * along;
            if (radiusSquared < -1e-10 * Math.Max(1, a.Radius * a.Radius)) return false;
            circle = new Circle(a.Center + normal * along, normal, Math.Sqrt(Math.Max(0, radiusSquared)));
            return true;
        }

        private static IEnumerable<Vec> CircleNearest(Circle circle, Vec target)
        {
            if (circle.Radius <= 1e-12) { yield return circle.Center; yield break; }
            var delta = target - circle.Center;
            var radial = delta - circle.Normal * delta.Dot(circle.Normal);
            if (radial.Length > 1e-12) { yield return circle.Center + radial * (circle.Radius / radial.Length); yield break; }
            var x = Perpendicular(circle.Normal);
            var y = circle.Normal.Cross(x);
            yield return circle.Center + x * circle.Radius;
            yield return circle.Center - x * circle.Radius;
            yield return circle.Center + y * circle.Radius;
            yield return circle.Center - y * circle.Radius;
        }

        private static IEnumerable<Vec> CircleSphere(Circle circle, Sphere sphere, Vec target)
        {
            var delta = sphere.Center - circle.Center;
            double perpendicular = delta.Dot(circle.Normal);
            var projected = delta - circle.Normal * perpendicular;
            double distance = projected.Length;
            double alongNumerator = circle.Radius * circle.Radius + delta.Dot(delta) - sphere.Radius * sphere.Radius;
            if (distance <= 1e-12)
            {
                if (Math.Abs(alongNumerator) <= 1e-9 * Math.Max(1, sphere.Radius * sphere.Radius))
                    foreach (var point in CircleNearest(circle, target)) yield return point;
                yield break;
            }
            double along = alongNumerator / (2 * distance);
            double remaining = circle.Radius * circle.Radius - along * along;
            if (remaining < -1e-10 * Math.Max(1, circle.Radius * circle.Radius)) yield break;
            var direction = projected / distance;
            var basePoint = circle.Center + direction * along;
            var side = circle.Normal.Cross(direction) * Math.Sqrt(Math.Max(0, remaining));
            yield return basePoint + side;
            if (side.Length > 1e-12) yield return basePoint - side;
        }

        private static Vec Perpendicular(Vec normal)
        {
            var axis = Math.Abs(normal.X) <= Math.Abs(normal.Y) && Math.Abs(normal.X) <= Math.Abs(normal.Z)
                ? new Vec(1, 0, 0) : Math.Abs(normal.Y) <= Math.Abs(normal.Z) ? new Vec(0, 1, 0) : new Vec(0, 0, 1);
            var perpendicular = normal.Cross(axis);
            return perpendicular / perpendicular.Length;
        }

        private readonly struct Sphere
        {
            internal readonly Vec Center;
            internal readonly double Radius;
            internal Sphere(Vec center, double radius) { Center = center; Radius = radius; }
        }
        private readonly struct Circle
        {
            internal readonly Vec Center, Normal;
            internal readonly double Radius;
            internal Circle(Vec center, Vec normal, double radius) { Center = center; Normal = normal; Radius = radius; }
        }

        private static bool Anchors(BridgeGraph work, string targetId, JObject p, BridgeNode hint, double snapTol, bool pointSupport,
            List<string> added, GrammarRuleResult result, out List<BridgeNode[]> triples)
        {
            triples = new List<BridgeNode[]>();
            if (p["points"] != null)
            {
                var points = p["points"] as JArray;
                if (points == null || points.Count != 3)
                    return Fail(result, "Advanced params points must contain exactly 3 anchor points; extra points are not ignored.");
                var requested = new List<BridgeNode>();
                foreach (var token in points)
                {
                    if (!Point(token, out var point)) return Fail(result, "Each anchor point must contain exactly 3 finite coordinates [x,y,z].");
                    requested.Add(point);
                }
                var resolved = new List<BridgeNode>();
                foreach (var point in requested.OrderBy(n => n.X).ThenBy(n => n.Y).ThenBy(n => n.Z))
                {
                    var nearest = work.Nodes.Select(n => new { Node = n, Distance = (Vec.Of(n) - Vec.Of(point)).Length })
                        .Where(x => x.Distance <= snapTol).OrderBy(x => x.Distance).ThenBy(x => x.Node.Id, StringComparer.Ordinal).FirstOrDefault();
                    var node = nearest?.Node;
                    if (node == null)
                    {
                        node = new BridgeNode { Id = NextId(work.Nodes.Select(n => n.Id), pointSupport ? "SUP" : "P", work.Nodes.Count), X = point.X, Y = point.Y, Z = point.Z,
                            IsSupport = pointSupport ? (bool?)true : null };
                        work.Nodes.Add(node);
                        added.Add(node.Id);
                    }
                    resolved.Add(node);
                }
                if (resolved.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != 3)
                    return Fail(result, "The 3 points resolve to fewer than 3 distinct anchors after snapping; choose distinct points or reduce snapTol.");
                triples.Add(Sort(resolved));
                return true;
            }
            if (p["corners"] != null)
            {
                var corners = p["corners"] as JArray;
                if (corners == null || corners.Count != 3 || corners.Any(t => t.Type != JTokenType.String))
                    return Fail(result, "corners must contain exactly 3 distinct existing node IDs.");
                return NodeIds(work, corners.Select(t => t.Value<string>()).ToArray(), result, triples);
            }
            var tokens = (targetId ?? "").Split(new[] { ',', ' ', ';', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 3)
                return NodeIds(work, tokens, result, triples);
            var member = work.Members.FirstOrDefault(m => m.Id == targetId);
            if (member != null)
            {
                var a = work.Nodes.FirstOrDefault(n => n.Id == member.From);
                var b = work.Nodes.FirstOrDefault(n => n.Id == member.To);
                if (a == null || b == null || a.Id == b.Id) return Fail(result, "The target member must have 2 distinct, existing endpoints.");
                bool Edge(string x, string y) => work.Members.Any(m => (m.From == x && m.To == y) || (m.From == y && m.To == x));
                var candidates = work.Nodes.Where(n => n.Id != a.Id && n.Id != b.Id && Edge(a.Id, n.Id) && Edge(b.Id, n.Id));
                if (p["apex"] != null)
                {
                    if (p["apex"].Type != JTokenType.String) return Fail(result, "apex must be an existing node ID adjacent to both member endpoints.");
                    candidates = candidates.Where(n => n.Id == p["apex"].Value<string>());
                }
                foreach (var c in candidates.OrderBy(n => n.Id, StringComparer.Ordinal)) triples.Add(Sort(new[] { a, b, c }));
                if (triples.Count == 0)
                    return Fail(result, "The target member has no closed adjacent triangle; supply three anchor NodeIDs or advanced params corners instead.");
                result.Warnings.Add("Legacy member Target selected anchor triangles. Use NodeIDs for three explicit anchors and P for the approximate new-node location.");
                return true;
            }
            if (hint != null && work.Nodes.Count >= 3)
            {
                triples.Add(Sort(work.Nodes.OrderBy(n => (Vec.Of(n) - Vec.Of(hint)).Length).ThenBy(n => n.Id, StringComparer.Ordinal).Take(3)));
                result.Warnings.Add("No explicit anchors supplied; using the 3 existing nodes nearest the target point. Supply three NodeIDs to fix the anchors.");
                return true;
            }
            return Fail(result, "Supply three anchor NodeIDs, advanced params corners or points, or an EdgeID with an adjacent triangle.");
        }

        private static bool NodeIds(BridgeGraph work, string[] ids, GrammarRuleResult result, List<BridgeNode[]> triples)
        {
            if (ids.Length != 3 || ids.Distinct(StringComparer.Ordinal).Count() != 3)
                return Fail(result, "Exactly 3 distinct anchor node IDs are required.");
            var nodes = ids.Select(id => work.Nodes.FirstOrDefault(n => n.Id == id)).ToArray();
            if (nodes.Any(n => n == null)) return Fail(result, "One or more anchor node IDs do not exist in the graph.");
            triples.Add(Sort(nodes));
            return true;
        }

        internal static bool Inventory(BridgeGraph graph, List<StockItem> stock, GrammarRuleResult result, out List<LengthGroup> groups, int requiredPieces = 3)
            => Inventory(graph, stock, result, out groups, out _, requiredPieces, true);

        internal static bool Inventory(BridgeGraph graph, List<StockItem> stock, GrammarRuleResult result,
            out List<LengthGroup> groups, out StockCutLedger ledger, int requiredPieces = 3, bool allowCutting = true)
        {
            groups = new List<LengthGroup>();
            ledger = null;
            var recorded = graph.Members.Where(m => !string.IsNullOrWhiteSpace(m.AssignedStockId) ||
                !string.IsNullOrWhiteSpace(m.AssignedStockPieceId)).ToList();
            try
            {
                ledger = new StockCutLedger(stock, recorded.Where(m => !string.IsNullOrWhiteSpace(m.AssignedStockPieceId)), requiredPieces);
                if (!ledger.Valid)
                {
                    // Inventory reductions may remove a numbered parent piece.
                    // Repack only that repairable case; overlaps and contradictory
                    // legacy claims remain errors rather than silently changing meaning.
                    if (!ledger.Issues.All(issue => issue.Kind == "missingPiece"))
                        return Fail(result, "Recorded stock cut plan is invalid: " + string.Join(" ", ledger.Errors));
                    string StockId(BridgeMember member) => !string.IsNullOrWhiteSpace(member.AssignedStockId)
                        ? member.AssignedStockId : member.AssignedStockPieceId.Substring(0, member.AssignedStockPieceId.LastIndexOf('#'));
                    var repair = StockCutPlanner.Plan(recorded, stock,
                        (member, item) => StockId(member) == (string.IsNullOrWhiteSpace(item.Id) ? "stock" : item.Id));
                    if (!repair.Complete)
                        return Fail(result, "Reduced inventory cannot currently repack all recorded members into continuous cut lengths. " + string.Join(" ", repair.Warnings));
                    repair.ApplyTo(graph.Members);
                    result.Remarks.Add("Recorded stock cuts were repacked after the inventory quantity changed; original material types were retained. Zero saw kerf is assumed.");
                    ledger = new StockCutLedger(stock, recorded, requiredPieces);
                }
                var legacy = recorded.Where(m => string.IsNullOrWhiteSpace(m.AssignedStockPieceId)).ToList();
                if (legacy.Count > 0)
                {
                    var legacyPlan = ledger.TryAllocateMany(legacy,
                        (member, item) => member.AssignedStockId == (string.IsNullOrWhiteSpace(item.Id) ? "stock" : item.Id));
                    if (!legacyPlan.Complete)
                        return Fail(result, "Insufficient inventory to reserve the recorded legacy stock assignments; no new cuts were allocated.");
                }
            }
            catch (Exception ex) { return Fail(result, "Stock cut inventory: " + ex.Message); }
            var unassigned = graph.Members.Where(m => string.IsNullOrWhiteSpace(m.AssignedStockId) && string.IsNullOrWhiteSpace(m.AssignedStockPieceId))
                .Select(m => m.Id).ToList();
            if (unassigned.Count > 0)
                result.Warnings.Add($"Inventory scope: reserved existing recorded assignments only; {unassigned.Count} unassigned existing member(s) do not reserve stock. " +
                    $"Unassigned member IDs: {string.Join(", ", unassigned.Take(12))}{(unassigned.Count > 12 ? ", ..." : "")}. " +
                    "This result does not establish inventory feasibility for the whole graph.");
            var available = ledger.FreeSegments.Where(segment => allowCutting ||
                (Math.Abs(segment.Start) <= 1e-8 && Math.Abs(segment.Length - segment.Stock.Length) <= 1e-8))
                .Select(segment => new Slot { StockId = segment.StockId, PieceId = segment.PieceId,
                    Length = segment.Length, Start = segment.Start, SegmentStart = segment.Start, Index = PieceIndex(segment.PieceId) }).ToList();
            if (available.Count < (allowCutting ? 1 : requiredPieces))
                return Fail(result, allowCutting
                    ? "Insufficient inventory: no continuous free stock or reusable offcut remains after recorded cuts are reserved."
                    : $"Insufficient inventory: need {requiredPieces} distinct unused full-length pieces; {available.Count} remain after existing cuts are reserved.");
            groups = available.GroupBy(s => s.Length).OrderBy(g => g.Key)
                .Select(g => new LengthGroup { Length = g.Key, Pieces = g.OrderBy(s => s.StockId, StringComparer.Ordinal).ThenBy(s => s.Index).Take(requiredPieces).ToList() }).ToList();
            if (allowCutting)
            {
                // A complete re-pack can coalesce fragmented free intervals.
                // Original lengths are optimistic geometric reach bounds only;
                // PlanCuts verifies the actual shared capacity at every point.
                foreach (var item in stock.Where(item => item.Count > 0))
                    if (!groups.Any(group => Math.Abs(group.Length - item.Length) <= 1e-10))
                        groups.Add(new LengthGroup { Length = item.Length, Pieces = new List<Slot>() });
                groups = groups.OrderBy(group => group.Length).ToList();
            }
            return true;
        }

        private static int Compare(Candidate a, Candidate b)
        {
            int c = a.Score?.CompareTo(b.Score) ?? 0;
            if (c == 0) c = CompareNumber(a.Distance, b.Distance);
            if (c == 0) c = CompareNumber(a.Waste, b.Waste);
            if (c == 0) c = CompareNumber(a.TotalLength, b.TotalLength);
            if (c == 0) c = a.Position.X.CompareTo(b.Position.X);
            if (c == 0) c = a.Position.Y.CompareTo(b.Position.Y);
            if (c == 0) c = a.Position.Z.CompareTo(b.Position.Z);
            for (int index = 0; c == 0 && index < 3; index++) c = StringComparer.Ordinal.Compare(a.Anchors[index].Id, b.Anchors[index].Id);
            for (int index = 0; c == 0 && index < 3; index++) c = StringComparer.Ordinal.Compare(a.Slots[index].PieceId, b.Slots[index].PieceId);
            return c;
        }
        private static int CompareNumber(double a, double b) => Math.Abs(a - b) <= 1e-10 + 1e-14 * Math.Max(Math.Abs(a), Math.Abs(b)) ? 0 : a.CompareTo(b);
        private static bool CanMeet(double a, double b, double distance) => Math.Abs(a - b) <= distance + 1e-9 && distance <= a + b + 1e-9;
        private static BridgeNode[] Sort(IEnumerable<BridgeNode> nodes) => nodes.OrderBy(n => n.Id, StringComparer.Ordinal).ToArray();
        private static GrammarRuleResult Refuse(GrammarRuleResult result, string warning) { result.Warnings.Add(warning); return result; }
        private static bool Fail(GrammarRuleResult result, string warning) { result.Warnings.Add(warning); return false; }
        private static string Format(double number) => number.ToString("G8", CultureInfo.InvariantCulture);
        private static bool Finite(double number) => !double.IsNaN(number) && !double.IsInfinity(number);
        private static string NextId(IEnumerable<string> ids, string prefix, int start)
        {
            var used = new HashSet<string>(ids, StringComparer.Ordinal);
            string id;
            do { id = prefix + (start++).ToString(CultureInfo.InvariantCulture); } while (used.Contains(id));
            return id;
        }
        private static bool Number(JObject p, string key, double fallback, out double value)
        {
            value = fallback;
            var token = p[key];
            if (token == null) return true;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return false;
            value = token.Value<double>();
            return Finite(value);
        }
        private static bool Point(JToken token, out BridgeNode node)
        {
            node = null;
            var coordinates = token as JArray;
            if (coordinates == null || coordinates.Count != 3 || coordinates.Any(t => t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return false;
            var values = coordinates.Select(t => t.Value<double>()).ToArray();
            if (values.Any(v => !Finite(v))) return false;
            node = new BridgeNode { X = values[0], Y = values[1], Z = values[2] };
            return true;
        }
        private static int PieceIndex(string pieceId)
        {
            int separator = pieceId?.LastIndexOf('#') ?? -1;
            return separator >= 0 && int.TryParse(pieceId.Substring(separator + 1), out var index) ? index : 0;
        }
        internal sealed class Slot { public string StockId, PieceId; public double Length, Start, SegmentStart; public int Index; }
        internal sealed class LengthGroup { public double Length; public List<Slot> Pieces; }
        private sealed class Candidate
        {
            public Vec Position;
            public BridgeNode[] Anchors;
            public Slot[] Slots;
            public StockCutPlan Plan;
            public StockPositionSearch Search;
            public ForceScore Score;
            public string ForceReport;
            public double Distance, TotalLength, Height, Waste;
        }
        internal readonly struct Vec
        {
            internal readonly double X, Y, Z;
            internal Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal static Vec Of(BridgeNode n) => new Vec(n.X, n.Y, n.Z);
            internal double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
            internal bool IsFinite => Finite(X) && Finite(Y) && Finite(Z);
            internal double Dot(Vec v) => X * v.X + Y * v.Y + Z * v.Z;
            internal Vec Cross(Vec v) => new Vec(Y * v.Z - Z * v.Y, Z * v.X - X * v.Z, X * v.Y - Y * v.X);
            public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Vec operator *(Vec a, double k) => new Vec(a.X * k, a.Y * k, a.Z * k);
            public static Vec operator /(Vec a, double k) => new Vec(a.X / k, a.Y / k, a.Z / k);
        }
    }
}
