using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal class ToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(Theme.S(34), Theme.S(18));
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left) Checked = !Checked;
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle track = new Rectangle(1, 1, Width - 3, Height - 3);
            Color trackColor;
            if (!Enabled)
                trackColor = Color.FromArgb(234, 234, 236);
            else if (_checked)
                trackColor = _hovered ? Theme.AccentHover : Theme.Accent;
            else
                trackColor = _hovered ? Color.FromArgb(196, 196, 202) : Color.FromArgb(216, 216, 222);

            using (GraphicsPath p = Theme.RoundedRect(track, track.Height / 2))
            using (SolidBrush br = new SolidBrush(trackColor))
            {
                g.FillPath(br, p);
            }

            int pad = Math.Max(2, Theme.S(3));
            int knobSize = Height - pad * 2;
            int knobX = _checked ? (Width - knobSize - pad) : pad;
            Rectangle knob = new Rectangle(knobX, pad, knobSize, knobSize);
            Color knobColor = Enabled ? Color.White : Color.FromArgb(248, 248, 250);
            using (SolidBrush kbr = new SolidBrush(knobColor))
            {
                g.FillEllipse(kbr, knob);
            }
        }
    }
}
