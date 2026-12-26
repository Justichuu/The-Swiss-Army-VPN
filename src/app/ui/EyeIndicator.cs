using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    /// <summary>What the eye is saying about whether traffic is observable.</summary>
    internal enum EyeVerdict
    {
        Unknown,
        Watched,
        Hidden
    }

    /// <summary>
    /// The centre piece: a symmetric mandala with a vector eye over it. The eye is shut when
    /// traffic cannot be observed and open when it can, and it carries the verdict colour. The
    /// mandala is tinted to match so the whole piece reads as one state, not two.
    /// </summary>
    internal sealed class EyeIndicator : Control
    {
        private static readonly Color HiddenColor = Color.FromArgb(44, 196, 120);
        private static readonly Color WatchedColor = Color.FromArgb(226, 68, 72);
        private static readonly Color UnknownColor = Color.FromArgb(128, 134, 148);

        private readonly Image mandala;
        private readonly System.Windows.Forms.Timer lidTimer;
        private EyeVerdict verdict = EyeVerdict.Unknown;
        private float lid = 1f;
        private float lidTo = 1f;
        private Color wash = UnknownColor;
        private Color washTo = UnknownColor;
        private int quietMs;
        private bool frozen;

        internal EyeIndicator()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
            TabStop = false;
            mandala = LoadMandala();
            lidTimer = new System.Windows.Forms.Timer { Interval = 32 };
            lidTimer.Tick += StepLid;
        }

        internal void FreezeLid()
        {
            frozen = true;
            lidTimer.Stop();
            lid = lidTo = OpennessOf(verdict);
            wash = washTo = ColorOf(verdict);
            Invalidate();
        }

        internal EyeVerdict Verdict
        {
            get { return verdict; }
            set
            {
                if (verdict == value) return;
                verdict = value;
                lidTo = OpennessOf(verdict);
                washTo = ColorOf(verdict);
                quietMs = 0;
                if (frozen)
                {
                    lid = lidTo;
                    wash = washTo;
                    Invalidate();
                    return;
                }
                lidTimer.Start();
            }
        }

        private static float OpennessOf(EyeVerdict value)
        {
            if (value == EyeVerdict.Hidden) return 0.06f;
            if (value == EyeVerdict.Watched) return 1f;
            return 0.45f;
        }

        private static Color ColorOf(EyeVerdict value)
        {
            if (value == EyeVerdict.Hidden) return HiddenColor;
            if (value == EyeVerdict.Watched) return WatchedColor;
            return UnknownColor;
        }

        private void StepLid(object sender, EventArgs e)
        {
            if (frozen || !Visible)
            {
                lidTimer.Stop();
                return;
            }

            lid += (lidTo - lid) * 0.22f;
            wash = Mix(wash, washTo, 0.22f);
            bool settled = Math.Abs(lid - lidTo) < 0.02f;
            if (settled)
            {
                lid = lidTo;
                wash = washTo;
                if (verdict != EyeVerdict.Watched)
                {
                    lidTimer.Stop();
                    Invalidate();
                    return;
                }
                quietMs += 32;
                if (lid > 0.9f && quietMs > 5200) { lidTo = 0.06f; quietMs = 0; }
                else if (lid < 0.12f) lidTo = 1f;
            }
            Invalidate();
        }

        private static Color Mix(Color from, Color to, float t)
        {
            return Color.FromArgb(
                (int)(from.A + ((to.A - from.A) * t)),
                (int)(from.R + ((to.R - from.R) * t)),
                (int)(from.G + ((to.G - from.G) * t)),
                (int)(from.B + ((to.B - from.B) * t)));
        }

        /// <summary>
        /// The mandala ships inside the executable, so no theme file has to survive on disk for
        /// the centre piece to draw.
        /// </summary>
        private static Image LoadMandala()
        {
            try
            {
                using (Stream stream = System.Reflection.Assembly
                    .GetExecutingAssembly()
                    .GetManifestResourceStream("SwissArmyVpn.Mandala.jpg"))
                {
                    if (stream == null) return null;
                    using (Image loaded = Image.FromStream(stream))
                        return new Bitmap(loaded);
                }
            }
            catch
            {
                // The eye still draws without it; only the surround is lost.
                return null;
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) lidTimer.Stop();
            else if (!frozen && lid != lidTo) lidTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float size = Math.Min(Width, Height);
            float centreX = Width / 2f;
            float centreY = Height / 2f;
            Color accent = wash;

            DrawMandala(graphics, accent, size, centreX, centreY);

            float reach = size * 0.29f;
            float lift = reach * 0.62f * lid;
            DrawEye(graphics, accent, centreX, centreY, reach, lift, lid);
        }

        private void DrawMandala(Graphics graphics, Color accent, float size, float centreX, float centreY)
        {
            if (mandala == null) return;

            float extent = size * 0.98f;
            RectangleF target = new RectangleF(
                centreX - (extent / 2f),
                centreY - (extent / 2f),
                extent,
                extent);

            // Collapse the artwork to luminance, then re-tint it to the verdict colour so a green
            // reading never shows magenta fringing from the source art.
            float red = accent.R / 255f;
            float green = accent.G / 255f;
            float blue = accent.B / 255f;
            System.Drawing.Imaging.ColorMatrix matrix = new System.Drawing.Imaging.ColorMatrix(new float[][]
            {
                new float[] { 0.299f * red, 0.299f * green, 0.299f * blue, 0f, 0f },
                new float[] { 0.587f * red, 0.587f * green, 0.587f * blue, 0f, 0f },
                new float[] { 0.114f * red, 0.114f * green, 0.114f * blue, 0f, 0f },
                new float[] { 0f, 0f, 0f, 0.88f, 0f },
                new float[] { 0f, 0f, 0f, 0f, 1f }
            });
            using (System.Drawing.Imaging.ImageAttributes attributes =
                new System.Drawing.Imaging.ImageAttributes())
            {
                attributes.SetColorMatrix(matrix);
                graphics.DrawImage(
                    mandala,
                    new Rectangle((int)target.X, (int)target.Y, (int)target.Width, (int)target.Height),
                    0, 0, mandala.Width, mandala.Height,
                    GraphicsUnit.Pixel,
                    attributes);
            }
        }

        private static void DrawEye(
            Graphics graphics,
            Color accent,
            float centreX,
            float centreY,
            float reach,
            float lift,
            float openness)
        {
            using (GraphicsPath lens = new GraphicsPath())
            {
                lens.AddBezier(
                    centreX - reach, centreY,
                    centreX - (reach * 0.5f), centreY - lift,
                    centreX + (reach * 0.5f), centreY - lift,
                    centreX + reach, centreY);
                lens.AddBezier(
                    centreX + reach, centreY,
                    centreX + (reach * 0.5f), centreY + lift,
                    centreX - (reach * 0.5f), centreY + lift,
                    centreX - reach, centreY);
                lens.CloseFigure();

                if (openness > 0.2f)
                {
                    Region saved = graphics.Clip;
                    graphics.SetClip(lens, CombineMode.Intersect);

                    using (SolidBrush sclera = new SolidBrush(Color.FromArgb(232, 6, 8, 12)))
                        graphics.FillPath(sclera, lens);

                    float iris = reach * 0.42f;
                    using (SolidBrush irisBrush = new SolidBrush(Color.FromArgb(216, accent)))
                        graphics.FillEllipse(
                            irisBrush, centreX - iris, centreY - iris, iris * 2f, iris * 2f);

                    float pupil = iris * 0.46f;
                    using (SolidBrush pupilBrush = new SolidBrush(Color.FromArgb(250, 4, 5, 8)))
                        graphics.FillEllipse(
                            pupilBrush, centreX - pupil, centreY - pupil, pupil * 2f, pupil * 2f);

                    float glint = iris * 0.24f;
                    using (SolidBrush glintBrush = new SolidBrush(Color.FromArgb(150, 245, 248, 255)))
                        graphics.FillEllipse(
                            glintBrush,
                            centreX - (iris * 0.52f) - glint,
                            centreY - (iris * 0.52f) - glint,
                            glint * 2f,
                            glint * 2f);

                    graphics.Clip = saved;
                }

                using (Pen outline = new Pen(Color.FromArgb(244, accent), Math.Max(1.6f, reach * 0.1f)))
                {
                    outline.LineJoin = LineJoin.Round;
                    graphics.DrawPath(outline, lens);
                }
            }

            // Lashes only when shut, so the closed state cannot be mistaken for a thin open eye.
            if (openness > 0.2f) return;
            using (Pen lash = new Pen(Color.FromArgb(200, accent), Math.Max(1.2f, reach * 0.06f)))
            {
                lash.StartCap = LineCap.Round;
                lash.EndCap = LineCap.Round;
                for (int index = -2; index <= 2; index++)
                {
                    float offset = index * (reach * 0.34f);
                    float drop = reach * (0.3f - (Math.Abs(index) * 0.05f));
                    graphics.DrawLine(
                        lash,
                        centreX + offset,
                        centreY + (reach * 0.06f),
                        centreX + (offset * 1.16f),
                        centreY + (reach * 0.06f) + drop);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (lidTimer != null)
                {
                    lidTimer.Stop();
                    lidTimer.Tick -= StepLid;
                    lidTimer.Dispose();
                }
                if (mandala != null) mandala.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
