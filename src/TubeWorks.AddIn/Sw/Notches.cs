using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using TubeWorks.Geometry;

namespace TubeWorks.AddIn.Sw
{
    /// <summary>Creates notch features, keeps them below the tube features they need, and writes the paper templates.</summary>
    internal static class Notches
    {
        /// <summary>Add one notch to the current body of its tube. Returns an error message, or null.</summary>
        public static string Insert(IModelDoc2 model, TubeFeatureData d, string name = null)
        {
            var all = TubeFeatureStore.Scan(model);
            var path = TubeFeatureStore.Solve(all).Paths.FirstOrDefault(p => p.RootId == d.ParentId);
            var body = path == null ? null : TubeFeatureStore.TubeBody(all, path);
            if (body == null) return "the tube body was not found.";
            model.ClearSelection2(true);
            name = name ?? TubeFeatureStore.NextName(model, TubeFeatureKind.Notch);
            var f = TubeFeatureStore.Insert(model, d, body, name);
            if (f == null) return $"SOLIDWORKS could not create '{name}'.";
            return TubeFeatureStore.BodyOf(f) == null ? $"'{name}' has a rebuild error. See the message on the feature in the tree." : null;
        }

        /// <summary>
        /// Take out the notches that use one of these tubes, before bends are added or deleted: new bends go to the end of the tree,
        /// and a notch must come after them. Give the result to <see cref="Restore"/>.
        /// </summary>
        public static List<StoredFeature> TakeOut(IModelDoc2 model, ICollection<string> roots, out string error)
        {
            error = null;
            var list = TubeFeatureStore.Scan(model).Where(s => s.Data.Kind == TubeFeatureKind.Notch
                && (roots.Contains(s.Data.ParentId) || roots.Contains(s.Data.MitreWith) || s.Data.BendIds.Any(roots.Contains))).ToList();
            foreach (var n in Enumerable.Reverse(list))
            {
                var now = TubeFeatureStore.FindById(TubeFeatureStore.Scan(model), n.Data.Id);
                if (now == null) continue;
                model.ClearSelection2(true);
                if (!now.Feature.Select2(false, 0) || !model.Extension.DeleteSelection2(0)) { error = $"SOLIDWORKS could not move '{n.Name}' below the new bends."; return list; }
            }
            return list;
        }

        public static string Restore(IModelDoc2 model, List<StoredFeature> list)
        {
            var have = new HashSet<string>(TubeFeatureStore.Scan(model).Select(s => s.Data.Id));
            var bad = new List<string>();
            foreach (var n in list.Where(x => !have.Contains(x.Data.Id)))
            {
                string e = Insert(model, n.Data, n.Name);
                if (e != null) bad.Add(e);
                else if (n.Suppressed)
                    TubeFeatureStore.FindById(TubeFeatureStore.Scan(model), n.Data.Id)?.Feature
                        .SetSuppression2((int)swFeatureSuppressionAction_e.swSuppressFeature, (int)swInConfigurationOpts_e.swThisConfiguration, null);
            }
            return bad.Count == 0 ? null : string.Join("\n", bad);
        }

        /// <summary>
        /// A notch depends on tubes whose bodies it does not use, so SOLIDWORKS does not rebuild it when only the other tube changes.
        /// Call this after a TubeWorks edit.
        /// </summary>
        public static void Refresh(IModelDoc2 model)
        {
            if (TubeFeatureStore.Scan(model).Any(s => s.Data.Kind == TubeFeatureKind.Notch && !s.Suppressed)) model.ForceRebuild3(false);
        }

        /// <summary>Write the paper templates of all notches in the part and open them. Returns a message when there is nothing to print.</summary>
        public static string Templates(IModelDoc2 model)
        {
            var all = TubeFeatureStore.Scan(model);
            var notches = all.Where(s => s.Data.Kind == TubeFeatureKind.Notch && !s.Suppressed).Select(s => s.Data).ToList();
            if (notches.Count == 0) return "This part has no notches. Use Tube Notch first.";
            double paper = UserSettings.Current.PaperThickness;
            var problems = new List<string>();
            var list = CopeTemplate.ForPart(TubeFeatureStore.Solve(all), notches, id => TubeFeatureStore.FindById(all, id)?.Name ?? "tube", paper, problems);
            if (list.Count == 0) return "No template could be made:\n" + string.Join("\n", problems);
            string part = Path.GetFileNameWithoutExtension(model.GetTitle()), saved = model.GetPathName();
            string file = Path.Combine(string.IsNullOrEmpty(saved) ? Path.GetTempPath() : Path.GetDirectoryName(saved), part + " notch templates.html");
            File.WriteAllText(file, CopeTemplate.Html(part, list, paper, problems), new UTF8Encoding(false));
            Ui.P3.Open(file);
            return null;
        }
    }
}
