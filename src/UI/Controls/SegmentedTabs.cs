using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal class SegmentedTabs : Control
    {
        private int _selectedIndex;
        private int _hoverIndex = -1;
        private string _tab0 = "已接管";
        private string _tab1 = "运行中";

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (_selectedIndex == value) return;
                _selectedIndex = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public void SetLabels(string tab0, string tab1)
        {
            if (_tab0 == tab0 && _tab1 == tab1) return;
            _tab0 = tab0;
            _tab1 = tab1;
            Invalidate();
        }

        public SegmentedTabs()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(Theme.S(204), Theme.S(30));
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = (e.X < Width / 2) ? 0 : 1;
            if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIndex = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) SelectedIndex = (e.X < Width / 2) ? 0 : 1;
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle outer = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath p = Theme.RoundedRect(outer, Theme.S(7)))
            using (SolidBrush bg = new SolidBrush(Theme.InputBg))
            {
                g.FillPath(bg, p);
            }

            int pad = Theme.S(3);
            int half = (Width - pad * 2) / 2;
            Rectangle r0 = new Rectangle(pad, pad, half, Height - pad * 2);
            Rectangle r1 = new Rectangle(pad + half, pad, Width - pad * 2 - half, Height - pad * 2);

            DrawSegment(g, r0, _tab0, _selectedIndex == 0, _hoverIndex == 0);
            DrawSegment(g, r1, _tab1, _selectedIndex == 1, _hoverIndex == 1);
        }

        private void DrawSegment(Graphics g, Rectangle r, string text, bool active, bool hovered)
        {
            if (active)
            {
                using (GraphicsPath p = Theme.RoundedRect(r, Theme.S(5)))
                using (SolidBrush br = new SolidBrush(Theme.Surface))
                using (Pen bd = new Pen(Theme.Border, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(bd, p);
                }
            }
            Color fg = active ? Theme.Text : (hovered ? Theme.Text : Theme.TextMuted);
            Font f = active ? Theme.FontBodyBold : Theme.FontBody;
            TextRenderer.DrawText(g, text, f, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
