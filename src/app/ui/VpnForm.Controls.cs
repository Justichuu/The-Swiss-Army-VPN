using System.Drawing;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private void HandleDisabledControlToolTip(object sender, MouseEventArgs e)
        {
            Control hovered = GetChildAtPoint(e.Location, GetChildAtPointSkip.Invisible);
            string text;
            if (hovered == null || hovered.Enabled || !controlToolTipText.TryGetValue(hovered, out text))
            {
                if (lastDisabledToolTipControl != null) toolTips.Hide(this);
                lastDisabledToolTipControl = null;
                return;
            }

            if (ReferenceEquals(lastDisabledToolTipControl, hovered)) return;
            lastDisabledToolTipControl = hovered;
            toolTips.Show(text, this, e.X + 12, e.Y + 18, 4500);
        }

        private static Button NewButton(string text, Point location, Color color, Size size)
        {
            Button button = new Button
            {
                Text = text,
                Location = location,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackColor = color,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9f),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(225, 229, 237);
            return button;
        }

        private static Button NewSmallButton(string text, Point location, Size size, Color color)
        {
            Button button = NewButton(text, location, color, size);
            button.Font = new Font("Segoe UI Semibold", 7.25f);
            return button;
        }

        /// <summary>
        /// The window sits on flat black. The centre piece carries the theme, so the field
        /// behind the controls is deliberately empty and every label keeps full contrast.
        /// </summary>
        private static Image LoadThemeBackground(Size clientSize)
        {
            try
            {
                Bitmap rendered = new Bitmap(
                    clientSize.Width,
                    clientSize.Height,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics graphics = Graphics.FromImage(rendered))
                    graphics.Clear(Color.Black);
                return rendered;
            }
            catch
            {
                // A theme that cannot be drawn must never prevent recovery controls from opening.
                return null;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (themeBackground == null)
            {
                base.OnPaintBackground(e);
                return;
            }

            e.Graphics.Clear(BackColor);
            if (themeBackground.Size == ClientSize)
                e.Graphics.DrawImageUnscaled(themeBackground, Point.Empty);
            else
                e.Graphics.DrawImage(themeBackground, ClientRectangle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                monitoringStopped = true;
                monitoringPausedForAction = true;
                CancelLeakProbe();
                if (timer != null)
                {
                    timer.Stop();
                    timer.Dispose();
                }
                if (toolTips != null) toolTips.Dispose();
                if (trayIcon != null) trayIcon.Dispose();
                if (themeBackground != null) themeBackground.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
