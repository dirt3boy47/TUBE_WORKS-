using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TubeWorks.Geometry
{
    /// <summary>A tube that another tube end is coped to.</summary>
    public sealed class NotchTarget
    {
        public string RootId;
        public TubeProfile Profile;
        /// <summary>Only the part of the target near the notched end.</summary>
        public List<PathPrimitive> Primitives = new List<PathPrimitive>();
    }

    /// <summary>
    /// The cut of one tube end. Positions along the tube are measured from the node point on the centreline:
    /// negative = towards the tube, positive = beyond the end.
    /// </summary>
    public sealed class NotchJoint
    {
        public TubeFeatureData Data;
        public TubeProfile Profile;
        /// <summary>End point on the centreline and the direction out of the tube.</summary>
        public Vec3 Point, Tangent;
        /// <summary>Length of the last straight.</summary>
        public double Straight;
        public double Gap;
        public bool IsMitre;
        /// <summary>Normal of the mitre plane, towards the kept side of this tube.</summary>
        public Vec3 PlaneNormal;
        /// <summary>Length that a mitre needs beyond the node point. 0 for a cope.</summary>
        public double Extension;
        public List<NotchTarget> Targets = new List<NotchTarget>();
        /// <summary>Angle between this tube and the tube it meets, 0 to 90° for a cope; the corner angle for a mitre.</summary>
        public double AngleDeg;
        /// <summary>Direction of the tube it meets, square to this tube (unit); used as line A of a straight tube.</summary>
        public Vec3 Side;
        /// <summary>True when part of the tube wall does not touch the target (this tube is wider, or off centre).</summary>
        public bool Overhangs;

        /// <summary>
        /// Where a line along the tube, at offset <paramref name="u"/> from the centreline, is cut. Null when it is not cut.
        /// Exact for straight targets; for a bend found by stepping and bisection (to 1e-9 m).
        /// </summary>
        public double? CutAt(Vec3 u)
        {
            if (IsMitre) return (Gap / 2 - PlaneNormal.Dot(u)) / PlaneNormal.Dot(Tangent);
            double? first = null;
            foreach (var t in Targets)
                foreach (var p in t.Primitives)
                {
                    var hit = Entry(p, t.Profile.OuterRadius + Gap, Point + u);
                    if (hit.HasValue && (first == null || hit < first)) first = hit;
                }
            return first;
        }

        /// <summary>Change of the tube volume by this cut (negative = material removed), integrated over the wall section.</summary>
        public double VolumeChange()
        {
            const int nr = 8, na = 360;
            var f = new TubeFrame(Point, Tangent);
            double sum = 0, dr = (Profile.OuterRadius - Profile.InnerRadius) / nr;
            for (int i = 0; i < nr; i++)
                for (int k = 0; k < na; k++)
                {
                    double r = Profile.InnerRadius + (i + 0.5) * dr, a = 2 * Math.PI * (k + 0.5) / na;
                    sum += (CutAt((f.ReferenceX * Math.Cos(a) + f.ReferenceY * Math.Sin(a)) * r) ?? 0) * r * dr * 2 * Math.PI / na;
                }
            return sum;
        }

        private double? Entry(PathPrimitive p, double radius, Vec3 o)
        {
            double from = -Straight, a, b;
            if (p is StraightPrimitive s)
            {
                // Line against a finite solid cylinder.
                Vec3 d = o - s.StartPoint; double dv = d.Dot(s.Direction), tv = Tangent.Dot(s.Direction);
                Vec3 dp = d - s.Direction * dv, tp = Tangent - s.Direction * tv;
                double A = tp.Dot(tp), B = dp.Dot(tp), C = dp.Dot(dp) - radius * radius;
                a = double.NegativeInfinity; b = double.PositiveInfinity;
                if (A < 1e-14) { if (C > 0) return null; }
                else { double q = B * B - A * C; if (q <= 0) return null; q = Math.Sqrt(q); a = (-B - q) / A; b = (-B + q) / A; }
                if (Math.Abs(tv) < 1e-14) { if (dv < 0 || dv > s.Length) return null; }
                else { double e = -dv / tv, f = (s.Length - dv) / tv; a = Math.Max(a, Math.Min(e, f)); b = Math.Min(b, Math.Max(e, f)); }
                a = Math.Max(a, from); b = Math.Min(b, 0);
                if (b - a < 1e-12 || (a + b) / 2 < from / 2) return null; // the second case is a joint at the other end of this straight
                return a;
            }
            // Bend: walk back from the end; the part nearest to the end counts.
            var arc = (ArcPrimitive)p;
            bool In(double x) => InsideArc(arc, radius, o + Tangent * x);
            double step = radius / 80, lo = Math.Max(from / 2, -20 * (radius + Profile.OuterRadius));
            double? best = null; bool was = In(0);
            if (was) best = 0;
            for (double x = 0; x > lo; x -= step)
            {
                double y = Math.Max(lo, x - step); bool now = In(y);
                if (now) best = y;
                else if (was) { double i = x, k = y; for (int n = 0; n < 40; n++) { double m = (i + k) / 2; if (In(m)) i = m; else k = m; } best = i; break; }
                was = now;
            }
            return best;
        }

        private static bool InsideArc(ArcPrimitive a, double radius, Vec3 p)
        {
            Vec3 v = p - a.Center; double h = v.Dot(a.PlaneNormal); Vec3 q = v - a.PlaneNormal * h;
            double ang = Math.Atan2(q.Dot(a.StartTangent), q.Dot(-a.BendDirection));
            if (ang < -1e-9) ang += 2 * Math.PI;
            double dr = q.Length - a.Radius;
            return ang <= a.Angle + 1e-9 && dr * dr + h * h < radius * radius;
        }
    }

    /// <summary>A joint that Tube Notch proposes, or a place where tubes meet that it cannot notch.</summary>
    public sealed class NotchProposal
    {
        /// <summary>One feature for a cope, two for a mitre; empty when <see cref="Problem"/> is set.</summary>
        public List<TubeFeatureData> Features = new List<TubeFeatureData>();
        public string Text;
        public string Problem;
    }

    public static class NotchSolver
    {
        public const double Meet = 1e-4;

        private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>End point and outward direction of a tube path.</summary>
        public static TubeFrame EndOf(TubePath p, ParentEnd e) => e == ParentEnd.Start
            ? new TubeFrame(p.Primitives[0].StartPoint, -p.Primitives[0].StartTangent)
            : new TubeFrame(p.Primitives[p.Primitives.Count - 1].EndPoint, p.Primitives[p.Primitives.Count - 1].EndTangent);

        private static double LastStraight(TubePath p, ParentEnd e)
        {
            var list = e == ParentEnd.Start ? p.Primitives : Enumerable.Reverse(p.Primitives).ToList();
            return list.TakeWhile(x => x is StraightPrimitive).Sum(x => x.Length);
        }

        private static double Distance(PathPrimitive p, Vec3 q, out Vec3 dir)
        {
            if (p is StraightPrimitive s)
            {
                double x = Math.Max(0, Math.Min(s.Length, (q - s.StartPoint).Dot(s.Direction)));
                dir = s.Direction; return q.DistanceTo(s.PointAt(x));
            }
            var a = (ArcPrimitive)p; Vec3 v = q - a.Center; v = v - a.PlaneNormal * v.Dot(a.PlaneNormal);
            double ang = Math.Atan2(v.Dot(a.StartTangent), v.Dot(-a.BendDirection)); if (ang < 0) ang += 2 * Math.PI;
            if (ang > a.Angle) ang = ang - a.Angle < 2 * Math.PI - ang ? a.Angle : 0;
            dir = a.TangentAtAngle(ang); return q.DistanceTo(a.PointAtAngle(ang));
        }

        private static double Distance(TubePath p, Vec3 q, out Vec3 dir)
        {
            double best = double.MaxValue; dir = Vec3.UnitX;
            foreach (var x in p.Primitives) { double d = Distance(x, q, out Vec3 t); if (d < best) { best = d; dir = t; } }
            return best;
        }

        /// <summary>Compute the cut of one notch feature from the tubes. Returns null and a message when the tubes do not meet (any more).</summary>
        public static NotchJoint Solve(ChainResult raw, TubeFeatureData d, out string error)
        {
            error = null;
            var path = raw.Paths.FirstOrDefault(p => p.RootId == d.ParentId);
            if (path == null) { error = "the notched tube was not found or has an error."; return null; }
            var end = EndOf(path, d.ParentEnd);
            var j = new NotchJoint { Data = d, Profile = path.Profile, Point = end.Origin, Tangent = end.Tangent, Straight = LastStraight(path, d.ParentEnd), Gap = d.Length };
            if (j.Straight < 1e-6) { error = "the tube ends in a bend. Add a straight at this end first."; return null; }
            double ro = path.Profile.OuterRadius;

            if (!string.IsNullOrEmpty(d.MitreWith))
            {
                var other = raw.Paths.FirstOrDefault(p => p.RootId == d.MitreWith);
                if (other == null) { error = "the other tube of the mitre was not found or has an error."; return null; }
                var oe = new[] { EndOf(other, ParentEnd.Start), EndOf(other, ParentEnd.End) }.OrderBy(x => x.Origin.DistanceTo(j.Point)).First();
                if (oe.Origin.DistanceTo(j.Point) > Meet) { error = "the two tube ends do not meet any more. Move the node back, or run Tube Notch again."; return null; }
                double corner = Angles.ToDeg(j.Tangent.AngleTo(oe.Tangent)); // 180 = one straight line
                if (corner > 179.9) { error = "the tubes are in one line. Cut both ends square; no mitre is needed."; return null; }
                if (corner < 20) { error = $"the corner is only {N(corner)}°. A mitre this sharp is not practical."; return null; }
                j.IsMitre = true; j.AngleDeg = corner;
                j.PlaneNormal = (oe.Tangent - j.Tangent).Normalized();
                Vec3 across = j.PlaneNormal - j.Tangent * j.PlaneNormal.Dot(j.Tangent);
                j.Side = across.Normalized();
                j.Extension = Math.Max(0, (j.Gap / 2 - ro * across.Length) / j.PlaneNormal.Dot(j.Tangent)) + 0;
                double deepest = ro * across.Length / -j.PlaneNormal.Dot(j.Tangent);
                if (deepest > j.Straight - 1e-6) { error = "the mitre reaches into the bend. Make the last straight longer or the radius smaller."; return null; }
                return j;
            }

            double nearest = double.MaxValue;
            foreach (var id in d.BendIds)
            {
                var t = raw.Paths.FirstOrDefault(p => p.RootId == id);
                if (t == null) { error = "a tube that this end is coped to was not found or has an error."; return null; }
                double reach = t.Profile.OuterRadius + j.Gap + ro, back = Math.Min(j.Straight / 2, 20 * reach);
                var target = new NotchTarget { RootId = id, Profile = t.Profile };
                foreach (var p in t.Primitives)
                    if (Enumerable.Range(0, 81).Any(i => Distance(p, j.Point - j.Tangent * (back * i / 80), out Vec3 _) < reach + back / 80)) target.Primitives.Add(p);
                j.Targets.Add(target);
                double dist = Distance(t, j.Point, out Vec3 dir);
                if (dist < nearest)
                {
                    nearest = dist;
                    double a = Angles.ToDeg(j.Tangent.AngleTo(dir)); j.AngleDeg = Math.Min(a, 180 - a);
                    Vec3 side = dir - j.Tangent * dir.Dot(j.Tangent);
                    j.Side = side.Length > 1e-9 ? side.Normalized() : end.ReferenceX;
                }
            }
            if (j.Targets.Count == 0) { error = "no tube is given to cope this end to."; return null; }
            if (j.AngleDeg < 10) { error = $"the tubes meet at only {N(j.AngleDeg)}°. That is too flat for a cope."; return null; }
            int hits = 0, n = 72;
            var fr = new TubeFrame(j.Point, j.Tangent);
            for (int i = 0; i < n; i++)
            {
                double phi = 2 * Math.PI * i / n;
                var s = j.CutAt((fr.ReferenceX * Math.Cos(phi) + fr.ReferenceY * Math.Sin(phi)) * ro * (1 - 1e-9));
                if (!s.HasValue) continue;
                hits++;
                if (s <= -j.Straight + 1e-9) { error = "the notch reaches into the bend. Make the last straight longer."; return null; }
            }
            if (hits == 0) { error = "this tube end does not reach the other tube. Move its end node onto the centreline of the other tube."; return null; }
            j.Overhangs = hits < n;
            return j;
        }

        /// <summary>
        /// Mitred ends need tube beyond the node point. This lengthens the first or last straight of those paths, so that the blank,
        /// the bend marks, the flat pattern and the cost use the length that must really be cut. Features and nodes are not changed.
        /// </summary>
        public static void ExtendBlanks(ChainResult raw, IEnumerable<TubeFeatureData> notches)
        {
            var add = notches.Where(d => !string.IsNullOrEmpty(d.MitreWith)).Select(d => Solve(raw, d, out string _)).Where(j => j != null && j.Extension > 0).ToList();
            foreach (var j in add)
            {
                var p = raw.Paths.First(x => x.RootId == j.Data.ParentId).Primitives;
                int i = j.Data.ParentEnd == ParentEnd.Start ? 0 : p.Count - 1;
                var s = (StraightPrimitive)p[i];
                p[i] = new StraightPrimitive(i == 0 && j.Data.ParentEnd == ParentEnd.Start ? s.StartPoint - s.Direction * j.Extension : s.StartPoint, s.Direction, s.Length + j.Extension) { FeatureId = s.FeatureId };
            }
        }

        /// <summary>
        /// Find where tubes meet. An end on another tube (or on one of its nodes) is coped to it. When several tubes end at one node,
        /// the later ones are also coped to the earlier ones. Two ends that meet alone are mitred; more ends are coped to those two.
        /// </summary>
        public static List<NotchProposal> Find(ChainResult raw, Func<string, string> name, double gap)
        {
            var res = new List<NotchProposal>();
            var tubes = raw.Paths.Where(p => p.RootIsBaseTube).ToList();
            var ends = tubes.SelectMany(p => new[] { (p, e: ParentEnd.Start), (p, e: ParentEnd.End) }).Select(x => (x.p, x.e, at: EndOf(x.p, x.e).Origin)).ToList();
            string End(ParentEnd e) => e == ParentEnd.Start ? "start" : "end";
            var done = new HashSet<int>();
            for (int i = 0; i < ends.Count; i++)
            {
                if (!done.Add(i)) continue;
                var group = new List<int> { i };
                for (int k = i + 1; k < ends.Count; k++) if (!done.Contains(k) && ends[k].at.DistanceTo(ends[i].at) <= Meet) { group.Add(k); done.Add(k); }
                Vec3 at = ends[i].at;
                var through = tubes.Where(t => group.All(g => ends[g].p != t)
                    && (Distance(t, at, out Vec3 _) < t.Profile.OuterRadius || t.Primitives.OfType<ArcPrimitive>().Any(a => a.TangentIntersection.HasValue && a.TangentIntersection.Value.DistanceTo(at) <= Meet))).ToList();
                var before = through.Select(t => t.RootId).ToList();
                int first = 0;
                if (through.Count == 0)
                {
                    if (group.Count < 2) continue;
                    var a = ends[group[0]]; var b = ends[group[1]];
                    if (a.p != b.p)
                    {
                        var pr = new NotchProposal { Text = $"Mitre: {name(a.p.RootId)} ({End(a.e)}) with {name(b.p.RootId)} ({End(b.e)})" };
                        foreach (var (x, y) in new[] { (a, b), (b, a) })
                        {
                            var d = new TubeFeatureData { Kind = TubeFeatureKind.Notch, ParentId = x.p.RootId, ParentEnd = x.e, MitreWith = y.p.RootId, Length = gap };
                            var j = Solve(raw, d, out string err);
                            if (j == null) pr.Problem = err;
                            else if (pr.Features.Count == 0) pr.Text += $", {N(j.AngleDeg)}°";
                            pr.Features.Add(d);
                        }
                        if (pr.Problem != null) pr.Features.Clear();
                        else if (!a.p.Profile.SameAs(b.p.Profile, 1e-6)) pr.Text += " (different tube sizes: the edges will not match)";
                        res.Add(pr);
                    }
                    before.Add(a.p.RootId); if (a.p != b.p) before.Add(b.p.RootId);
                    first = 2;
                }
                foreach (var g in group.Skip(first))
                {
                    var x = ends[g];
                    var d = new TubeFeatureData { Kind = TubeFeatureKind.Notch, ParentId = x.p.RootId, ParentEnd = x.e, Length = gap, BendIds = before.Where(r => r != x.p.RootId).ToList() };
                    var j = Solve(raw, d, out string err);
                    var pr = new NotchProposal { Text = $"Cope: {name(x.p.RootId)} ({End(x.e)}) to {string.Join(", ", d.BendIds.Select(name))}" };
                    if (j == null) pr.Problem = err;
                    else { pr.Text += $", {N(j.AngleDeg)}°" + (j.Overhangs ? " (this tube is wider or off centre: part of its wall does not touch)" : ""); pr.Features.Add(d); }
                    res.Add(pr);
                    if (!before.Contains(x.p.RootId)) before.Add(x.p.RootId);
                }
            }
            return res;
        }
    }
}
