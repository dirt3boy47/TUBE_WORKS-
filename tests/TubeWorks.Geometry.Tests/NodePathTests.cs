using System;
using System.Collections.Generic;
using System.Linq;
using TubeWorks.Geometry;
using Xunit;

namespace TubeWorks.Geometry.Tests
{
    public class NodePathTests
    {
        static readonly TubeProfile Tube = TubeProfile.FromOdWall(0.04, 0.002);
        static List<TubeNode> Nodes(double r, params double[] mm) =>
            Enumerable.Range(0, mm.Length / 3).Select(i => new TubeNode { Position = new Vec3(mm[3 * i], mm[3 * i + 1], mm[3 * i + 2]) / 1000, Radius = r }).ToList();
        static void Near(Vec3 e, Vec3 a, double tol = 1e-9) => Assert.True(e.DistanceTo(a) <= tol, $"expected {e}, got {a}");
        static ChainResult Solve(IEnumerable<TubeFeatureData> f) => TubeChainSolver.Solve(f.Select((d, i) => new ChainInput { Data = d, FeatureName = "F" + i }).ToList());
        static void SameNodes(IReadOnlyList<TubeNode> want, TubePath path)
        {
            var got = NodePath.FromPath(path, out string e); Assert.Null(e);
            Assert.Equal(want.Count, got.Count);
            for (int i = 0; i < want.Count; i++) Near(want[i].Position, got[i].Position);
        }

        [Fact]
        public void OneNode90_HandCalculated()
        {
            var l = NodePath.Build(Nodes(0.1, 0, 0, 0, 500, 0, 0, 500, 300, 0), Tube, out string e);
            Assert.Null(e);
            // Setback = R tan 45 = 100: straights 400 and 200, arc 100*pi/2.
            Assert.Equal(0.4, l.FirstStraight, 12); Assert.Equal(0.2, l.Bends[0].StraightAfter, 12);
            Assert.Equal(90, Angles.ToDeg(l.Bends[0].Angle), 9);
            Assert.Equal(0.6 + 0.1 * Math.PI / 2, l.Length, 12);
            Near(new Vec3(0.5, 0.3, 0), l.Primitives.Last().EndPoint);
        }

        [Fact]
        public void RandomNodes_FeatureChainGivesTheSameNodesBack()
        {
            var rnd = new Random(3); int ok = 0;
            for (int k = 0; k < 400; k++)
            {
                var n = Enumerable.Range(0, 2 + rnd.Next(6)).Select(_ => new TubeNode { Position = new Vec3(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble()) * 3, Radius = 0.05 + rnd.NextDouble() * 0.1 }).ToList();
                var l = NodePath.Build(n, Tube, out string e);
                if (l == null) { Assert.False(string.IsNullOrEmpty(e)); continue; }
                ok++;
                var r = Solve(NodePath.NewFeatures(l, Tube));
                Assert.All(r.Features, f => Assert.Null(f.Error));
                SameNodes(n, r.Paths.Single());
            }
            Assert.True(ok > 250, $"only {ok} valid cases");
        }

        [Fact]
        public void TooClose_NamesNodes_AndSuggestedRadiusWorks()
        {
            var n = Nodes(0.1, 0, 0, 0, 500, 0, 0, 500, 150, 0, 900, 150, 0); // 150 apart, two 90 deg bends need 200
            Assert.Null(NodePath.Build(n, Tube, out string e));
            Assert.Contains("Nodes 2 and 3 are 150 mm apart", e); Assert.Contains("need 200 mm", e); Assert.Contains("75 mm or less", e);
            foreach (var x in n) x.Radius = 0.075;
            Assert.NotNull(NodePath.Build(n, Tube, out e));
        }

        [Fact]
        public void BadNodes_AreExplained()
        {
            NodePath.Build(Nodes(0.1, 0, 0, 0), Tube, out string e); Assert.Contains("at least 2", e);
            NodePath.Build(Nodes(0.1, 0, 0, 0, 0, 0, 0), Tube, out e); Assert.Contains("same point", e);
            NodePath.Build(Nodes(0.1, 0, 0, 0, 500, 0, 0, 100, 0, 0), Tube, out e); Assert.Contains("straight back at node 2", e);
            NodePath.Build(Nodes(0.02, 0, 0, 0, 500, 0, 0, 500, 500, 0), Tube, out e); Assert.Contains("half the outside diameter", e);
            NodePath.Build(Nodes(0.1, 0, 0, 0, 100, 0, 0, 100, 500, 0), Tube, out e); Assert.Contains("no straight before", e);
        }

