using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Launcher
{
    /// <summary>Ferramenta embutida do launcher: muda a resolução da tela, com teste prévio e volta sozinha se não for confirmada.</summary>
    internal static class ResolutionTool
    {
        public const string Title = "Resolução de tela";

        public static void Show(IWin32Window owner, bool preview)
        {
            using (var form = new ResolutionForm(new ResolutionChanger(new WindowsDisplayApi()), preview))
            {
                form.ShowDialog(owner);
            }
        }

        /// <summary>Ícone de monitor desenhado em código (o shell não existe no WinPE).</summary>
        public static Bitmap CreateIcon(int size)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float s = size / 32f;
                using (var frame = new SolidBrush(Color.FromArgb(52, 58, 70)))
                using (var screen = new LinearGradientBrush(new RectangleF(4 * s, 5 * s, 24 * s, 16 * s), Color.FromArgb(90, 190, 255), Color.FromArgb(20, 110, 200), 60f))
                using (var stand = new SolidBrush(Color.FromArgb(120, 126, 138)))
                {
                    g.FillRectangle(frame, 2 * s, 3 * s, 28 * s, 20 * s);
                    g.FillRectangle(screen, 4 * s, 5 * s, 24 * s, 16 * s);
                    g.FillRectangle(stand, 13 * s, 23 * s, 6 * s, 3 * s);
                    g.FillRectangle(stand, 9 * s, 26 * s, 14 * s, 2.5f * s);
                }

                using (var arrow = new Pen(Color.White, Math.Max(1.5f, 1.6f * s)))
                {
                    g.DrawLine(arrow, 8 * s, 17 * s, 24 * s, 9 * s);
                    g.DrawLine(arrow, 24 * s, 9 * s, 24 * s, 13 * s);
                    g.DrawLine(arrow, 24 * s, 9 * s, 20 * s, 9 * s);
                }
            }

            return bitmap;
        }
    }

    internal sealed class ResolutionForm : Form
    {
        private readonly ResolutionChanger _changer;
        private readonly bool _preview;
        private readonly ListBox _list = new ListBox();
        private readonly Label _current = new Label();
        private readonly Button _apply = new Button();
        private readonly Button _largest = new Button();

        public ResolutionForm(ResolutionChanger changer, bool preview)
        {
            _changer = changer;
            _preview = preview;

            Text = ResolutionTool.Title;
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(360, 362);

            var intro = new Label { Left = 12, Top = 10, Width = 336, Height = 50, Text = "Escolha a resolução e clique em Aplicar. Se a imagem não aparecer ou você não confirmar, a resolução anterior volta sozinha." };
            _current.SetBounds(12, 64, 336, 20);
            _list.SetBounds(12, 88, 336, 180);
            _list.DoubleClick += (s, e) => ApplySelected();
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();

            _apply.SetBounds(12, 280, 108, 30);
            _apply.Text = "Aplicar";
            _apply.Click += (s, e) => ApplySelected();
            _largest.SetBounds(126, 280, 138, 30);
            _largest.Text = "Maior resolução";
            _largest.Click += (s, e) => SelectLargest();
            var close = new Button { Left = 270, Top = 280, Width = 78, Height = 30, Text = "Fechar", DialogResult = DialogResult.Cancel };
            CancelButton = close;
            var note = new Label { Left = 12, Top = 316, Width = 336, Height = 38, ForeColor = Color.DimGray };
            note.Text = preview ? "Modo de teste: a troca real fica desligada." : "Só aparecem as resoluções que o driver de vídeo oferece.";

            Controls.AddRange(new Control[] { intro, _current, _list, _apply, _largest, close, note });
            Fill();
            ActiveControl = _list;
            if (_list.Items.Count <= 1 && !preview)
            {
                note.Text = "Este driver de vídeo só oferece esta resolução. Para mais opções é preciso o driver da placa de vídeo.";
            }
        }

        private void Fill()
        {
            var now = _changer.Current();
            _current.Text = now == null ? "Resolução atual: desconhecida" : "Resolução atual: " + now;
            _list.Items.Clear();
            foreach (var mode in _changer.Available())
            {
                var index = _list.Items.Add(mode);
                if (now != null && mode.SameSize(now))
                {
                    _list.SelectedIndex = index;
                }
            }

            if (_list.SelectedIndex < 0 && _list.Items.Count > 0)
            {
                _list.SelectedIndex = 0;
            }

            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var has = _list.SelectedItem != null;
            _apply.Enabled = has && !_preview && _list.Items.Count > 1;
            _largest.Enabled = _list.Items.Count > 1 && !_preview;
        }

        private void SelectLargest()
        {
            if (_list.Items.Count > 0)
            {
                _list.SelectedIndex = 0; // a lista vai da maior para a menor
                ApplySelected();
            }
        }

        private void ApplySelected()
        {
            var target = _list.SelectedItem as DisplayMode;
            if (target == null || _preview)
            {
                return;
            }

            var result = _changer.TryChange(target);
            switch (result.Outcome)
            {
                case ChangeOutcome.Unchanged:
                    MessageBox.Show(this, "Esta já é a resolução atual.", ResolutionTool.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                case ChangeOutcome.Rejected:
                    MessageBox.Show(this, "A resolução " + target + " não é compatível com este monitor/driver. Nada foi alterado.", ResolutionTool.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    break;
                case ChangeOutcome.FailedRestored:
                    MessageBox.Show(this, "Não foi possível aplicar " + target + ". A resolução anterior foi mantida.", ResolutionTool.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    break;
                case ChangeOutcome.FailedNotRestored:
                    MessageBox.Show(this, "Não foi possível aplicar " + target + " nem restaurar a anterior. Tente outra resolução.", ResolutionTool.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    break;
                case ChangeOutcome.Applied:
                    ConfirmOrRevert(result);
                    break;
            }

            Fill();
        }

        private void ConfirmOrRevert(ChangeResult applied)
        {
            // A decisão (sem "manter" = voltar) fica no ResolutionChanger; aqui só se pergunta.
            var outcome = _changer.ConfirmOrRevert(applied, () =>
            {
                using (var confirm = new ConfirmResolutionForm(15))
                {
                    return confirm.ShowDialog() == DialogResult.Yes;
                }
            });

            if (outcome == ConfirmOutcome.RevertFailed)
            {
                MessageBox.Show(this, "Não foi possível voltar para " + applied.Previous + ". Escolha outra resolução na lista.", ResolutionTool.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    /// <summary>"Manter esta resolução?" com contagem regressiva: sem resposta (ou Esc) = reverter.</summary>
    internal sealed class ConfirmResolutionForm : Form
    {
        private readonly Label _text = new Label();
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly ConfirmCountdown _countdown;

        public ConfirmResolutionForm(int seconds)
        {
            _countdown = new ConfirmCountdown(seconds);
            Text = ResolutionTool.Title;
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(340, 120);

            _text.SetBounds(12, 12, 316, 56);
            var keep = new Button { Left = 60, Top = 76, Width = 100, Height = 30, Text = "Manter", DialogResult = DialogResult.Yes };
            var revert = new Button { Left = 180, Top = 76, Width = 100, Height = 30, Text = "Reverter", DialogResult = DialogResult.No };
            AcceptButton = keep;
            CancelButton = revert;
            Controls.AddRange(new Control[] { _text, keep, revert });
            UpdateText();
            _timer.Tick += (s, e) =>
            {
                if (_countdown.Tick())
                {
                    DialogResult = DialogResult.No; // tempo esgotado = reverter
                    return;
                }

                UpdateText();
            };
            Shown += (s, e) => _timer.Start();
        }

        private void UpdateText()
        {
            _text.Text = _countdown.Text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
