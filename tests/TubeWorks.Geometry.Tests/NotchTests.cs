using System;
using System.Collections.Generic;
using System.Linq;
using TubeWorks.Geometry;
using Xunit;

namespace TubeWorks.Geometry.Tests
{
    public class NotchTests
    {
        static List<TubeFeatureData> Tube(double od, double r, params double[] mm)
        {
            var p = TubeProfile.FromOdWall(od / 1000, 0.002);
            var n = Enumerable.Range(0, mm.Length / 3).Select(i => new TubeNode { Position = new Vec3(mm[3 * i], mm[3 * i + 1], mm[3 * i + 2]) / 1000, Radius = r / 1000 }).ToList();
            var l = NodePath.Build(n, p, out string e); Assert.Null(e);
            return NodePath.NewFeatures(l, p);
        }
        static ChainResult Solve(params List<TubeFeatureData>[] t) =>
            TubeChainSolver.Solve(t.SelectMany(x => x).Select(d => new ChainInput { Data = d, FeatureName = d.Kind.ToString() }).ToList());
        static List<NotchProposal> Find(ChainResult c, double gap = 0) => NotchSolver.Find(c, id => "T" + (c.Paths.FindIndex(p => p.RootId == id) + 1), gap);

        [Fact]
        public void SquareCope_MatchesTheHandFormula()
        {
            var main = Tube(50, 100, -500, 0, 0, 500, 0, 0); var br = Tube(40, 100, 0, 400, 0, 0, 0, 0);
            var c = Solve(main, br); var p = Assert.Single(Find(c)); Assert.Null(p.Problem);
            Assert.Equal("Cope: T2 (end) to T1, 90°", p.Text);
            var j = NotchSolver.Solve(c, p.Features[0], out _); Assert.False(j.Overhangs);
            for (int i = 0; i < 24; i++)
            {
                double phi = i * Math.PI / 12, y = 0.02 * Math.Sin(phi); // y = offset across the main tube
                Assert.Equal(-Math.Sqrt(0.025 * 0.025 - y * y), j.CutAt(Vec3.UnitX * (0.02 * Math.Cos(phi)) + Vec3.UnitZ * y).Value, 12);
            }
        }

        [Fact]
        public void ObliqueCope_MatchesTheHandFormula()
        {
            double a = Math.PI / 4;
            var c = Solve(Tube(50, 100, -500, 0, 0, 500, 0, 0), Tube(40, 100, 400 * Math.Cos(a), 400 * Math.Sin(a), 0, 0, 0, 0));
            var j = NotchSolver.Solve(c, Find(c).Single().Features[0], out _); Assert.Equal(45, j.AngleDeg, 6);
            Vec3 inPlane = new Vec3(Math.Sin(a), -Math.Cos(a), 0);
            for (int i = 0; i < 24; i++)
            {
                double x = 0.02 * Math.Cos(i * Math.PI / 12), y = 0.02 * Math.Sin(i * Math.PI / 12);
                // Point = -s·(cos a, sin a) + x·(sin a, -cos a): its height over the main axis is sqrt(M² - y²).
                double s = -(Math.Sqrt(0.025 * 0.025 - y * y) + x * Math.Cos(a)) / Math.Sin(a);
                Assert.Equal(s, j.CutAt(inPlane * x + Vec3.UnitZ * y).Value, 12);
            }
        }

        [Fact]
        public void Template_WrappedBack_TouchesTheOtherTube_AndIsNotMirrored()
        {
            // Skew angle, so that a mirrored template would not fit.
            var main = Tube(60, 100, -500, 0, 0, 500, 0, 0); var br = Tube(40, 90, 300, 500, 400, 250, 300, 100, 0, 0, 0);
            var c = Solve(main, br); var d = Find(c).Single().Features.Single(); var j = NotchSolver.Solve(c, d, out _);
            var t = CopeTemplate.ForPart(c, new[] { d }, x => x, 0.0001, new List<string>()).Single();
            Assert.Equal(Math.PI * 40.1, t.Wrap, 9); Assert.Contains("inside of bend 1", t.LineA);
            var arc = c.Paths[1].Primitives.OfType<ArcPrimitive>().Last();
            Vec3 a = (arc.Center - arc.EndPoint).Normalized(); Assert.Equal(0, a.Dot(j.Tangent), 9);
            double worst = 0, worstMirror = 0;
            for (int i = 0; i < CopeTemplate.Samples; i++)
            {
                double phi = 2 * Math.PI * t.X(i) / t.Wrap;
                foreach (int m in new[] { 1, -1 })
                {
                    // An observer outside at line A looks along -a with the tube end (tangent) up: right = forward x up.
                    Vec3 right = (-a).Cross(j.Tangent) * m;
                    Vec3 q = j.Point + (a * Math.Cos(phi) + right * Math.Sin(phi)) * 0.02 - j.Tangent * (t.Outer[i] / 1000);
                    double off = Math.Abs(Math.Sqrt(q.Y * q.Y + q.Z * q.Z) - 0.03);
                    if (m == 1) worst = Math.Max(worst, off); else worstMirror = Math.Max(worstMirror, off);
                }
            }
            Assert.True(worst < 1e-9, $"off by {worst}"); Assert.True(worstMirror > 1e-3);
        }

