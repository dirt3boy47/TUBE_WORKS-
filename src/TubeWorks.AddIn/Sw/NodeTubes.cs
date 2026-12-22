using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using TubeWorks.Geometry;

namespace TubeWorks.AddIn.Sw
{
    /// <summary>Reads node positions from selected entities and writes node lists back to TubeWorks features.</summary>
    internal static class NodeTubes
    {
        /// <summary>
        /// Points of a selected entity: vertex, reference point, sketch point, circular edge or tube end face (centre),
        /// sketch line (both ends), or a whole sketch (its lines in order). Values are captured, not linked.
        /// </summary>
        public static List<Vec3> Points(ISldWorks app, object o, out string error)
        {
            error = null;
            if (RefGeometry.TryPoint(o, out Vec3 p)) return new List<Vec3> { p };
            if (o is ISketchPoint sp) return new List<Vec3> { ToModel(app, sp) };
            if (o is ISketchLine sl) return new List<Vec3> { ToModel(app, sl.IGetStartPoint2()), ToModel(app, sl.IGetEndPoint2()) };
            if (o is IEdge e && e.GetCurve() is ICurve c && c.IsCircle())
            {
                var a = SwUtil.D((object)c.CircleParams);
                if (a != null && a.Length >= 3) return new List<Vec3> { SwUtil.V(a) };
            }
            if (o is IFace2 f)
            {
                var end = FaceAnalyzer.Analyze(f, out error);
                return end == null ? null : new List<Vec3> { end.Centre };
            }
            if (o is IFeature feat && feat.GetSpecificFeature2() is ISketch sk)
            {
                var lines = new List<(Vec3, Vec3)>();
                foreach (var s in SwUtil.Arr<ISketchSegment>((object)sk.GetSketchSegments()))
                {
                    if (s.ConstructionGeometry) continue;
                    if (!(s is ISketchLine l)) { error = "The sketch has a curve. Node tubes use straight lines; the bends come from the node radius."; return null; }
                    lines.Add((ToModel(app, l.IGetStartPoint2()), ToModel(app, l.IGetEndPoint2())));
                }
                return NodePath.OrderPolyline(lines, out error);
            }
            error = "Pick a point, vertex, circular edge, tube end face, sketch line or sketch.";
            return null;
        }

        private static Vec3 ToModel(ISldWorks app, ISketchPoint sp)
        {
            var mp = SwUtil.Point((IMathUtility)app.GetMathUtility(), new Vec3(sp.X, sp.Y, sp.Z));
            var inv = (MathTransform)((IMathTransform)((ISketch)sp.GetSketch()).ModelToSketchTransform).Inverse();
            return SwUtil.V(SwUtil.D((object)((IMathPoint)((IMathPoint)mp).MultiplyTransform(inv)).ArrayData));
        }

        public static List<FeatureSolution> ChainOf(ChainResult chain, TubePath path) =>
            path.FeatureIds.Select(chain.Find).Where(f => f != null).ToList();

        /// <summary>Create the features of a new node tube. Returns an error message, or null.</summary>
        public static string Create(IModelDoc2 model, NodeLayout layout, TubeProfile profile, out string rootId)
        {
            var list = NodePath.NewFeatures(layout, profile);
            rootId = list[0].Id;
            return Append(model, list, null);
        }

        /// <summary>Insert features one after the other; each bend merges into the body made so far.</summary>
        private static string Append(IModelDoc2 model, List<TubeFeatureData> list, IBody2 body)
        {
            foreach (var d in list)
            {
                model.ClearSelection2(true);
                string name = TubeFeatureStore.NextName(model, d.Kind);
                var f = TubeFeatureStore.Insert(model, d, d.Merge ? body : null, name);
                if (f == null) return $"SOLIDWORKS could not create '{name}'. The features before it were created; undo them, or continue with Face Bend.";
                body = TubeFeatureStore.BodyOf(f);
                if (body == null) return $"'{name}' has a rebuild error. See the message on the feature in the tree.";
            }
            return null;
        }

        /// <summary>Plan the change of one existing tube. Nothing is changed yet.</summary>
        public static NodePlan Plan(ChainResult chain, TubePath path, List<TubeNode> nodes, TubeProfile profile, out string error)
        {
            var layout = NodePath.Build(nodes, profile, out error);
            return layout == null ? null : NodePath.Plan(ChainOf(chain, path), layout, profile, out error);
        }

        /// <summary>Carry out a plan. Every feature is looked up again by its Id, because each change rebuilds the tree.</summary>
        public static string Apply(IModelDoc2 model, NodePlan plan, string rootId)
        {
            foreach (var id in plan.Delete)
            {
                var s = TubeFeatureStore.FindById(TubeFeatureStore.Scan(model), id);
                if (s == null) continue;
                model.ClearSelection2(true);
                if (!s.Feature.Select2(false, 0) || !model.Extension.DeleteSelection2(0)) return $"SOLIDWORKS could not delete '{s.Name}'.";
            }
            foreach (var d in plan.Modify)
            {
                var s = TubeFeatureStore.FindById(TubeFeatureStore.Scan(model), d.Id);
                if (s == null) return "A feature of this tube was not found any more.";
                var md = (IMacroFeatureData)s.Feature.GetDefinition();
                if (!md.AccessSelections(model, null)) return $"SOLIDWORKS could not open '{s.Name}' for editing.";
                if (!TubeFeatureStore.Modify(model, s.Feature, md, d)) { md.ReleaseSelectionAccess(); return $"SOLIDWORKS did not accept the new values of '{s.Name}'."; }
            }
            if (plan.Add.Count > 0)
            {
                var all = TubeFeatureStore.Scan(model);
                var path = TubeFeatureStore.Solve(all).Paths.FirstOrDefault(p => p.RootId == rootId);
                var body = path == null ? null : TubeFeatureStore.TubeBody(all, path);
                if (body == null && plan.Add[0].Merge) return "The tube body was not found, so the new bends were not added.";
                string err = Append(model, plan.Add, body);
                if (err != null) return err;
            }
            model.ClearSelection2(true);
            return null;
        }
    }
}
