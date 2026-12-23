using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using TubeWorks.AddIn.Features;
using TubeWorks.AddIn.Sw;
using TubeWorks.Geometry;

namespace TubeWorks.AddIn.Pmp
{
    /// <summary>
    /// Node Tube / Edit Nodes: a tube from node to node. Nodes are picked in the graphics area, typed, pasted or dragged;
    /// the bends are fitted at the inner nodes. The result is a normal Base Tube with Bend features.
    /// </summary>
    public sealed class NodePage : PageBase
    {
        private const int PickMark = 1;
        private const int IdPreset = 10, IdOd = 11, IdWall = 12, IdClr = 13, IdClrAll = 14;
        private const int IdPick = 20, IdList = 21, IdX = 22, IdY = 23, IdZ = 24, IdR = 25, IdAdd = 26, IdInsert = 27, IdDelete = 28, IdReverse = 29, IdPaste = 30;
        private const int IdShared = 40, IdInfo = 41, IdInfo2 = 42;
        private static readonly swSelectType_e[] Pickable =
        {
            swSelectType_e.swSelVERTICES, swSelectType_e.swSelDATUMPOINTS, swSelectType_e.swSelSKETCHPOINTS, swSelectType_e.swSelEXTSKETCHPOINTS,
            swSelectType_e.swSelSKETCHSEGS, swSelectType_e.swSelEXTSKETCHSEGS, swSelectType_e.swSelSKETCHES, swSelectType_e.swSelEDGES, swSelectType_e.swSelFACES,
        };

        private readonly TubeLibrary _library = LibraryStore.Load();
        private readonly Preview _preview;
        private readonly Handles _handles;
        private readonly BodyBuilder _builder;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 30 };
        private readonly string _rootId;                    // null when creating
        private List<TubeNode> _nodes = new List<TubeNode>();
        private double _od, _wall, _clr;
        private string _material = "";
        private int _sel = -1;
        private string _pickError;

        private IPropertyManagerPageCombobox _preset;
        private IPropertyManagerPageNumberbox _odBox, _wallBox, _clrBox, _x, _y, _z, _r;
        private IPropertyManagerPageSelectionbox _pick;
        private IPropertyManagerPageListbox _list;
        private IPropertyManagerPageCheckbox _shared;
        private IPropertyManagerPageLabel _info, _info2;

        private bool IsEdit => _rootId != null;

