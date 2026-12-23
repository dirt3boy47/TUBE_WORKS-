using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using TubeWorks.AddIn.Sw;
using TubeWorks.Geometry;

namespace TubeWorks.AddIn.Ui
{
    /// <summary>Shows where tubes meet and which cut each end gets. It only collects the choice; the features are made after it closes.</summary>
    internal sealed class NotchForm : Form
    {
        private readonly Func<double, List<NotchProposal>> _find;
        private readonly CheckedListBox _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true, IntegralHeight = false };
        private readonly Label _problems = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 84, ForeColor = Color.Firebrick, Padding = new Padding(4) };
        private readonly NumericUpDown _gap = Mm(0, 10), _paper = Mm(0, 2);
        private readonly CheckBox _templates = new CheckBox { Text = "Make paper templates", Checked = true, AutoSize = true };
        private List<NotchProposal> _shown = new List<NotchProposal>();

        public List<TubeFeatureData> Features = new List<TubeFeatureData>();
        public bool Templates => _templates.Checked;

        internal static NumericUpDown Mm(decimal min, decimal max) => new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = 2, Increment = 0.1m, Width = 60 };

        public static NotchForm Ask(ISldWorks app, Func<double, List<NotchProposal>> find)
        {
            var f = new NotchForm(find);
            return f.ShowDialog(new SwWindow(app)) == DialogResult.OK ? f : null;
        }

        private NotchForm(Func<double, List<NotchProposal>> find)
        {
            _find = find;
            Text = "TubeWorks Tube Notch"; Width = 640; Height = 440; MinimumSize = new Size(480, 320); StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
            var s = UserSettings.Current;
            _gap.Value = Clamp(_gap, s.WeldGap); _paper.Value = Clamp(_paper, s.PaperThickness);
            Label L(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(3, 6, 0, 0) };
            var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4) };
            options.Controls.AddRange(new Control[] { L("Weld gap (mm)"), _gap, _templates, L("Paper thickness (mm)"), _paper });
            var ok = new Button { Text = "Make notches", AutoSize = true }; var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            ok.Click += (o, e) => Accept();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
            buttons.Controls.AddRange(new Control[] { cancel, ok });
            Controls.Add(_list);
            Controls.Add(new Label { Dock = DockStyle.Top, Height = 24, Padding = new Padding(4), Text = "Tube ends that meet another tube. Untick the ones you do not want to cut." });
            Controls.Add(_problems); Controls.Add(options); Controls.Add(buttons);
            AcceptButton = ok; CancelButton = cancel;
            Fill();
        }

        private static decimal Clamp(NumericUpDown n, double metres) => Math.Max(n.Minimum, Math.Min(n.Maximum, (decimal)(metres * 1000)));

        private void Fill()
        {
            var all = _find((double)_gap.Value / 1000);
            _shown = all.Where(p => p.Problem == null).ToList();
            foreach (var p in _shown) _list.Items.Add(p.Text, true);
            _problems.Text = string.Join("\n", all.Where(p => p.Problem != null).Select(p => "Not possible: " + p.Text + ": " + p.Problem));
            _problems.Visible = _problems.Text.Length > 0;
        }

        private void Accept()
        {
            double gap = (double)_gap.Value / 1000;
            var picked = _list.CheckedIndices.Cast<int>().SelectMany(i => _shown[i].Features).ToList();
            if (picked.Count == 0) { MessageBox.Show(this, "Tick at least one tube end.", Text); return; }
            foreach (var d in picked) d.Length = gap;
            Features = picked;
            var s = UserSettings.Current; s.WeldGap = gap; s.PaperThickness = (double)_paper.Value / 1000; s.Save();
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Edit Feature of a notch: the weld gap.</summary>
    internal sealed class NotchGapForm : Form
    {
        public static double? Ask(ISldWorks app, string name, double gap)
        {
            using (var f = new NotchGapForm())
            {
                f.Text = name; f.Width = 300; f.Height = 130; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent; f.MinimizeBox = f.MaximizeBox = false;
                var n = NotchForm.Mm(0, 10); n.Value = Math.Max(0, Math.Min(10, (decimal)(gap * 1000)));
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true }; var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
                var p = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                p.Controls.AddRange(new Control[] { new Label { Text = "Weld gap (mm)", AutoSize = true, Margin = new Padding(3, 6, 0, 0) }, n, ok, cancel });
                f.Controls.Add(p); f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(new SwWindow(app)) == DialogResult.OK ? (double)n.Value / 1000 : (double?)null;
            }
        }
    }
}
