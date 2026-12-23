using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace TubeWorks.Geometry
{
    /// <summary>
    /// Paper template for one notched tube end, wrapped around the outside with the printed side out. Millimetres:
    /// x = around the tube (0 = line A, to the right when the tube end points up), y = depth from the end of the tube blank.
    /// </summary>
    public sealed class CopeTemplate
    {
        public const int Samples = 360;
        public string Title, Detail, LineA;
        /// <summary>Paper wrap length: π × (outside diameter + paper thickness).</summary>
        public double Wrap;
        /// <summary>Cut depth at line A − 180° … + 180°, on the outside and on the inside of the wall.</summary>
        public double[] Outer = new double[Samples + 1], Inner = new double[Samples + 1];
        public double MaxDepth => Math.Max(Outer.Max(), Inner.Max());
        public double X(int i) => Wrap * ((double)i / Samples - 0.5);

        /// <param name="joint">The cut.</param>
        /// <param name="lineA">Direction of line A from the centreline (made square to the tube).</param>
        /// <param name="paper">Paper thickness (m).</param>
        public static CopeTemplate Build(NotchJoint joint, Vec3 lineA, double paper)
        {
            Vec3 a = (lineA - joint.Tangent * lineA.Dot(joint.Tangent)).Normalized();
            // Seen from outside with the tube end up, "right" is Tangent x (outward direction): a right-hand turn about the tangent.
            Vec3 b = joint.Tangent.Cross(a);
            var t = new CopeTemplate { Wrap = Math.PI * (joint.Profile.OuterDiameter + paper) * 1000 };
            for (int i = 0; i <= Samples; i++)
            {
                double phi = 2 * Math.PI * ((double)i / Samples - 0.5);
                Vec3 u = a * Math.Cos(phi) + b * Math.Sin(phi);
                t.Outer[i] = Depth(joint, u * joint.Profile.OuterRadius); t.Inner[i] = Depth(joint, u * joint.Profile.InnerRadius);
            }
            return t;
        }

        private static double Depth(NotchJoint j, Vec3 u) => Math.Max(0, (j.Extension - (j.CutAt(u) ?? j.Extension)) * 1000);

        /// <summary>
        /// Templates of all notches in a part. Line A is the inside of the bend nearest to that end; on a straight tube it is one line for
        /// both ends, set by the first notch, so that the two notches get the right angle to each other.
        /// </summary>
        public static List<CopeTemplate> ForPart(ChainResult raw, IEnumerable<TubeFeatureData> notches, Func<string, string> name, double paper, List<string> problems)
        {
            var res = new List<CopeTemplate>();
            foreach (var g in notches.GroupBy(n => n.ParentId))
            {
                var path = raw.Paths.FirstOrDefault(p => p.RootId == g.Key);
                if (path == null) { problems.Add($"{name(g.Key)}: the tube has an error."); continue; }
                var joints = new List<NotchJoint>();
                foreach (var d in g.OrderBy(x => x.ParentEnd == ParentEnd.Start ? 0 : 1))
                {
                    var j = NotchSolver.Solve(raw, d, out string err);
                    if (j == null) problems.Add($"{name(g.Key)}: {err}"); else joints.Add(j);
                }
                var arcs = path.Primitives.OfType<ArcPrimitive>().ToList();
                foreach (var j in joints)
                {
                    bool start = j.Data.ParentEnd == ParentEnd.Start;
                    var arc = arcs.Count == 0 ? null : start ? arcs[0] : arcs[arcs.Count - 1];
                    Vec3 a = arc == null ? joints[0].Side : arc.Center - (start ? arc.StartPoint : arc.EndPoint);
                    var t = Build(j, a, paper);
                    t.Title = $"{name(g.Key)} - {(start ? "START END (S)" : "FAR END")}";
                    t.Detail = (j.IsMitre ? $"Mitre with {name(j.Data.MitreWith)}, corner {F(j.AngleDeg)}°" : $"Cope to {string.Join(" and ", j.Data.BendIds.Select(name))}, {F(j.AngleDeg)}°")
                        + $". Tube OD {F(j.Profile.OuterDiameter * 1000)} x {F(j.Profile.WallThickness * 1000)} mm." + (j.Gap > 0 ? $" Weld gap {F(j.Gap * 1000)} mm included." : "")
                        + (j.Overhangs ? " Part of the wall does not touch the other tube." : "");
                    t.LineA = arc != null ? $"Line A goes on the inside of bend {(start ? 1 : arcs.Count)} (the side towards the bend centre)."
                        : joints.Count > 1 ? "Draw one straight line along the whole tube. Line A goes on that line at both ends."
                        : "Line A can go anywhere: this tube is straight and has one notch.";
                    res.Add(t);
                }
            }
            return res;
        }

        private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

        private const double Tab = 10, Below = 28, Lap = 10;

        /// <summary>Part of the template as an SVG in real millimetres.</summary>
        private string Svg(double x0, double y0, double w, double h)
        {
            var s = new StringBuilder();
            string P(double[] d, bool close) => string.Join(" ", Enumerable.Range(0, Samples + 1).Select(i => $"{F(X(i))},{F(d[i])}")) + (close ? $" {F(Wrap / 2)},0 {F(-Wrap / 2)},0" : "");
            double bottom = MaxDepth + Below, L = -Wrap / 2, R = Wrap / 2;
            s.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(w)}mm\" height=\"{F(h)}mm\" viewBox=\"{F(x0)} {F(y0)} {F(w)} {F(h)}\" font-family=\"Arial,sans-serif\" font-size=\"3.2\">");
            s.Append($"<polygon points=\"{P(Outer, true)}\" fill=\"#e4e4e4\"/>");
            s.Append($"<rect x=\"{F(L)}\" y=\"0\" width=\"{F(Wrap)}\" height=\"{F(bottom)}\" fill=\"none\" stroke=\"#000\" stroke-width=\"0.25\"/>");
            s.Append($"<rect x=\"{F(R)}\" y=\"0\" width=\"{F(Tab)}\" height=\"{F(bottom)}\" fill=\"none\" stroke=\"#000\" stroke-width=\"0.2\" stroke-dasharray=\"1.5 1.5\"/>");
            s.Append($"<text transform=\"translate({F(R + 6)} {F(bottom - 3)}) rotate(-90)\">GLUE TAB</text>");
            for (int k = -2; k <= 2; k++)
            {
                double x = Wrap * k / 4;
                s.Append($"<line x1=\"{F(x)}\" y1=\"0\" x2=\"{F(x)}\" y2=\"{F(bottom)}\" stroke=\"{(k == 0 ? "#000" : "#777")}\" stroke-width=\"{(k == 0 ? "0.35" : "0.15")}\"/>");
                if (k < 2) s.Append($"<text x=\"{F(x + 1)}\" y=\"{F(bottom - 2)}\"{(k == 0 ? " font-weight=\"bold\"" : "")}>{(k == 0 ? "LINE A" : k == 1 ? "B 90°" : k == -1 ? "D 270°" : "C 180°")}</text>");
            }
            s.Append($"<polyline points=\"{P(Inner, false)}\" fill=\"none\" stroke=\"#2456c8\" stroke-width=\"0.2\" stroke-dasharray=\"2 1.2\"/>");
            s.Append($"<polyline points=\"{P(Outer, false)}\" fill=\"none\" stroke=\"#d00000\" stroke-width=\"0.35\"/>");
            s.Append($"<text x=\"{F(L + 2)}\" y=\"-1.5\">THIS EDGE FLUSH WITH THE END OF THE TUBE</text>");
            s.Append($"<text x=\"2\" y=\"{F(MaxDepth + 7)}\" font-weight=\"bold\">{H(Title)}</text><text x=\"2\" y=\"{F(MaxDepth + 11.5)}\">KEEP THIS SIDE. Grey = cut away.</text></svg>");
            return s.ToString();
        }

        /// <summary>Printable page: true-size templates that fit on A4 and on Letter paper, in landscape when that avoids joining sheets.</summary>
        public static string Html(string part, IReadOnlyList<CopeTemplate> list, double paper, IEnumerable<string> problems)
        {
            var b = new StringBuilder();
            b.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Notch templates - ").Append(H(part)).Append("</title><style>")
             .Append("@page{size:portrait;margin:8mm}@page wide{size:landscape;margin:8mm}body{font-family:Arial,sans-serif;margin:0;font-size:11px;color:#000}")
             .Append("section{break-after:page;padding:1mm}section.wide{page:wide}section:last-child{break-after:auto}h2{font-size:14px;margin:0 0 1mm}p{margin:0 0 1mm}svg{display:block}")
             .Append(".top{font-size:13px;background:#fff6d6;padding:6px}@media print{.top{display:none}}</style></head><body>");
            b.Append("<div class=\"top\"><b>Print at 100 % (\"Actual size\") on A4 or Letter paper, not \"Fit to page\".</b> Then measure the 100 mm bar on each sheet before you use it. This box is not printed.</div>");
            foreach (var p in problems) b.Append("<p class=\"top\"><b>No template:</b> ").Append(H(p)).Append("</p>");
            foreach (var t in list)
            {
                double x0 = -t.Wrap / 2 - 1, y0 = -6, w = t.Wrap + Tab + 2, h = t.MaxDepth + Below + 7;
                bool wide = w > 190 && h <= 145;
                double pw = wide ? 258 : 190, ph = wide ? 145 : 210;
                int nx = w <= pw ? 1 : (int)Math.Ceiling((w - Lap) / (pw - Lap)), ny = h <= ph ? 1 : (int)Math.Ceiling((h - Lap) / (ph - Lap));
                for (int r = 0; r < ny; r++)
                    for (int c = 0; c < nx; c++)
                    {
                        double cx = c * (pw - Lap), cy = r * (ph - Lap);
                        b.Append(wide ? "<section class=\"wide\">" : "<section>").Append("<h2>").Append(H(t.Title)).Append(nx * ny > 1 ? $" - sheet {r * nx + c + 1} of {nx * ny}" : "").Append("</h2><p>").Append(H(t.Detail)).Append("</p>");
                        b.Append("<p><b>").Append(H(t.LineA)).Append("</b> Wrap with the printed side out, top edge flush with the tube end. Cut on the red line; grey is waste. ")
                         .Append("The dashed blue line is where the inside edge of the wall must end: where it lies on the white side, the inside edge touches first, so grind only the inside edge back to that line.")
                         .Append(nx * ny > 1 ? " Join the sheets with a 10 mm overlap so that the lines run through." : "").Append("</p>");
                        b.Append(t.Svg(x0 + cx, y0 + cy, Math.Min(pw, w - cx), Math.Min(ph, h - cy)));
                        b.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"130mm\" height=\"7mm\" viewBox=\"0 0 130 7\" font-family=\"Arial\" font-size=\"3\"><path d=\"M1 1v4M1 3h100M101 1v4M51 2v2\" stroke=\"#000\" stroke-width=\"0.3\" fill=\"none\"/><text x=\"104\" y=\"4\">100 mm: check</text></svg>");
                        b.Append($"<p>{H(part)}. Wrap {F(t.Wrap)} mm = π × (OD + {F(paper * 1000)} mm paper). TubeWorks.</p></section>");
                    }
            }
            return b.Append("</body></html>").ToString();
        }
    }
}
