using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using GameMuteHelper.Models;

namespace GameMuteHelper.UI.Controls
{
    internal class AppCardControl : Panel
    {
        public string ProcessName { get; private set; }
        public bool IsManagedView { get; private set; }
        public bool IsAlreadyManaged { get; private set; }

        private string _windowTitle;
        private string _statusText;
        private Color _statusFg;
        private Color _statusBg;
        private Image _appIcon;
        private bool _hovered;

        private ToggleSwitch _muteToggle;
        private ToggleSwitch _fpsToggle;
        private SpinnerInput _volumeSpinner;
        private PillButton _actionBtn;
        private PillButton _methodBtn;
        private PillButton _audioBtn;
        private ContextMenuStrip _methodMenu;
        private ContextMenuStrip _audioMenu;
        private ToolStripMenuItem _autoMinMenuItem;

        private bool _autoMinimize = false;
        private string _audioMode = AudioModes.Mute;
        private int _volumePercent = AudioModes.DefaultVolume;
        private int _dividerX;
        private int _controlsLeft;

        public event Action<string, bool, bool> LimitRuleChanged;
        public event Action<string, bool, string, int> AudioRuleChanged;
        public event Action<string> RemoveClicked;
        public event Action<string> AddClicked;

        public AppCardControl(string procName, string title, Image icon, bool isManagedView,
                              AppRule rule, bool alreadyManaged, ToolTip tips)
        {
            ProcessName = procName;
            _windowTitle = title ?? "";
            _appIcon = icon;
            IsManagedView = isManagedView;
            IsAlreadyManaged = alreadyManaged;
            _statusText = "—";
            _statusFg = Theme.TextMuted;
            _statusBg = Theme.InputBg;

            if (rule != null)
            {
                _autoMinimize = rule.MinimizeOnBackground;
                _audioMode = AudioModes.Normalize(rule.AudioMode);
                _volumePercent = rule.EffectiveVolumePercent;
            }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            Height = Theme.S(62);
            BackColor = Theme.Bg;

            if (isManagedView && rule != null)
                BuildManagedControls(rule, tips);
            else
                BuildRunningControls(alreadyManaged);

            EventHandler checkLeave = (s, e) =>
            {
                if (!IsDisposed && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
                {
                    if (_hovered) { _hovered = false; Invalidate(); }
                }
            };
            MouseEnter += (s, e) => { if (!_hovered) { _hovered = true; Invalidate(); } };
            MouseLeave += checkLeave;
            for (int i = 0; i < Controls.Count; i++)
            {
                Controls[i].MouseEnter += (s, e) => { if (!_hovered) { _hovered = true; Invalidate(); } };
                Controls[i].MouseLeave += checkLeave;
            }
        }

        private void BuildManagedControls(AppRule rule, ToolTip tips)
        {
            _muteToggle = new ToggleSwitch();
            _muteToggle.Checked = rule.Mute;
            _muteToggle.CheckedChanged += (s, e) =>
            {
                if (_volumeSpinner != null) _volumeSpinner.Enabled = _muteToggle.Checked;
                Invalidate();
                NotifyAudioChanged();
            };
            Controls.Add(_muteToggle);

            _audioBtn = new PillButton();
            _audioBtn.Style = PillStyle.Subtle;
            _audioBtn.Font = Theme.FontSmall;
            _audioBtn.CornerRadius = 6;
            _audioBtn.Size = new Size(Theme.S(76), Theme.S(26));
            _audioBtn.Text = AudioModes.ShortLabel(_audioMode) + " ▾";
            _audioBtn.Click += (s, e) => ShowAudioMenu();
            if (tips != null) tips.SetToolTip(_audioBtn, "点击切换后台音频方式：完全静音或降低到指定百分比");
            Controls.Add(_audioBtn);

            _volumeSpinner = new SpinnerInput();
            _volumeSpinner.Minimum = AudioModes.MinVolumePercent;
            _volumeSpinner.Maximum = AudioModes.MaxVolumePercent;
            _volumeSpinner.Step = 5;
            _volumeSpinner.Suffix = "%";
            _volumeSpinner.Value = _volumePercent;
            _volumeSpinner.Enabled = _muteToggle.Checked;
            _volumeSpinner.Visible = _audioMode == AudioModes.Attenuate;
            _volumeSpinner.EditCommitted += (s, e) => CommitVolume();
            if (tips != null) tips.SetToolTip(_volumeSpinner, "后台音量百分比：点击数字直接输入，箭头 ±5");
            Controls.Add(_volumeSpinner);

            _fpsToggle = new ToggleSwitch();
            _fpsToggle.Checked = rule.LimitFps;
            _fpsToggle.CheckedChanged += (s, e) =>
            {
                Invalidate();
                NotifyLimitChanged();
            };
            Controls.Add(_fpsToggle);

            _methodBtn = new PillButton();
            _methodBtn.Style = PillStyle.Subtle;
            _methodBtn.Font = Theme.FontSmall;
            _methodBtn.CornerRadius = 6;
            _methodBtn.Size = new Size(Theme.S(60), Theme.S(26));
            _methodBtn.Text = "让路 ▾";
            _methodBtn.Click += (s, e) => ShowMethodMenu();
            if (tips != null) tips.SetToolTip(_methodBtn, "智能让路：后台默认最低单核 + EcoQoS，前台满血加速；点击可开关后台自动最小化");
            Controls.Add(_methodBtn);

            _actionBtn = new PillButton();
            _actionBtn.Size = new Size(Theme.S(26), Theme.S(26));
            _actionBtn.CornerRadius = 6;
            _actionBtn.Style = PillStyle.DangerIcon;
            _actionBtn.Click += (s, e) => { if (RemoveClicked != null) RemoveClicked(ProcessName); };
            if (tips != null) tips.SetToolTip(_actionBtn, "从接管列表中移除");
            Controls.Add(_actionBtn);

            LayoutChildControls();
        }

        private void BuildRunningControls(bool alreadyManaged)
        {
            _actionBtn = new PillButton();
            _actionBtn.Size = new Size(Theme.S(84), Theme.S(30));
            _actionBtn.CornerRadius = 6;
            if (alreadyManaged)
            {
                _actionBtn.Text = "✓ 已接管";
                _actionBtn.Style = PillStyle.Ghost;
                _actionBtn.Enabled = false;
            }
            else
            {
                _actionBtn.Text = "+ 接管";
                _actionBtn.Style = PillStyle.Accent;
                _actionBtn.Click += (s, e) => { if (AddClicked != null) AddClicked(ProcessName); };
            }
            Controls.Add(_actionBtn);
            LayoutChildControls();
        }

        private void ShowAudioMenu()
        {
            if (_audioMenu == null)
            {
                _audioMenu = new ContextMenuStrip();
                _audioMenu.Renderer = new LightMenuRenderer();
                _audioMenu.BackColor = Theme.Surface;
                _audioMenu.ForeColor = Theme.Text;
                _audioMenu.Font = Theme.FontSmall;
                _audioMenu.ShowImageMargin = false;

                ToolStripMenuItem muteItem = new ToolStripMenuItem("完全静音");
                muteItem.Click += (s, e) => ChangeAudioMode(AudioModes.Mute);
                _audioMenu.Items.Add(muteItem);

                ToolStripMenuItem attenItem = new ToolStripMenuItem("降低音量（可设百分比）");
                attenItem.Click += (s, e) => ChangeAudioMode(AudioModes.Attenuate);
                _audioMenu.Items.Add(attenItem);
            }
            _audioMenu.Show(_audioBtn, new Point(0, _audioBtn.Height));
        }

        private void ChangeAudioMode(string mode)
        {
            string m = AudioModes.Normalize(mode);
            if (m == _audioMode) return;

            _audioMode = m;
            bool atten = AudioModes.IsAttenuate(_audioMode);
            if (_audioBtn != null) _audioBtn.Text = AudioModes.ShortLabel(_audioMode) + " ▾";
            if (_volumeSpinner != null)
            {
                _volumeSpinner.Visible = atten;
                _volumeSpinner.Enabled = _muteToggle != null && _muteToggle.Checked;
                if (atten) _volumeSpinner.Value = _volumePercent;
            }
            LayoutChildControls();
            Invalidate();
            NotifyAudioChanged();
        }

        private void CommitVolume()
        {
            if (_volumeSpinner == null || !_volumeSpinner.Visible) return;
            _volumePercent = AudioModes.ClampVolume(_volumeSpinner.Value);
            NotifyAudioChanged();
        }

        private void ShowMethodMenu()
        {
            if (_methodMenu == null)
            {
                _methodMenu = new ContextMenuStrip();
                _methodMenu.Renderer = new LightMenuRenderer();
                _methodMenu.BackColor = Theme.Surface;
                _methodMenu.ForeColor = Theme.Text;
                _methodMenu.Font = Theme.FontSmall;
                _methodMenu.ShowImageMargin = false;

                ToolStripMenuItem desc = new ToolStripMenuItem("智能让路：后台最低单核+EcoQoS / 前台加速");
                desc.Enabled = false;
                _methodMenu.Items.Add(desc);

                _methodMenu.Items.Add(new ToolStripSeparator());
                _autoMinMenuItem = new ToolStripMenuItem("后台自动最小化（大幅降显卡占用）");
                _autoMinMenuItem.Click += (s, e) =>
                {
                    _autoMinimize = !_autoMinimize;
                    _autoMinMenuItem.Checked = _autoMinimize;
                    NotifyLimitChanged();
                };
                _methodMenu.Items.Add(_autoMinMenuItem);
            }
            if (_autoMinMenuItem != null) _autoMinMenuItem.Checked = _autoMinimize;
            _methodMenu.Show(_methodBtn, new Point(0, _methodBtn.Height));
        }

        private void NotifyLimitChanged()
        {
            if (LimitRuleChanged != null && _fpsToggle != null)
            {
                LimitRuleChanged(ProcessName, _fpsToggle.Checked, _autoMinimize);
            }
        }

        private void NotifyAudioChanged()
        {
            if (AudioRuleChanged != null && _muteToggle != null)
            {
                AudioRuleChanged(ProcessName, _muteToggle.Checked, _audioMode, _volumePercent);
            }
        }

        public void UpdateTitle(string title)
        {
            string t = title ?? "";
            if (_windowTitle == t) return;
            _windowTitle = t;
            Invalidate();
        }

        public void UpdateIcon(Image icon)
        {
            if (_appIcon == icon) return;
            _appIcon = icon;
            Invalidate();
        }

        public void SetBadge(AppStatusBadge badge)
        {
            if (badge == null) return;
            Color fg, bg;
            if (badge.Tone == AppStatusTone.Throttled) { fg = Theme.Amber; bg = Theme.AmberSoft; }
            else if (badge.Tone == AppStatusTone.Active) { fg = Theme.Green; bg = Theme.GreenSoft; }
            else { fg = Theme.TextMuted; bg = Theme.InputBg; }

            if (_statusText == badge.Text && _statusFg == fg) return;
            _statusText = badge.Text;
            _statusFg = fg;
            _statusBg = bg;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildControls();
        }

        private void LayoutChildControls()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 0) return;

