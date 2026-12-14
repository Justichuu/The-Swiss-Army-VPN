using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    /// <summary>
    /// Tiny GitHub mark. Painted, not a file, so the install layout stays the same.
    /// Clicking it opens Justichuu's profile.
    /// </summary>
    internal sealed class GitHubMark : Control
    {
        internal GitHubMark()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int size = Math.Max(8, Math.Min(Width, Height) - 1);
            float unit = size / 16f;
            float left = (Width - size) / 2f;
            float top = (Height - size) / 2f;

            using (SolidBrush ink = new SolidBrush(ForeColor))
            {
                // Head
                graphics.FillEllipse(ink, left + (3 * unit), top + (4 * unit), 10 * unit, 10 * unit);
                // Ears
                PointF[] leftEar =
                {
                    new PointF(left + (3.2f * unit), top + (7.2f * unit)),
                    new PointF(left + (4.6f * unit), top + (2.2f * unit)),
                    new PointF(left + (7.4f * unit), top + (5.0f * unit))
                };
                PointF[] rightEar =
                {
                    new PointF(left + (12.8f * unit), top + (7.2f * unit)),
                    new PointF(left + (11.4f * unit), top + (2.2f * unit)),
                    new PointF(left + (8.6f * unit), top + (5.0f * unit))
                };
                graphics.FillPolygon(ink, leftEar);
                graphics.FillPolygon(ink, rightEar);
            }
        }
    }
}
