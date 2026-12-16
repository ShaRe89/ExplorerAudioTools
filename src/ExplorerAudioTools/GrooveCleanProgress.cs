using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ExplorerAudioTools;

internal static class GrooveCleanProgress
{
    internal static int? SelectBitrate()
    {
        using var form = new Form
        {
            Text = "ExplorerAudioTools – GrooveClean MP3 encoding",
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(350, 174)
        };
        var question = new Label { Left = 16, Top = 14, Width = 318, Height = 22, Text = "MP3 output bitrate (CBR):" };
        var high = new RadioButton { Left = 16, Top = 40, Width = 150, Checked = true, Text = "320 kbps" };
        var low = new RadioButton { Left = 170, Top = 40, Width = 150, Text = "192 kbps" };
        var note = new Label { Left = 16, Top = 72, Width = 318, Height = 43,
            Text = "Verified output: -clean.mp3 / -clean.wav. Originals will be moved to the Recycle Bin." };
        var start = new Button { Left = 174, Top = 130, Width = 76, Text = "Start", DialogResult = DialogResult.OK };
        var cancel = new Button { Left = 258, Top = 130, Width = 76, Text = "Cancel", DialogResult = DialogResult.Cancel };
        form.Controls.AddRange([question, high, low, note, start, cancel]);
        form.AcceptButton = start; form.CancelButton = cancel;
        return form.ShowDialog() == DialogResult.OK ? (high.Checked ? 320 : 192) : null;
    }

    internal static void Run(GrooveClean.Batch batch, int mp3Bitrate)
    {
        using var form = new Form
        {
            Text = "ExplorerAudioTools – GrooveClean",
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = true,
            ClientSize = new Size(540, 142)
        };
        var label = new Label { Left = 16, Top = 14, Width = 508, Height = 64,
            AutoEllipsis = true, Text = "Preparing audio processing…" };
        var percentage = new Label { Left = 16, Top = 78, Width = 508, Height = 20,
            TextAlign = ContentAlignment.MiddleRight, Text = "—" };
        var bar = new ProgressBar { Left = 16, Top = 101, Width = 508, Height = 20,
            Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Maximum = 1000 };
        form.Controls.Add(label);
        form.Controls.Add(percentage);
        form.Controls.Add(bar);
        Exception? error = null;
        var completed = false;
        form.FormClosing += (_, e) => { if (!completed) e.Cancel = true; };
        form.Shown += async (_, _) =>
        {
            var progress = new Progress<GrooveClean.ProgressUpdate>(update =>
            {
                if (label.IsDisposed) return;
                label.Text = update.Status;
                if (update.Percent is double value)
                {
                    bar.Style = ProgressBarStyle.Continuous;
                    bar.Value = (int)Math.Clamp(Math.Floor(value * 10), 0, bar.Maximum);
                    percentage.Text = value.ToString("0.0", CultureInfo.InvariantCulture) + " %";
                }
                else
                {
                    bar.Style = ProgressBarStyle.Marquee;
                    percentage.Text = "—";
                }
            });
            try { await Task.Run(() => GrooveClean.ApplyBatch(batch, mp3Bitrate, progress)); }
            catch (Exception ex) { error = ex; }
            finally { completed = true; form.Close(); }
        };
        Application.Run(form);
        if (error is not null) throw error;
    }
}
