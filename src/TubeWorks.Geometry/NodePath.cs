using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TubeWorks.Geometry
{
    /// <summary>
    /// A node of a node-to-node tube: the point where the two neighbouring straights would meet (for the first and the
    /// last node: the tube end). The bend of an inner node is tangent to both straights, so the tube does not pass through it.
    /// </summary>
    public sealed class TubeNode
    {
        public Vec3 Position;
        /// <summary>Centreline bend radius at this node (not used at the two ends).</summary>
        public double Radius;
        /// <summary>Position when the tube was opened for editing; null for a new node.</summary>
        public Vec3? Original;
        public TubeNode Clone() => new TubeNode { Position = Position, Radius = Radius, Original = Original };
    }

    /// <summary>Bend fitted at one node, in Face Bend terms.</summary>
    public sealed class NodeBend
    {
        public int Node;
        public double Radius, Angle, PlaneRotation, StraightAfter;
    }

    public sealed class NodeLayout
    {
        public Vec3 Origin, Axis;
        public double FirstStraight;
        public List<NodeBend> Bends { get; } = new List<NodeBend>();
        public List<PathPrimitive> Primitives { get; } = new List<PathPrimitive>();
        public double Length => Primitives.Sum(p => p.Length);
    }

    /// <summary>Changes that turn an existing feature chain into the chain of an edited node list.</summary>
    public sealed class NodePlan
    {
        /// <summary>Existing features with new values, in tree order (only those that change).</summary>
        public List<TubeFeatureData> Modify { get; } = new List<TubeFeatureData>();
        /// <summary>New bends, in order; each parent is already in the chain or earlier in this list.</summary>
        public List<TubeFeatureData> Add { get; } = new List<TubeFeatureData>();
        /// <summary>Ids to delete, last feature first.</summary>
        public List<string> Delete { get; } = new List<string>();
    }

    /// <summary>Node-to-node tube: nodes to bends, bends to nodes, and the update of an existing tube.</summary>
    public static class NodePath
    {
        private const double Tol = 1e-7;
        /// <summary>Directions closer than this need no bend.</summary>
        public const double StraightAngle = 1e-6;

        private static string Mm(double m) => (m * 1000).ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Fit the bends. Returns null and a message that names the node when the nodes cannot make a tube.</summary>
        public static NodeLayout Build(IReadOnlyList<TubeNode> nodes, TubeProfile profile, out string error)
        {
            error = null;
            if (nodes.Count < 2) { error = "A tube needs at least 2 nodes."; return null; }
            int n = nodes.Count;
            var dir = new Vec3[n - 1]; var dist = new double[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                dist[i] = nodes[i].Position.DistanceTo(nodes[i + 1].Position);
                if (dist[i] < 1e-6) { error = $"Nodes {i + 1} and {i + 2} are at the same point."; return null; }
                dir[i] = (nodes[i + 1].Position - nodes[i].Position).Normalized();
            }
            // Tangent length (setback) of each bend: R * tan(angle / 2).
            var angle = new double[n]; var back = new double[n];
            for (int i = 1; i < n - 1; i++)
            {
                angle[i] = Math.Atan2(dir[i - 1].Cross(dir[i]).Length, dir[i - 1].Dot(dir[i])); // accurate for small angles
                if (angle[i] < StraightAngle) { angle[i] = 0; continue; }
                if (angle[i] > Math.PI - 1e-4) { error = $"The tube turns straight back at node {i + 1}. A 180° bend needs two nodes, one diameter of the bend apart."; return null; }
                double r = nodes[i].Radius;
                if (!(r > 0)) { error = $"Node {i + 1}: the bend radius must be greater than zero."; return null; }
                if (profile != null && !(r > profile.OuterRadius)) { error = $"Node {i + 1}: bend radius {Mm(r)} mm must be greater than half the outside diameter ({Mm(profile.OuterRadius)} mm)."; return null; }
                back[i] = r * Math.Tan(angle[i] / 2);
            }
            // Straights that run through nodes without a bend are joined.
            var stops = Enumerable.Range(0, n).Where(i => i == 0 || i == n - 1 || angle[i] > 0).ToList();
            var layout = new NodeLayout { Origin = nodes[0].Position, Axis = dir[0] };
            for (int k = 0; k + 1 < stops.Count; k++)
            {
                int a = stops[k], b = stops[k + 1];
                double span = nodes[a].Position.DistanceTo(nodes[b].Position), need = back[a] + back[b], straight = span - need;
                if (straight < -Tol)
                {
                    double tan = (back[a] > 0 ? Math.Tan(angle[a] / 2) : 0) + (back[b] > 0 ? Math.Tan(angle[b] / 2) : 0);
                    error = $"Nodes {a + 1} and {b + 1} are {Mm(span)} mm apart, but their bends need {Mm(need)} mm. Move the nodes apart, or use a radius of {Mm(Math.Floor(span / tan * 1e5) / 1e5)} mm or less at both.";
                    return null;
                }
                straight = straight < Tol ? 0 : straight;
                if (a == 0)
                {
                    if (straight < 1e-5) { error = $"There is no straight before the bend at node {b + 1}. Move node 1 away or use a smaller radius."; return null; }
                    layout.FirstStraight = straight;
                }
                else layout.Bends[layout.Bends.Count - 1].StraightAfter = straight;
                if (b == n - 1) break;
                Vec3 t0 = dir[b - 1], t1 = dir[b];
                var start = new TubeFrame(nodes[b].Position - t0 * back[b], t0);
                layout.Bends.Add(new NodeBend
                {
                    Node = b, Radius = nodes[b].Radius, Angle = angle[b],
                    PlaneRotation = BendMath.PlaneRotationFor(start, t1 - t0 * t1.Dot(t0)),
                });
            }
            // Same construction as the feature chain: each bend starts where the one before it ends.
            layout.Primitives.Add(new StraightPrimitive(layout.Origin, layout.Axis, layout.FirstStraight));
            foreach (var b in layout.Bends)
            {
                var last = layout.Primitives[layout.Primitives.Count - 1];
                layout.Primitives.AddRange(BendMath.BuildBend(new TubeFrame(last.EndPoint, last.EndTangent), b.Radius, b.Angle, b.PlaneRotation, false, b.StraightAfter));
            }
            return layout;
        }

        /// <summary>Nodes of an existing tube. Returns null and a message when a bend has no node (180° and more).</summary>
        public static List<TubeNode> FromPath(TubePath path, out string error)
        {
            error = null;
            var prims = path.Primitives;
            var list = new List<TubeNode> { new TubeNode { Position = prims[0].StartPoint } };
            int bend = 0;
            foreach (var a in prims.OfType<ArcPrimitive>())
            {
                bend++;
                var v = a.TangentIntersection;
                if (!v.HasValue || a.Angle > Math.PI - 1e-4) { error = $"Bend {bend} is {Angles.ToDeg(a.Angle):0.##}°. A bend of 180° or more has no node, so this tube cannot be edited by nodes. Use Edit Bend."; return null; }
                list.Add(new TubeNode { Position = v.Value, Radius = a.Radius });
            }
            list.Add(new TubeNode { Position = prims[prims.Count - 1].EndPoint });
            foreach (var x in list) x.Original = x.Position;
            return list;
        }

        /// <summary>
        /// Update plan for an existing chain (tree order: Base Tube, then bends and straight extensions, all from its end).
        /// Existing features are kept and get new values; bends are added or deleted at the end of the chain only.
        /// Straight Extension features keep their length when there is room, and are shortened in proportion when not.
        /// </summary>
        public static NodePlan Plan(IReadOnlyList<FeatureSolution> chain, NodeLayout layout, TubeProfile profile, out string error)
        {
            error = null;
            if (chain.Count == 0 || chain[0].Data.Kind != TubeFeatureKind.BaseTube) { error = "Node editing needs a tube that starts with a Base Tube feature."; return null; }
            if (chain.Any(f => f.Data.ParentEnd == ParentEnd.Start && !f.Data.IsRoot)) { error = "This tube also continues from the start of its Base Tube. Node editing works only on tubes built from the end."; return null; }

            // Groups: the Base Tube or a bend, with the straight extensions that follow it.
            var groups = new List<List<FeatureSolution>>();
            foreach (var f in chain)
                if (f.Data.Kind == TubeFeatureKind.Straight) groups[groups.Count - 1].Add(f); else groups.Add(new List<FeatureSolution> { f });

            var plan = new NodePlan();
            int keep = Math.Min(groups.Count, layout.Bends.Count + 1);
            for (int g = groups.Count - 1; g >= keep; g--)
                for (int i = groups[g].Count - 1; i >= 0; i--) plan.Delete.Add(groups[g][i].Data.Id);

            for (int g = 0; g < keep; g++)
            {
                var head = groups[g][0].Data.Clone();
                double total = g == 0 ? layout.FirstStraight : layout.Bends[g - 1].StraightAfter;
                double own = g == 0 ? head.Length : head.StraightAfter;
                var ext = groups[g].Skip(1).Select(f => f.CentrelineLength).ToList();
                double sum = ext.Sum(), min = g == 0 ? 1e-5 : 0, factor = 1;
                if (ext.Count > 0 && total < 1e-5 * (ext.Count + 1)) { error = $"There is no room for the feature '{groups[g][1].FeatureName}'. Delete it first, or move the nodes apart."; return null; }
                double newOwn = total - sum;
                if (newOwn < min) { factor = total / (sum + own); newOwn = own * factor; }
                if (g == 0)
                {
                    head.Origin = layout.Origin; head.Axis = layout.Axis; head.Length = newOwn;
                    head.OuterDiameter = profile.OuterDiameter; head.WallThickness = profile.WallThickness;
                }
                else
                {
                    var b = layout.Bends[g - 1];
                    head.BendRadius = b.Radius; head.BendAngle = b.Angle; head.PlaneRotation = b.PlaneRotation; head.ReverseDirection = false; head.StraightAfter = newOwn;
                }
                AddIfChanged(plan, groups[g][0].Data, head);
                for (int i = 0; i < ext.Count; i++)
                {
                    var d = groups[g][i + 1].Data.Clone();
                    d.EndCondition = StraightEndCondition.Blind; d.Length = ext[i] * factor;
                    AddIfChanged(plan, groups[g][i + 1].Data, d);
                }
            }

            string parent = groups[keep - 1][groups[keep - 1].Count - 1].Data.Id;
            foreach (var b in layout.Bends.Skip(keep - 1))
            {
                var d = BendData(b, parent, chain[0].Data.Merge);
                plan.Add.Add(d);
                parent = d.Id;
            }
            return plan;
        }

        /// <summary>Features of a new node-to-node tube: the Base Tube, then one bend per bent node.</summary>
        public static List<TubeFeatureData> NewFeatures(NodeLayout layout, TubeProfile profile)
        {
            var list = new List<TubeFeatureData>
            {
                new TubeFeatureData
                {
                    Kind = TubeFeatureKind.BaseTube, OuterDiameter = profile.OuterDiameter, WallThickness = profile.WallThickness,
                    Origin = layout.Origin, Axis = layout.Axis, Length = layout.FirstStraight,
                },
            };
            foreach (var b in layout.Bends) list.Add(BendData(b, list[list.Count - 1].Id, true));
            return list;
        }

        private static TubeFeatureData BendData(NodeBend b, string parent, bool merge) => new TubeFeatureData
        {
            Kind = TubeFeatureKind.Bend, ParentId = parent, BendRadius = b.Radius, BendAngle = b.Angle, PlaneRotation = b.PlaneRotation, StraightAfter = b.StraightAfter, Merge = merge,
        };

        private static void AddIfChanged(NodePlan p, TubeFeatureData before, TubeFeatureData after)
        {
            bool Same(double a, double b) => Math.Abs(a - b) <= 1e-10;
            if (Same(before.Length, after.Length) && Same(before.BendRadius, after.BendRadius) && Same(before.BendAngle, after.BendAngle)
                && Same(Angles.WrapPi(before.PlaneRotation + (before.ReverseDirection ? Math.PI : 0) - after.PlaneRotation), 0) && Same(before.StraightAfter, after.StraightAfter)
                && Same(before.OuterDiameter, after.OuterDiameter) && Same(before.WallThickness, after.WallThickness)
                && before.Origin.AlmostEquals(after.Origin, 1e-10) && before.Axis.Normalized().AlmostEquals(after.Axis.Normalized(), 1e-10)
                && before.EndCondition == after.EndCondition) return;
            p.Modify.Add(after);
        }

        /// <summary>
        /// Shared nodes: move every node of <paramref name="other"/> that lies where an edited node was. Returns true when a node moved.
        /// </summary>
        public static bool MoveShared(IReadOnlyList<TubeNode> edited, IReadOnlyList<TubeNode> other, double tol = 1e-6)
        {
            bool any = false;
            foreach (var o in other)
            {
                Vec3 at = o.Original ?? o.Position;
                var e = edited.FirstOrDefault(x => x.Original.HasValue && x.Original.Value.AlmostEquals(at, tol));
                if (e == null || e.Position.AlmostEquals(at, 1e-10)) continue;
                o.Position = e.Position; any = true;
            }
            return any;
        }

        /// <summary>Order loose line segments (a sketch) into one open polyline. Returns null and a message for a branch, a gap or a closed loop.</summary>
        public static List<Vec3> OrderPolyline(IReadOnlyList<(Vec3 a, Vec3 b)> lines, out string error, double tol = 1e-6)
        {
            error = null;
            if (lines.Count == 0) { error = "The sketch has no lines."; return null; }
            var pts = new List<Vec3>(); var links = new List<List<int>>();
            int Index(Vec3 p)
            {
                int i = pts.FindIndex(q => q.AlmostEquals(p, tol));
                if (i < 0) { pts.Add(p); links.Add(new List<int>()); i = pts.Count - 1; }
                return i;
            }
            foreach (var (a, b) in lines) { int i = Index(a), j = Index(b); if (i != j) { links[i].Add(j); links[j].Add(i); } }
            if (links.Any(l => l.Count > 2)) { error = "The sketch branches. Click the points of one tube in order instead."; return null; }
            var ends = Enumerable.Range(0, pts.Count).Where(i => links[i].Count == 1).ToList();
            if (ends.Count == 0) { error = "The sketch is a closed loop. A tube needs two ends."; return null; }
            if (ends.Count > 2) { error = "The sketch has more than one separate line chain. Click the points of one tube in order instead."; return null; }
            // Start at the end that belongs to the line drawn first.
            var order = new List<Vec3>();
            int prev = -1, cur = ends.Min();
            while (cur >= 0) { order.Add(pts[cur]); int next = links[cur].Where(k => k != prev).DefaultIfEmpty(-1).First(); prev = cur; cur = next; }
            return order;
        }

        /// <summary>
        /// Read nodes from text, one per line: X Y Z and optionally the bend radius, in millimetres, separated by commas,
        /// semicolons, tabs or spaces ('.' is the decimal separator). Lines without three numbers, such as a heading, are skipped at the top only.
        /// </summary>
        public static List<TubeNode> Parse(string text, double defaultRadius)
        {
            var list = new List<TubeNode>();
            int row = 0;
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                row++;
                if (raw.Trim().Length == 0) continue;
                var cells = raw.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var v = new List<double>();
                foreach (var c in cells) { if (!double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) break; v.Add(d); }
                if (v.Count != cells.Length || v.Count < 3 || v.Count > 4)
                {
                    if (list.Count == 0 && v.Count == 0) continue;
                    throw new FormatException($"Line {row}: '{raw.Trim()}' is not X, Y, Z (and optionally the radius) in mm.");
                }
                list.Add(new TubeNode { Position = new Vec3(v[0], v[1], v[2]) / 1000, Radius = v.Count == 4 && v[3] > 0 ? v[3] / 1000 : defaultRadius });
            }
            return list;
        }
    }
}