        [Fact]
        public void NodeOnAStraight_MakesNoBend()
        {
            var l = NodePath.Build(Nodes(0.1, 0, 0, 0, 200, 0, 0, 500, 0, 0, 500, 300, 0), Tube, out string e);
            Assert.Null(e); Assert.Single(l.Bends); Assert.Equal(2, l.Bends[0].Node); Assert.Equal(0.4, l.FirstStraight, 12);
        }

        /// <summary>Apply a plan the way the add-in does, then solve.</summary>
        static (List<TubeFeatureData> f, TubePath p) Apply(List<TubeFeatureData> f, List<TubeNode> n)
        {
            var l = NodePath.Build(n, Tube, out string e); Assert.Null(e);
            var plan = NodePath.Plan(Solve(f).Features, l, Tube, out e); Assert.Null(e);
            var r = f.Where(d => !plan.Delete.Contains(d.Id)).Select(d => plan.Modify.FirstOrDefault(m => m.Id == d.Id) ?? d).Concat(plan.Add).ToList();
            var c = Solve(r); Assert.All(c.Features, x => Assert.Null(x.Error));
            return (r, c.Paths.Single());
        }

        [Fact]
        public void Edit_MoveInsertDelete_KeepsExistingFeatures()
        {
            var n = Nodes(0.08, 0, 0, 0, 500, 0, 0, 500, 600, 0, 500, 600, 700);
            var f = NodePath.NewFeatures(NodePath.Build(n, Tube, out _), Tube);
            n[1].Position += new Vec3(0.05, 0.02, -0.03);
            var (f2, p2) = Apply(f, n); SameNodes(n, p2);
            Assert.Equal(f.Select(x => x.Id), f2.Select(x => x.Id));
            n.Insert(2, new TubeNode { Position = new Vec3(0.7, 0.3, 0.2), Radius = 0.08 });
            var (f3, p3) = Apply(f2, n); SameNodes(n, p3);
            Assert.Equal(f2.Count + 1, f3.Count); Assert.Equal(f2.Select(x => x.Id), f3.Take(f2.Count).Select(x => x.Id));
            n.RemoveAt(1); n.RemoveAt(1);
            var (f4, p4) = Apply(f3, n); SameNodes(n, p4); Assert.Equal(2, f4.Count);
        }

        [Fact]
        public void Edit_NothingMoved_ChangesNothing()
        {
            var f = NodePath.NewFeatures(NodePath.Build(Nodes(0.08, 0, 0, 0, 500, 0, 0, 500, 600, 0, 100, 600, 700), Tube, out _), Tube);
            var c = Solve(f); var n = NodePath.FromPath(c.Paths[0], out _);
            var plan = NodePath.Plan(c.Features, NodePath.Build(n, Tube, out _), Tube, out string e);
            Assert.Null(e); Assert.Empty(plan.Modify); Assert.Empty(plan.Add); Assert.Empty(plan.Delete);
        }

