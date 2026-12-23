using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using TubeWorks.AddIn.Sw;
using TubeWorks.Geometry;

namespace TubeWorks.AddIn.Features
{
    /// <summary>
    /// Tube Notch: copes a tube end to the tubes it lands on, or mitres it with another tube end. The cut is computed from the
    /// parameters of the tubes on every rebuild, so it follows when a node moves. The other tubes are not changed.
    /// </summary>
    [ComVisible(true)]
    [Guid("5B0E6E0B-2A0C-4A5B-9D0A-6C1B8E7F4D23")]
    [ProgId(ProgIds.Notch)]
    public sealed class NotchFeature : StateFeatureBase
    {
        /// <summary>Warnings of the last rebuild by feature Id, for the command to show.</summary>
        internal static readonly ConcurrentDictionary<string, string> Warnings = new ConcurrentDictionary<string, string>();

        protected internal override object RegenerateCore(ISldWorks sw, IModelDoc2 model, IFeature feat, IMacroFeatureData md, TubeFeatureData me)
        {
            var list = TubeFeatureStore.Scan(model, me.Id);
            if (ActiveUnbends(list).Any()) return "TubeWorks Notch: this feature is after an active Unbend. Move it below a Rebend.";
            var raw = TubeFeatureStore.Solve(list);
            var j = NotchSolver.Solve(raw, me, out string err);
            if (j == null) return "TubeWorks Notch: " + err;
            var edit = SwUtil.Arr<IBody2>((object)md.EditBodies).FirstOrDefault();
            if (edit == null) return "TubeWorks Notch: the tube body is missing.";

            var builder = new BodyBuilder(sw) { VerifyGeometry = UserSettings.Current.VerifyGeometry };
            var body = (IBody2)edit.Copy();
            double before = Volume(body);
            double ro = j.Profile.OuterRadius;
            if (j.IsMitre)
            {
                double c = Math.Abs(j.PlaneNormal.Dot(j.Tangent));
                // Lengthen a little more than needed, so that the cut plane does not only touch the end edge.
                double extra = j.Extension + j.Profile.WallThickness;
                var add = builder.Build(new PathPrimitive[] { new StraightPrimitive(j.Point, j.Tangent, extra) }, j.Profile, out err);
                if (add == null) return "TubeWorks Notch: " + err;
                body = builder.Union(body, add, out err);
                if (body == null) return "TubeWorks Notch: " + err;
                var tool = builder.SolidCylinder(j.Point + j.PlaneNormal * (j.Gap / 2), -j.PlaneNormal, 1.5 * ro / c + extra, 2 * (extra + ro / c), out err);
                if (tool == null) return "TubeWorks Notch: " + err;
                body = Cut(body, tool, out bool ok, out err);
                if (!ok) return "TubeWorks Notch: " + err;
            }
            else
            {
                bool any = false;
                foreach (var t in j.Targets)
                    foreach (var p in t.Primitives)
                    {
                        var tool = CopeTool(builder, j, p, t.Profile.OuterRadius + j.Gap, out err);
                        if (tool == null) return "TubeWorks Notch: " + err;
                        body = Cut(body, tool, out bool ok, out _); // a nearby segment that does not touch this end is left out
                        any |= ok;
                    }
                if (!any) return "TubeWorks Notch: SOLIDWORKS could not cut the tube end.";
            }

            // Independent check: the removed volume against the integral of the computed cut line over the tube wall.
            double change = Volume(body) - before, expected = j.VolumeChange(), scale = Math.PI * ro * ro * ro * 0.02;
            if (Math.Abs(change - expected) > Math.Max(Math.Abs(expected) * 0.05, scale))
            {
                string w = $"the removed volume differs from the calculation (expected {expected * 1e9:0} mm³, got {change * 1e9:0} mm³). Look at the notch; other cuts at this end can also cause this.";
                Warnings[me.Id] = w;
                Log.Error("Notch volume " + me.Id, new InvalidOperationException(w));
            }
            else Warnings.TryRemove(me.Id, out _);

            UserIds.Assign(md, body, Solution(me, raw.Paths.First(x => x.RootId == me.ParentId).Primitives));
            return body;
        }

        private static double Volume(IBody2 b)
        {
            var m = SwUtil.D((object)b.GetMassProperties(1.0));
            return m != null && m.Length > 3 ? m[3] : 0;
        }

        /// <summary>Solid shape of one target segment near the joint (outside diameter + gap).</summary>
        private static IBody2 CopeTool(BodyBuilder b, NotchJoint j, PathPrimitive p, double r, out string error)
        {
            if (p is StraightPrimitive s)
            {
                double sin = Math.Max(0.17, j.Tangent.Cross(s.Direction).Length), half = 2.5 * (r + j.Profile.OuterRadius) / sin;
                double foot = (j.Point - s.StartPoint).Dot(s.Direction);
                double x0 = Math.Max(0, foot - half), x1 = Math.Min(s.Length, foot + half);
                if (x1 - x0 < 1e-6) { x0 = 0; x1 = s.Length; }
                return b.SolidCylinder(s.StartPoint + s.Direction * x0, s.Direction, r, x1 - x0, out error);
            }
            var a = (ArcPrimitive)p;
            if (a.Radius <= r) { error = "the bend radius of the other tube is too small for this weld gap."; return null; }
            // A very thick shell cuts like a solid: what is left in its core is loose and is dropped by Cut.
            return b.Build(new PathPrimitive[] { a }, TubeProfile.FromOdWall(2 * r, 0.9 * r), out error);
        }

        /// <summary>Subtract and keep the largest part. When nothing is cut, the body is returned as it was and ok is false.</summary>
        private static IBody2 Cut(IBody2 body, IBody2 tool, out bool ok, out string error)
        {
            ok = false; error = null;
            double v = Volume(body);
            int err = 0;
            IBody2[] res;
            try { res = SwUtil.Arr<IBody2>((object)((IBody2)body.Copy()).Operations2((int)swBodyOperationType_e.SWBODYCUT, tool, out err)); }
            catch (COMException ex) { Log.Error("Notch cut", ex); res = new IBody2[0]; }
            if (res.Length == 0) { error = $"SOLIDWORKS could not cut the tube end (modeler error {err})."; return body; }
            var kept = res.OrderByDescending(Volume).First();
            if (v - Volume(kept) < MaterialTransfer.MinVolume) { error = "the cut does not touch the tube end."; return body; }
            ok = true;
            return kept;
        }
    }
}