        [Fact]
        public void CopeToABend_LiesOnTheBendSurface()
        {
            var main = Tube(50, 150, -500, 0, 0, 0, 0, 0, 0, 500, 0);
            var arc = Solve(main).Paths[0].Primitives.OfType<ArcPrimitive>().Single(); var mid = arc.PointAtAngle(arc.Angle / 2) * 1000;
            var c = Solve(main, Tube(40, 100, mid.X + 50, mid.Y - 80, 400, mid.X, mid.Y, mid.Z));
            var j = NotchSolver.Solve(c, Find(c).Single().Features[0], out string e); Assert.Null(e);
            var f = new TubeFrame(j.Point, j.Tangent);
            for (int i = 0; i < 36; i++)
            {
                Vec3 u = (f.ReferenceX * Math.Cos(i * Math.PI / 18) + f.ReferenceY * Math.Sin(i * Math.PI / 18)) * 0.02, q = j.Point + u + j.Tangent * j.CutAt(u).Value - arc.Center;
                double h = q.Dot(arc.PlaneNormal), r = (q - arc.PlaneNormal * h).Length - 0.15;
                Assert.Equal(0.025, Math.Sqrt(r * r + h * h), 7);
            }
        }

        [Fact]
        public void TubeEndOnTheNodeOfABend_IsCoped_FromTheInside()
        {
            var c = Solve(Tube(50, 100, -500, 0, 0, 0, 0, 0, 0, 500, 0), Tube(40, 100, -400, 400, 0, 0, 0, 0));
            var p = Find(c).Single(); Assert.Null(p.Problem); Assert.StartsWith("Cope: T2 (end) to T1", p.Text);
        }

        [Fact]
        public void Mitre_BothTubesShareTheCutPlane_AndBlankIsLonger()
        {
            var c = Solve(Tube(40, 100, -400, 0, 0, 0, 0, 0), Tube(40, 100, 0, 0, 0, 0, 400, 0));
            var p = Find(c).Single(); Assert.Equal(2, p.Features.Count); Assert.Equal("Mitre: T1 (end) with T2 (start), 90°", p.Text);
            var j = p.Features.Select(d => NotchSolver.Solve(c, d, out _)).ToList();
            Assert.All(j, x => Assert.Equal(0.02, x.Extension, 12)); // OD/2 · tan(45°)
            var t = CopeTemplate.ForPart(c, p.Features, x => x, 0, new List<string>());
            Assert.All(t, x => { Assert.Equal(40, x.Outer.Max(), 6); Assert.Equal(0, x.Outer.Min(), 6); });
            foreach (var x in j)
                foreach (var u in new[] { x.Side, -x.Side, x.Tangent.Cross(x.Side) })
                { Vec3 q = u * 0.02 + x.Tangent * x.CutAt(u * 0.02).Value; Assert.Equal(q.X, -q.Y, 12); } // the corner plane is y = -x
            NotchSolver.ExtendBlanks(c, p.Features);
            Assert.All(c.Paths, x => Assert.Equal(0.42, x.DevelopedLength, 12));
            Assert.True(c.Paths[0].Primitives[0].StartPoint.AlmostEquals(new Vec3(-0.4, 0, 0), 1e-12)); Assert.True(c.Paths[1].Primitives[0].StartPoint.AlmostEquals(new Vec3(0, -0.02, 0), 1e-12));
        }

        [Fact]
        public void Brace_BothEndsOnOneTube_EachEndGetsItsOwnCut()
        {
            var c = Solve(Tube(40, 80, 0, 0, 0, 500, 0, 0, 500, 500, 0), Tube(30, 80, 200, 0, 0, 500, 300, 0));
            var p = Find(c); Assert.Equal(2, p.Count); Assert.All(p, x => Assert.Null(x.Problem));
            foreach (var x in p) { var t = CopeTemplate.ForPart(c, x.Features, q => q, 0, new List<string>()).Single(); Assert.InRange(t.MaxDepth, 20, 60); }
        }