        [Fact]
        public void Edit_WithStraightExtensions_AndReversedBend()
        {
            var b = new TubeFeatureData { Kind = TubeFeatureKind.BaseTube, OuterDiameter = 0.04, WallThickness = 0.002, Axis = Vec3.UnitX, Length = 0.1 };
            var s1 = new TubeFeatureData { Kind = TubeFeatureKind.Straight, ParentId = b.Id, Length = 0.2 };
            var b1 = new TubeFeatureData { Kind = TubeFeatureKind.Bend, ParentId = s1.Id, BendRadius = 0.08, BendAngle = 1.2, PlaneRotation = 0.4, ReverseDirection = true, StraightAfter = 0.05 };
            var s2 = new TubeFeatureData { Kind = TubeFeatureKind.Straight, ParentId = b1.Id, Length = 0.3 };
            var f = new List<TubeFeatureData> { b, s1, b1, s2 };
            var n = NodePath.FromPath(Solve(f).Paths[0], out string e); Assert.Null(e); Assert.Equal(3, n.Count);
            n[2].Position += new Vec3(0.1, 0, 0.2);                 // longer: extensions keep their length
            var (f2, p2) = Apply(f, n); SameNodes(n, p2); Assert.Equal(0.3, f2[3].Length, 9);
            n[2].Position = n[1].Position + (n[2].Position - n[1].Position).Normalized() * 0.2; // shorter than the extension
            var (f3, p3) = Apply(f2, n); SameNodes(n, p3); Assert.True(f3[3].Length < 0.3);
            n.Add(new TubeNode { Position = n[2].Position + new Vec3(0, 0.5, 0), Radius = 0.08 }); n[2].Radius = 0.05;
            n[2].Position += new Vec3(0, 0, 0.3);
            var (f4, p4) = Apply(f3, n); SameNodes(n, p4); Assert.Equal(s2.Id, f4.Last().ParentId);
        }

        [Fact]
        public void NoNodesFor180Bend_AndTubeFromStartFaceRefused()
        {
            var b = new TubeFeatureData { Kind = TubeFeatureKind.BaseTube, OuterDiameter = 0.04, WallThickness = 0.002, Axis = Vec3.UnitX, Length = 0.1 };
            var u = new TubeFeatureData { Kind = TubeFeatureKind.Bend, ParentId = b.Id, BendRadius = 0.08, BendAngle = Math.PI };
            Assert.Null(NodePath.FromPath(Solve(new[] { b, u }).Paths[0], out string e)); Assert.Contains("has no node", e);
            u.BendAngle = 1; u.ParentEnd = ParentEnd.Start;
            Assert.Null(NodePath.Plan(Solve(new[] { b, u }).Features, NodePath.Build(Nodes(0.1, 0, 0, 0, 500, 0, 0), Tube, out _), Tube, out e)); Assert.Contains("start of its Base Tube", e);
        }

        [Fact]
        public void SharedNode_MovesTheOtherTube()
        {
            var a = Nodes(0.08, 0, 0, 0, 500, 0, 0, 500, 500, 0); var o = Nodes(0.08, 500, 500, 0, 900, 500, 0);
            foreach (var x in a.Concat(o)) x.Original = x.Position;
            Assert.False(NodePath.MoveShared(a, o));
            a[2].Position += new Vec3(0, 0.1, 0);
            Assert.True(NodePath.MoveShared(a, o)); Near(new Vec3(0.5, 0.6, 0), o[0].Position); Near(new Vec3(0.9, 0.5, 0), o[1].Position);
        }

        [Fact]
        public void SketchLines_AndPastedText()
        {
            Vec3 A = Vec3.Zero, B = new Vec3(1, 0, 0), C = new Vec3(1, 1, 0), D = new Vec3(1, 1, 1);
            var p = NodePath.OrderPolyline(new[] { (A, B), (D, C), (C, B) }, out string e); Assert.Null(e);
            Assert.Equal(new[] { A, B, C, D }, p);
            Assert.Null(NodePath.OrderPolyline(new[] { (A, B), (B, C), (B, D) }, out e)); Assert.Contains("branches", e);
            Assert.Null(NodePath.OrderPolyline(new[] { (A, B), (B, C), (C, A) }, out e)); Assert.Contains("closed loop", e);
            Assert.Null(NodePath.OrderPolyline(new[] { (A, B), (C, D) }, out e)); Assert.Contains("separate", e);
            var t = NodePath.Parse("X\tY\tZ\tCLR\r\n0\t0\t0\r\n500\t0\t0\t75\r\n\r\n500, 300.5, -10", 0.1);
            Assert.Equal(3, t.Count); Assert.Equal(0.075, t[1].Radius, 12); Assert.Equal(0.1, t[2].Radius, 12); Near(new Vec3(0.5, 0.3005, -0.01), t[2].Position);
            Assert.Throws<FormatException>(() => NodePath.Parse("0 0 0\nabc", 0.1));
        }
    }
}
