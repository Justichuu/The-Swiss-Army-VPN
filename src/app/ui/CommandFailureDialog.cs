using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    /// <summary>
    /// A failure the user can only clear by running a command. The command travels with the
    /// exception so the dialog can put it on the clipboard instead of asking anyone to retype it.
    /// </summary>
    internal sealed class CommandRequiredException : InvalidOperationException
    {
        internal readonly string Command;

        internal CommandRequiredException(string message, string command) : base(message)
        {
            Command = command;
        }
    }

    /// <summary>
    /// An error dialog that carries a copyable command. The command is placed on the clipboard as
    /// the dialog appears, and the button repeats that on demand in case another application took
    /// the clipboard first.
    /// </summary>
    internal sealed class CommandFailureDialog : Form
    {
        private const int ContentWidth = 430;

        private readonly string command;
        private readonly Label statusLabel;

        private CommandFailureDialog(string title, string message, string commandText)
        {
            command = commandText;

            Label messageLabel = new Label
            {
                Location = new Point(72, 20),
                Size = new Size(ContentWidth, 10),
                AutoSize = false,
                Text = message
            };
            messageLabel.Height = TextRenderer.MeasureText(
                message,
                messageLabel.Font,
                new Size(ContentWidth, 0),
                TextFormatFlags.WordBreak).Height + 8;

            statusLabel = new Label
            {
                Location = new Point(72, messageLabel.Bottom + 12),
                Size = new Size(ContentWidth, 20),
                AutoSize = false,
                ForeColor = SystemColors.GrayText
            };

            Button copyButton = new Button
            {
                Text = "Copy Command",
                Size = new Size(130, 27),
                Location = new Point(72 + ContentWidth - 130 - 88, statusLabel.Bottom + 12)
            };
            copyButton.Click += delegate { CopyCommand(); };

            Button okButton = new Button
            {
                Text = "OK",
                Size = new Size(80, 27),
                Location = new Point(72 + ContentWidth - 80, statusLabel.Bottom + 12),
                DialogResult = DialogResult.OK
            };

            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AcceptButton = okButton;
            CancelButton = okButton;
            ClientSize = new Size(72 + ContentWidth + 20, okButton.Bottom + 16);
            Controls.Add(messageLabel);
            Controls.Add(statusLabel);
            Controls.Add(copyButton);
            Controls.Add(okButton);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            CopyCommand();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.DrawIcon(SystemIcons.Error, 20, 20);
        }

        /// <summary>
        /// Windows hands the clipboard to one process at a time, so a copy can genuinely fail.
        /// The dialog says which happened rather than claiming a copy that did not occur.
        /// </summary>
        private void CopyCommand()
        {
            try
            {
                Clipboard.SetText(command);
                statusLabel.Text = "Command copied to the clipboard.";
            }
            catch (ExternalException)
            {
                statusLabel.Text = "Windows would not share the clipboard. Type the command instead.";
            }
        }

        internal static void Show(IWin32Window owner, string title, string message, string command)
        {
            using (CommandFailureDialog dialog = new CommandFailureDialog(title, message, command))
                dialog.ShowDialog(owner);
        }
    }
}