        [Fact]
        public void Cluster_LaterTubesAreAlsoCopedToEarlierOnes()
        {
            var c = Solve(Tube(50, 100, -500, 0, 0, 500, 0, 0), Tube(40, 100, -300, 300, 0, 0, 0, 0), Tube(40, 100, 300, 300, 0, 0, 0, 0));
            var p = Find(c); Assert.Equal(2, p.Count); Assert.Equal("Cope: T3 (end) to T1, T2, 45°", p[1].Text);
            var j = NotchSolver.Solve(c, p[1].Features[0], out _); var alone = NotchSolver.Solve(c, new TubeFeatureData { ParentId = c.Paths[2].RootId, BendIds = { c.Paths[0].RootId } }, out _);
            Vec3 u = new Vec3(-Math.Sqrt(0.5), Math.Sqrt(0.5), 0) * 0.02; // side towards tube 2
            Assert.True(j.CutAt(u) < alone.CutAt(u) - 1e-4);
        }

        [Fact]
        public void Problems_AreExplained()
        {
            Assert.Empty(Find(Solve(Tube(40, 80, 0, 0, 0, 500, 0, 0), Tube(40, 80, 0, 200, 0, 500, 200, 0))));
            Assert.Contains("one line", Find(Solve(Tube(40, 80, 0, 0, 0, 500, 0, 0), Tube(40, 80, 500, 0, 0, 900, 0, 0))).Single().Problem);
            Assert.Contains("wider", Find(Solve(Tube(30, 80, -500, 0, 0, 500, 0, 0), Tube(40, 80, 0, 300, 0, 0, 0, 0))).Single().Text);
            var a = Tube(40, 80, -500, 0, 0, 500, 0, 0); var b = Tube(30, 80, 0, 300, 0, 0, 0, 0);
            var d = Find(Solve(a, b)).Single().Features[0]; b[0].Origin += new Vec3(0, 0.1, 0);
            Assert.Null(NotchSolver.Solve(Solve(a, b), d, out string e)); Assert.Contains("does not reach", e);
            var d2 = TubeFeatureData.Decode(new TubeFeatureData { Kind = TubeFeatureKind.Notch, MitreWith = "x", ParentEnd = ParentEnd.Start, BendIds = { "q" } }.Encode());
            Assert.Equal("x", d2.MitreWith); Assert.True(d2.IsStateFeature); Assert.Equal("q", d2.BendIds.Single());
        }

        [Fact]
        public void VolumeChange_MatchesClosedForms()
        {
            var c = Solve(Tube(40, 100, -400, 0, 0, 0, 0, 0), Tube(40, 100, 0, 0, 0, 0, 400, 0));
            Assert.Equal(0, NotchSolver.Solve(c, Find(c).Single().Features[0], out _).VolumeChange(), 12); // a mitre adds as much as it removes
            // Cope at 90°: mean of sqrt(M² - r² sin²) over a thin wall, against a fine direct sum.
            var d = Solve(Tube(50, 100, -500, 0, 0, 500, 0, 0), Tube(40, 100, 0, 400, 0, 0, 0, 0)); double v = 0; int n = 20000;
            for (int i = 0; i < n; i++) { double y = 0.019 * Math.Sin(2 * Math.PI * i / n); v -= Math.Sqrt(0.025 * 0.025 - y * y) / n; }
            double area = Math.PI * (0.02 * 0.02 - 0.018 * 0.018), got = NotchSolver.Solve(d, Find(d).Single().Features[0], out _).VolumeChange();
            Assert.InRange(got / (v * area), 0.998, 1.002);
        }

        [Fact]
        public void InsideEdge_TouchesFirst_WhereItsLineIsDeeper()
        {
            // Square cope: at the sides (90° from the main tube axis) the inside of the wall is nearer to the crown of the main tube.
            var c = Solve(Tube(50, 100, -500, 0, 0, 500, 0, 0), Tube(40, 100, 0, 400, 0, 0, 0, 0));
            var t = CopeTemplate.ForPart(c, Find(c).Single().Features, x => x, 0, new List<string>()).Single();
            int side = CopeTemplate.Samples * 3 / 4; // line B
            Assert.Equal(15, t.Outer[side], 6); Assert.Equal(Math.Sqrt(25 * 25 - 18 * 18), t.Inner[side], 6);
            Assert.True(t.Inner[side] > t.Outer[side]);
            Assert.Contains("lies on the white side", CopeTemplate.Html("x", new[] { t }, 0, new string[0]));
        }

        [Fact]
        public void WeldGap_MovesTheCutBack()
        {
            var c = Solve(Tube(50, 100, -500, 0, 0, 500, 0, 0), Tube(40, 100, 0, 400, 0, 0, 0, 0));
            Assert.Equal(-0.026, NotchSolver.Solve(c, Find(c, 0.001).Single().Features[0], out _).CutAt(Vec3.UnitX * 0.02).Value, 12);
        }
    }
}