            if (IsManagedView)
            {
                int gap = Theme.S(6);
                int x = w - Theme.S(12);

                if (_actionBtn != null)
                {
                    x -= _actionBtn.Width;
                    _actionBtn.Location = new Point(x, (h - _actionBtn.Height) / 2);
                    x -= Theme.S(10);
                }

                if (_methodBtn != null)
                {
                    x -= _methodBtn.Width;
                    _methodBtn.Location = new Point(x, (h - _methodBtn.Height) / 2);
                    x -= gap;
                }
                if (_fpsToggle != null)
                {
                    x -= _fpsToggle.Width;
                    _fpsToggle.Location = new Point(x, (h - _fpsToggle.Height) / 2);
                }

                x -= Theme.S(10);
                _dividerX = x;
                x -= Theme.S(10);

                if (_volumeSpinner != null && _volumeSpinner.Visible)
                {
                    x -= _volumeSpinner.Width;
                    _volumeSpinner.Location = new Point(x, (h - _volumeSpinner.Height) / 2);
                    x -= gap;
                }
                if (_audioBtn != null)
                {
                    x -= _audioBtn.Width;
                    _audioBtn.Location = new Point(x, (h - _audioBtn.Height) / 2);
                    x -= gap;
                }
                if (_muteToggle != null)
                {
                    x -= _muteToggle.Width;
                    _muteToggle.Location = new Point(x, (h - _muteToggle.Height) / 2);
                }

                _controlsLeft = x - Theme.S(14);
            }
            else
            {
                _dividerX = 0;
                if (_actionBtn != null)
                {
                    int ax = w - Theme.S(14) - _actionBtn.Width;
                    _actionBtn.Location = new Point(ax, (h - _actionBtn.Height) / 2);
                    _controlsLeft = ax - Theme.S(12);
                }
                else
                {
                    _controlsLeft = w - Theme.S(14);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle card = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath path = Theme.RoundedRect(card, Theme.S(8)))
            using (SolidBrush bg = new SolidBrush(_hovered ? Theme.CardHover : Theme.CardBg))
            using (Pen bd = new Pen(_hovered ? Theme.BorderHover : Theme.Border, 1f))
            {
                g.FillPath(bg, path);
                g.DrawPath(bd, path);
            }

            if (IsManagedView && _dividerX > Theme.S(180))
            {
                int divPad = Theme.S(18);
                using (Pen divPen = new Pen(Theme.Border, 1f))
                {
                    g.DrawLine(divPen, _dividerX, divPad, _dividerX, Height - divPad);
                }
            }

            int icoSize = Theme.S(34);
            Rectangle iconBox = new Rectangle(Theme.S(14), (Height - icoSize) / 2, icoSize, icoSize);
            if (_appIcon != null)
            {
                g.DrawImage(_appIcon, iconBox);
            }
            else
            {
                using (GraphicsPath ip = Theme.RoundedRect(iconBox, Theme.S(7)))
                using (SolidBrush ibr = new SolidBrush(Theme.InputBg))
                {
                    g.FillPath(ibr, ip);
                }
                string initial = string.IsNullOrEmpty(ProcessName) ? "?" : ProcessName.Substring(0, 1).ToUpperInvariant();
                TextRenderer.DrawText(g, initial, Theme.FontHeading, iconBox, Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            int textX = Theme.S(58);
            int rightLimit = _controlsLeft > textX + Theme.S(60) ? _controlsLeft : (Width - Theme.S(16));
            int availW = Math.Max(Theme.S(80), rightLimit - textX);

            string status = _statusText ?? "";
            Size statusSize = TextRenderer.MeasureText(g, status, Theme.FontSmallBold,
                new Size(Theme.S(160), Theme.S(20)), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int pillW = Math.Max(Theme.S(46), Math.Min(Theme.S(160), statusSize.Width + Theme.S(14)));
            int pillH = Theme.S(20);

            Size nameSize = TextRenderer.MeasureText(g, ProcessName ?? "", Theme.FontBodyBold,
                new Size(availW, Theme.S(20)), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int maxNameW = Math.Max(Theme.S(64), availW - pillW - Theme.S(8));
            int drawNameW = Math.Min(nameSize.Width + Theme.S(2), maxNameW);

            Rectangle nameRect = new Rectangle(textX, Theme.S(11), drawNameW, Theme.S(20));
            TextRenderer.DrawText(g, ProcessName, Theme.FontBodyBold, nameRect, Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int pillX = textX + drawNameW + Theme.S(6);
            if (pillX + pillW <= rightLimit + Theme.S(4))
            {
                Rectangle pillRect = new Rectangle(pillX, Theme.S(11), pillW, pillH);
                using (GraphicsPath pp = Theme.RoundedRect(pillRect, Theme.S(5)))
                using (SolidBrush pbr = new SolidBrush(_statusBg))
                {
                    g.FillPath(pbr, pp);
                }
                TextRenderer.DrawText(g, status, Theme.FontSmallBold, pillRect, _statusFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            Rectangle titleRect = new Rectangle(textX, Theme.S(33), availW, Theme.S(18));
            string sub = string.IsNullOrEmpty(_windowTitle) ? (ProcessName + ".exe") : _windowTitle;
            TextRenderer.DrawText(g, sub, Theme.FontSmall, titleRect, Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_methodMenu != null) { _methodMenu.Dispose(); _methodMenu = null; }
                if (_audioMenu != null) { _audioMenu.Dispose(); _audioMenu = null; }
            }
            base.Dispose(disposing);
        }
    }
}