        private NodePage(ISldWorks app, IModelDoc2 model, string rootId) : base(app, model)
        {
            _rootId = rootId;
            _preview = new Preview(model);
            _handles = new Handles(app, model) { TriadDragged = p => { if (_sel >= 0 && _sel < _nodes.Count) { _nodes[_sel].Position = p; Refresh(true); } } };
            _builder = new BodyBuilder(app) { VerifyGeometry = UserSettings.Current.VerifyGeometry };
            // Work that a selection starts is done just after the selection event, not inside it.
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                try { Refresh(true); if (_pickError != null) Message(_pickError, true); _pickError = null; }
                catch (Exception ex) { Log.Error("NodePage", ex); }
            };
        }

        public static void Create(ISldWorks app, IModelDoc2 model)
        {
            var s = UserSettings.Current;
            var p = new NodePage(app, model, null) { _od = s.LastOuterDiameter, _wall = s.LastWallThickness, _clr = s.LastBendRadius };
            p.Open("Node Tube");
        }

        public static void Edit(ISldWorks app, IModelDoc2 model, TubePath path)
        {
            var nodes = NodePath.FromPath(path, out string err);
            if (nodes == null) { SwUtil.Message(app, err, swMessageBoxIcon_e.swMbWarning); return; }
            double clr = nodes.Count > 2 ? nodes[1].Radius : UserSettings.Current.LastBendRadius;
            nodes[0].Radius = nodes[nodes.Count - 1].Radius = clr; // used when the end becomes an inner node
            var p = new NodePage(app, model, path.RootId) { _od = path.Profile.OuterDiameter, _wall = path.Profile.WallThickness, _clr = clr, _nodes = nodes, _sel = 0 };
            p.Open("Edit Nodes");
        }

        private void Open(string title)
        {
            if (!CreatePage(title)) throw new InvalidOperationException("Could not create the PropertyManager page.");
            var g1 = Group(1, "Nodes");
            Label(g1, 50, "Click points in order: the tube runs from node to node.");
            _pick = Selection(g1, IdPick, "Points, vertices, circular edges, tube ends, sketch lines, or a sketch from the tree. Each click adds nodes.", PickMark, Pickable, false);
            _list = Add<IPropertyManagerPageListbox>(g1, IdList, swPropertyManagerPageControlType_e.swControlType_Listbox, "", "Select a node to change or drag it");
            _list.Height = 90;
            Number3(g1);
            _r = Number(g1, IdR, "Bend radius at this node", "Centreline bend radius at the selected node", swNumberboxUnitType_e.swNumberBox_Length, 1e-5, 100, _clr, 0.001);
            Button(g1, IdAdd, "Add node at the end", "Adds a node beyond the last one; then drag it or type its position");
            Button(g1, IdInsert, "Insert node before this one", "Adds a node in the middle of the span before the selected node");
            Button(g1, IdDelete, "Delete node", "Removes the selected node");
            Button(g1, IdReverse, "Reverse node order", "Starts the tube from the other end");
            Button(g1, IdPaste, "Paste X Y Z (mm) from clipboard", "One node per line: X, Y, Z and optionally the bend radius, for example copied from Excel");

            var g2 = Group(2, "Tube");
            _preset = Combo(g2, IdPreset, "Tube library preset", new[] { "(no preset)" }.Concat(_library.Presets.Select(q => q.Name)).ToArray(), 0);
            _odBox = Number(g2, IdOd, "Outside diameter", "Outside diameter", swNumberboxUnitType_e.swNumberBox_Length, 1e-4, 10, _od, 0.001);
            _wallBox = Number(g2, IdWall, "Wall thickness", "Wall thickness", swNumberboxUnitType_e.swNumberBox_Length, 1e-5, 5, _wall, 0.0001);
            _clrBox = Number(g2, IdClr, "Bend radius for new nodes", "Centreline bend radius given to new nodes", swNumberboxUnitType_e.swNumberBox_Length, 1e-5, 100, _clr, 0.001);
            Button(g2, IdClrAll, "Use this radius at every node", "Sets all bend radii");

            var g3 = Group(3, "Result");
            if (IsEdit) _shared = Check(g3, IdShared, "Move other tubes that share a node", "Tubes in this part with a node at the same point follow when you move it", true);
            _info = Label(g3, IdInfo, "-");
            _info2 = Label(g3, IdInfo2, "");
            ShowPage();
            _pick.SetSelectionFocus();
            Refresh(true);
        }

        private void Number3(IPropertyManagerPageGroup g)
        {
            _x = Number(g, IdX, "X", "X of the selected node", swNumberboxUnitType_e.swNumberBox_Length, -1000, 1000, 0, 0.001);
            _y = Number(g, IdY, "Y", "Y of the selected node", swNumberboxUnitType_e.swNumberBox_Length, -1000, 1000, 0, 0.001);
            _z = Number(g, IdZ, "Z", "Z of the selected node", swNumberboxUnitType_e.swNumberBox_Length, -1000, 1000, 0, 0.001);
        }

        private static void Button(IPropertyManagerPageGroup g, int id, string caption, string tip) =>
            Add<IPropertyManagerPageButton>(g, id, swPropertyManagerPageControlType_e.swControlType_Button, caption, tip);

        // ------------------------------------------------------------------ input

        /// <summary>A click adds nodes. The entity itself is not kept in the box, so the same point can be used again later.</summary>
        public override bool OnSubmitSelection(int Id, object Selection, int SelType, ref string ItemText)
        {
            if (Id != IdPick || Building) return false;
            try
            {
                var pts = NodeTubes.Points(App, Selection, out _pickError);
                if (pts != null)
                {
                    // A sketch line that continues the tube from its far end is taken in the other direction.
                    if (pts.Count == 2 && _nodes.Count > 0 && pts[1].AlmostEquals(_nodes[_nodes.Count - 1].Position, 1e-6)) pts.Reverse();
                    foreach (var p in pts)
                        if (_nodes.Count == 0 || !_nodes[_nodes.Count - 1].Position.AlmostEquals(p, 1e-6)) _nodes.Add(new TubeNode { Position = p, Radius = _clr });
                    _sel = _nodes.Count - 1;
                }
            }
            catch (Exception ex) { Log.Error("Node pick", ex); _pickError = "This point could not be read: " + ex.Message; }
            _timer.Stop(); _timer.Start();
            return false;
        }

        protected override void OnChanged(int id)
        {
            bool has = _sel >= 0 && _sel < _nodes.Count;
            string note = null;
            switch (id)
            {
                case IdPick: return;
                case IdList: _sel = _list.CurrentSelection; break;
                case IdX: case IdY: case IdZ: if (has) _nodes[_sel].Position = new Vec3(_x.Value, _y.Value, _z.Value); break;
                case IdR: if (has) _nodes[_sel].Radius = _r.Value; break;
                case IdAdd:
                    int n = _nodes.Count;
                    Vec3 d = n > 1 ? (_nodes[n - 1].Position - _nodes[n - 2].Position).Normalized() : Vec3.UnitX;
                    _nodes.Add(new TubeNode { Position = n == 0 ? Vec3.Zero : _nodes[n - 1].Position + d * Math.Max(4 * _clr, 0.1), Radius = _clr });
                    _sel = _nodes.Count - 1;
                    break;
                case IdInsert:
                    if (!has || _sel == 0) { note = "Select node 2 or a later node first."; break; }
                    _nodes.Insert(_sel, new TubeNode { Position = (_nodes[_sel - 1].Position + _nodes[_sel].Position) / 2, Radius = _clr });
                    break;
                case IdDelete: if (has) { _nodes.RemoveAt(_sel); _sel = Math.Min(_sel, _nodes.Count - 1); } break;
                case IdReverse: _nodes.Reverse(); if (has) _sel = _nodes.Count - 1 - _sel; break;
                case IdPaste:
                    try
                    {
                        var pasted = NodePath.Parse(System.Windows.Forms.Clipboard.GetText(), _clr);
                        if (pasted.Count == 0) note = "The clipboard has no X Y Z lines.";
                        else { _nodes.AddRange(pasted); _sel = _nodes.Count - 1; }
                    }
                    catch (FormatException ex) { note = ex.Message; }
                    break;
                case IdPreset:
                    int k = _preset.CurrentSelection - 1;
                    if (k >= 0 && k < _library.Presets.Count)
                    {
                        var p = _library.Presets[k];
                        _od = p.OuterDiameter; _wall = p.WallThickness; _material = p.Material;
                        if (p.BendRadii.Count > 0) _clr = p.BendRadii.Min();
                        Building = true; _odBox.Value = _od; _wallBox.Value = _wall; _clrBox.Value = _clr; Building = false;
                    }
                    break;
                case IdOd: _od = _odBox.Value; break;
                case IdWall: _wall = _wallBox.Value; break;
                case IdClr: _clr = _clrBox.Value; break;
                case IdClrAll: foreach (var x in _nodes) x.Radius = _clr; break;
            }
            Refresh(id != IdX && id != IdY && id != IdZ && id != IdR);
            if (note != null) Message(note, true);
        }

        // ------------------------------------------------------------------ display

        private TubeProfile Profile(out string error)
        {
            try { error = null; return TubeProfile.FromOdWall(_od, _wall); }
            catch (ArgumentException ex) { error = ex.Message; return null; }
        }

        private void Refresh(bool boxes)
        {
            bool has = _sel >= 0 && _sel < _nodes.Count;
            Building = true;
            try
            {
                _list.Clear();
                if (_nodes.Count > 0) _list.AddItems(_nodes.Select((n, i) =>
                    $"{i + 1}:  {SwUtil.FormatLength(Model, n.Position.X)},  {SwUtil.FormatLength(Model, n.Position.Y)},  {SwUtil.FormatLength(Model, n.Position.Z)}" +
                    (i > 0 && i < _nodes.Count - 1 ? $"   R {SwUtil.FormatLength(Model, n.Radius)}" : "")).ToArray());
                if (has)
                {
                    _list.CurrentSelection = (short)_sel;
                    if (boxes) { _x.Value = _nodes[_sel].Position.X; _y.Value = _nodes[_sel].Position.Y; _z.Value = _nodes[_sel].Position.Z; _r.Value = _nodes[_sel].Radius; }
                }
            }
            finally { Building = false; }

            _preview.Clear();
            var lines = new List<PathPrimitive>();
            for (int i = 1; i < _nodes.Count; i++)
            {
                Vec3 v = _nodes[i].Position - _nodes[i - 1].Position;
                if (v.Length > 1e-6) lines.Add(new StraightPrimitive(_nodes[i - 1].Position, v, v.Length));
            }
            if (lines.Count > 0) _preview.Show(_builder.Centreline(lines), true);
            if (has) _handles.ShowTriad(_nodes[_sel].Position); else _handles.HideTriad();

            _info.Caption = _nodes.Count + " node(s)"; _info2.Caption = "";
            if (_nodes.Count < 2) { Message(_nodes.Count == 0 ? "Click the first node, or press Add node." : "Click the next node."); return; }
            var prof = Profile(out string err);
            var layout = prof == null ? null : NodePath.Build(_nodes, prof, out err);
            if (layout == null) { Message(err, true); return; }
            var body = _builder.Build(layout.Primitives, prof, out err);
            if (body == null) { Message(err, true); return; }
            _preview.Show(body);
            Message(null);
            _info.Caption = $"{_nodes.Count} nodes, {layout.Bends.Count} bend(s), developed length {SwUtil.FormatLength(Model, layout.Length)}";
            var chain = TubeChainSolver.Solve(NodePath.NewFeatures(layout, prof).Select(d => new ChainInput { Data = d, FeatureName = d.Kind.ToString() }).ToList());
            var issues = TubeValidator.Validate(chain, _library.RulesFor(prof));
            _info2.Caption = issues.Count == 0 ? "" : string.Join("\n", issues.Select(i => i.ToString()));
        }

        // ------------------------------------------------------------------ closing

        protected override bool CanAccept(out string reason)
        {
            var prof = Profile(out reason);
            return prof != null && NodePath.Build(_nodes, prof, out reason) != null;
        }

        private void CleanUp() { _timer.Stop(); _timer.Dispose(); _preview.Clear(); _handles.RemoveAll(); }

        protected override void OnCancel() => CleanUp();

        protected override void OnOk()
        {
            CleanUp();
            var prof = Profile(out string err);
            var s = UserSettings.Current;
            s.LastOuterDiameter = _od; s.LastWallThickness = _wall; s.LastBendRadius = _clr; s.Save();

            if (!IsEdit)
            {
                var layout = NodePath.Build(_nodes, prof, out err);
                if (layout != null)
                {
                    err = NodeTubes.Create(Model, layout, prof, out string root);
                    TubeFeatureStore.ActiveRootId = root;
                    if (err == null && !string.IsNullOrWhiteSpace(_material) && Model is IPartDoc part && string.IsNullOrEmpty(part.GetMaterialPropertyName2("", out string _)))
                        part.SetMaterialPropertyName2("", "SOLIDWORKS Materials", _material);
                }
                if (err != null) SwUtil.Message(App, "TubeWorks: " + err, swMessageBoxIcon_e.swMbStop);
                return;
            }

            // Plan every tube first; change the model only when all plans are possible.
            var chain = TubeFeatureStore.Solve(Model);
            var plans = new List<(string root, NodePlan plan)>();
            var path = chain.Paths.FirstOrDefault(p => p.RootId == _rootId);
            var main = path == null ? null : NodeTubes.Plan(chain, path, _nodes, prof, out err);
            if (main == null) { SwUtil.Message(App, "TubeWorks: nothing was changed. " + (err ?? "The tube was not found."), swMessageBoxIcon_e.swMbStop); return; }
            plans.Add((_rootId, main));
            if (_shared != null && _shared.Checked)
                foreach (var other in chain.Paths.Where(p => p.RootIsBaseTube && p.RootId != _rootId))
                {
                    var on = NodePath.FromPath(other, out string _);
                    if (on == null || !NodePath.MoveShared(_nodes, on)) continue;
                    var plan = NodeTubes.Plan(chain, other, on, other.Profile, out err);
                    if (plan == null)
                    {
                        SwUtil.Message(App, $"TubeWorks: nothing was changed. The tube '{chain.Find(other.RootId)?.FeatureName}' shares a moved node and cannot follow: {err}\nUntick 'Move other tubes that share a node' to move this tube alone.", swMessageBoxIcon_e.swMbStop);
                        return;
                    }
                    plans.Add((other.RootId, plan));
                }
            err = null;
            // New bends go to the end of the tree, so notches that use these tubes are made again below them.
            var changed = new HashSet<string>(plans.Where(x => x.plan.Add.Count + x.plan.Delete.Count > 0).Select(x => x.root));
            var notches = changed.Count == 0 ? new List<StoredFeature>() : Notches.TakeOut(Model, changed, out err);
            if (err == null)
                foreach (var (root, plan) in plans) { err = NodeTubes.Apply(Model, plan, root); if (err != null) break; }
            string nerr = notches.Count == 0 ? null : Notches.Restore(Model, notches);
            err = err ?? nerr;
            Model.ForceRebuild3(false);
            if (err != null) { SwUtil.Message(App, "TubeWorks: the edit was not completed. " + err + "\nUse Undo to go back.", swMessageBoxIcon_e.swMbStop); return; }
            var bad = TubeFeatureStore.Solve(Model).Features.FirstOrDefault(f => f.Error != null && !f.Suppressed);
            if (bad != null) { SwUtil.Message(App, $"TubeWorks: {bad.FeatureName}: {bad.Error}", swMessageBoxIcon_e.swMbWarning); return; }
            // A moved node can make a notch impossible, for example when the tubes no longer meet.
            var all = TubeFeatureStore.Scan(Model);
            var raw = TubeFeatureStore.Solve(all);
            var open = all.Where(s => s.Data.Kind == TubeFeatureKind.Notch && !s.Suppressed).Select(s => (s.Name, ok: NotchSolver.Solve(raw, s.Data, out string e) != null, e)).Where(x => !x.ok).ToList();
            if (open.Count > 0) SwUtil.Message(App, "TubeWorks: these notches do not fit any more:\n" + string.Join("\n", open.Select(x => $"{x.Name}: {x.e}")), swMessageBoxIcon_e.swMbWarning);
        }
    }
}
