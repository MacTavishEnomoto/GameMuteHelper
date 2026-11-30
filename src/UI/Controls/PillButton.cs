using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal enum PillStyle { Subtle, Accent, Ghost, DangerIcon }

    internal class PillButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private PillStyle _style = PillStyle.Subtle;
        private int _radius = 6;

        public PillStyle Style
        {
            get { return _style; }
            set { _style = value; Invalidate(); }
        }

        public int CornerRadius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(Theme.S(92), Theme.S(30));
            Font = Theme.FontBody;
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { if (Enabled) { _hovered = true; Invalidate(); } base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (Enabled && e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (_pressed) { _pressed = false; Invalidate(); } base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = Color.Transparent;
            Color border = Color.Transparent;
            Color fg = Theme.Text;

            if (!Enabled)
            {
                if (_style == PillStyle.Subtle)
                {
                    fill = Theme.Bg;
                    border = Theme.Border;
                }
                fg = Theme.TextDim;
            }
            else if (_style == PillStyle.Accent)
            {
                fill = _pressed ? Color.FromArgb(12, 12, 14) : (_hovered ? Theme.AccentHover : Theme.Accent);
                fg = Color.White;
            }
            else if (_style == PillStyle.Subtle)
            {
                fill = _pressed ? Theme.InputHover : (_hovered ? Theme.InputBg : Theme.Surface);
                border = _hovered ? Theme.BorderHover : Theme.Border;
                fg = Theme.Text;
            }
            else if (_style == PillStyle.DangerIcon)
            {
                fill = _hovered ? Theme.RedSoft : Color.Transparent;
                fg = _hovered ? Theme.Red : Theme.TextDim;
            }
            else
            {
                fill = _hovered ? Theme.InputBg : Color.Transparent;
                fg = _hovered ? Theme.Text : Theme.TextMuted;
            }

            using (GraphicsPath p = Theme.RoundedRect(r, Theme.S(_radius)))
            {
                if (fill != Color.Transparent)
                {
                    using (SolidBrush br = new SolidBrush(fill)) g.FillPath(br, p);
                }
                if (border != Color.Transparent)
                {
                    using (Pen pen = new Pen(border, 1f)) g.DrawPath(pen, p);
                }
            }

            if (_style == PillStyle.DangerIcon)
            {
                int cx = Width / 2;
                int cy = Height / 2;
                int arm = Math.Max(4, Theme.S(4));
                using (Pen xPen = new Pen(fg, Math.Max(1.5f, 1.5f * Theme.Scale)))
                {
                    xPen.StartCap = LineCap.Round;
                    xPen.EndCap = LineCap.Round;
                    g.DrawLine(xPen, cx - arm, cy - arm, cx + arm, cy + arm);
                    g.DrawLine(xPen, cx + arm, cy - arm, cx - arm, cy + arm);
                }
                return;
            }

            TextRenderer.DrawText(g, Text, Font, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
