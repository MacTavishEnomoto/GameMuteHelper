using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal class SearchInput : Panel
    {
        private readonly TextBox _tb;
        private bool _focused;
        private string _lastQuery = "";
        private const string Placeholder = "搜索游戏、进程名或窗口标题...";

        public event EventHandler QueryChanged;

        public string Query
        {
            get
            {
                if (_tb.Text == Placeholder) return "";
                return _tb.Text.Trim();
            }
        }

        public SearchInput()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(Theme.S(320), Theme.S(30));
            BackColor = Theme.Bg;
            Cursor = Cursors.IBeam;
            Padding = new Padding(Theme.S(30), Theme.S(6), Theme.S(10), Theme.S(4));

            _tb = new TextBox();
            _tb.BorderStyle = BorderStyle.None;
            _tb.BackColor = Theme.Surface;
            _tb.ForeColor = Theme.TextDim;
            _tb.Font = Theme.FontBody;
            _tb.Dock = DockStyle.Fill;
            _tb.Text = Placeholder;

            _tb.GotFocus += (s, e) =>
            {
                _focused = true;
                if (_tb.Text == Placeholder)
                {
                    _tb.Text = "";
                    _tb.ForeColor = Theme.Text;
                }
                Invalidate();
            };
            _tb.LostFocus += (s, e) =>
            {
                _focused = false;
                if (string.IsNullOrWhiteSpace(_tb.Text))
                {
                    _tb.Text = Placeholder;
                    _tb.ForeColor = Theme.TextDim;
                }
                Invalidate();
            };
            _tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && _tb.Text != Placeholder && _tb.Text.Length > 0)
                {
                    e.SuppressKeyPress = true;
                    _tb.Text = "";
                }
            };
            _tb.TextChanged += (s, e) =>
            {
                string q = Query;
                if (string.Equals(q, _lastQuery, StringComparison.Ordinal)) return;
                _lastQuery = q;
                if (QueryChanged != null) QueryChanged(this, EventArgs.Empty);
            };
            Click += (s, e) => _tb.Focus();
            Controls.Add(_tb);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath p = Theme.RoundedRect(r, Theme.S(6)))
            using (SolidBrush br = new SolidBrush(Theme.Surface))
            using (Pen bd = new Pen(_focused ? Theme.Accent : Theme.Border, _focused ? 1.2f : 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(bd, p);
            }

            int ix = Theme.S(10);
            int iy = (Height - Theme.S(11)) / 2;
            int id = Theme.S(8);
            using (Pen iconPen = new Pen(_focused ? Theme.Accent : Theme.TextDim, Math.Max(1.4f, 1.4f * Theme.Scale)))
            {
                iconPen.StartCap = LineCap.Round;
                iconPen.EndCap = LineCap.Round;
                g.DrawEllipse(iconPen, ix, iy, id, id);
                g.DrawLine(iconPen, ix + id - 1, iy + id - 1, ix + id + Theme.S(3), iy + id + Theme.S(3));
            }
        }
    }
}
