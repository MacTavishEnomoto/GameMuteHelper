using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal class SpinnerInput : Control
    {
        private int _value;
        private int _min = 1;
        private int _max = 100;
        private int _step = 5;
        private string _suffix = "";
        private bool _hovered;
        private bool _hoverUp;
        private bool _hoverDown;
        private bool _pressedUp;
        private bool _pressedDown;
        private bool _editing;

        private System.Windows.Forms.Timer _repeatTimer;

        public event EventHandler ValueChanged;
        public event EventHandler EditCommitted;

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Clamp(value);
                if (_value == v) return;
                _value = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        public int Minimum
        {
            get { return _min; }
            set { _min = value; _value = Clamp(_value); Invalidate(); }
        }

        public int Maximum
        {
            get { return _max; }
            set { _max = value; _value = Clamp(_value); Invalidate(); }
        }

        public int Step
        {
            get { return _step; }
            set { if (value > 0) _step = value; }
        }

        public string Suffix
        {
            get { return _suffix; }
            set { _suffix = value ?? ""; Invalidate(); }
        }

        public SpinnerInput()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(Theme.S(60), Theme.S(26));
            Font = Theme.FontSmallBold;
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
            TabStop = false;

            _repeatTimer = new System.Windows.Forms.Timer();
            _repeatTimer.Interval = 350;
            _repeatTimer.Tick += delegate
            {
                if (_repeatTimer != null && _repeatTimer.Interval != 100) _repeatTimer.Interval = 100;
                if (_pressedUp) Bump(_step);
                else if (_pressedDown) Bump(-_step);
            };
        }

        private int Clamp(int v)
        {
            if (v < _min) v = _min;
            if (v > _max) v = _max;
            return v;
        }

        private int ArrowWidth() { return Math.Max(Theme.S(10), FontHeight / 2); }

        private Rectangle UpRect()
        {
            int aw = ArrowWidth();
            return new Rectangle(Width - aw - Theme.S(4), Theme.S(3), aw, (Height - Theme.S(6)) / 2);
        }

        private Rectangle DownRect()
        {
            int aw = ArrowWidth();
            int half = (Height - Theme.S(6)) / 2;
            return new Rectangle(Width - aw - Theme.S(4), Theme.S(3) + half + 1, aw, half);
        }

        private Rectangle ValueRect()
        {
            int aw = ArrowWidth();
            return new Rectangle(Theme.S(4), 1, Width - aw - Theme.S(10), Height - 2);
        }

        private void Bump(int delta)
        {
            if (_editing) return;
            int old = _value;
            int next;
            if (delta > 0)
            {
                // 对齐步进：1 -> 5 -> 10 -> 15 ...
                next = ((_value / _step) + 1) * _step;
            }
            else
            {
                // 对齐步进：15 -> 10 -> 5 -> 1
                next = ((_value - 1) / _step) * _step;
                if (next < _min) next = _min;
            }
            Value = next;
            if (_value != old && EditCommitted != null) EditCommitted(this, EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (!Enabled) { base.OnMouseEnter(e); return; }
            _hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _hoverUp = false;
            _hoverDown = false;
            _pressedUp = false;
            _pressedDown = false;
            if (_repeatTimer != null) _repeatTimer.Stop();
            if (!IsDisposed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Enabled) { base.OnMouseMove(e); return; }
            bool hu = UpRect().Contains(e.Location);
            bool hd = DownRect().Contains(e.Location);
            if (hu != _hoverUp || hd != _hoverDown)
            {
                _hoverUp = hu;
                _hoverDown = hd;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            Focus();

            if (UpRect().Contains(e.Location))
            {
                _pressedUp = true;
                Bump(_step);
                if (!IsDisposed && _repeatTimer != null)
                {
                    _repeatTimer.Interval = 350;
                    _repeatTimer.Start();
                    Invalidate();
                }
            }
            else if (DownRect().Contains(e.Location))
            {
                _pressedDown = true;
                Bump(-_step);
                if (!IsDisposed && _repeatTimer != null)
                {
                    _repeatTimer.Interval = 350;
                    _repeatTimer.Start();
                    Invalidate();
                }
            }
            else if (ValueRect().Contains(e.Location))
            {
                BeginEdit();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool wasRepeat = _pressedUp || _pressedDown;
            _pressedUp = false;
            _pressedDown = false;
            if (_repeatTimer != null) _repeatTimer.Stop();
            if (wasRepeat && !IsDisposed) Invalidate();
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Up) { Bump(_step); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { Bump(-_step); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { BeginEdit(); e.Handled = true; }
        }

        private void BeginEdit()
        {
            if (_editing || !Enabled) return;
            _editing = true;

            Rectangle vr = ValueRect();
            TextBox tb = new TextBox();
            tb.BorderStyle = BorderStyle.None;
            tb.BackColor = Theme.Surface;
            tb.ForeColor = Theme.Text;
            tb.Font = Theme.FontSmallBold;
            tb.TextAlign = HorizontalAlignment.Center;
            tb.MaxLength = 4;
            tb.Text = _value.ToString();
            tb.SetBounds(vr.X, vr.Y + (vr.Height - tb.PreferredHeight) / 2, vr.Width, tb.PreferredHeight);
            Controls.Add(tb);
            tb.BringToFront();
            tb.Focus();
            tb.SelectAll();

            bool done = false;
            EventHandler commit = delegate
            {
                if (done) return;
                done = true;
                int v;
                if (!int.TryParse(tb.Text.Trim().TrimEnd('%'), out v)) v = _value;
                int old = _value;
                tb.Dispose();
                _editing = false;
                Controls.Remove(tb);
                Value = v;
                Invalidate();
                if (_value != old && EditCommitted != null) EditCommitted(this, EventArgs.Empty);
            };
            EventHandler cancel = delegate
            {
                if (done) return;
                done = true;
                tb.Dispose();
                _editing = false;
                Controls.Remove(tb);
                Invalidate();
            };

            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(null, EventArgs.Empty); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; cancel(null, EventArgs.Empty); }
            };
            tb.LostFocus += (s, e) => commit(null, EventArgs.Empty);

            EditCommitFilter clickFilter = new EditCommitFilter(tb, delegate { commit(null, EventArgs.Empty); });
            Application.AddMessageFilter(clickFilter);

            Form hostForm = FindForm();
            EventHandler onDeactivate = delegate { commit(null, EventArgs.Empty); };
            if (hostForm != null) hostForm.Deactivate += onDeactivate;

            tb.Disposed += (s, e) =>
            {
                Application.RemoveMessageFilter(clickFilter);
                if (hostForm != null) hostForm.Deactivate -= onDeactivate;
            };
        }

        private sealed class EditCommitFilter : IMessageFilter
        {
            private readonly Control _editor;
            private readonly Action _commit;

            public EditCommitFilter(Control editor, Action commit)
            {
                _editor = editor;
                _commit = commit;
            }

            public bool PreFilterMessage(ref Message m)
            {
                const int WM_LBUTTONDOWN = 0x0201;
                const int WM_NCLBUTTONDOWN = 0x00A1;
                if (m.Msg != WM_LBUTTONDOWN && m.Msg != WM_NCLBUTTONDOWN) return false;
                if (_editor.IsDisposed || !_editor.Focused) return false;

                if (m.Msg == WM_LBUTTONDOWN)
                {
                    Control target = Control.FromHandle(m.HWnd);
                    if (target != null && (target == _editor || _editor.Contains(target)))
                    {
                        Point pt = target.PointToClient(Cursor.Position);
                        if (target.ClientRectangle.Contains(pt)) return false;
                    }
                }

                try { _commit(); } catch { }
                return false;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = Enabled ? Theme.Surface : Theme.Bg;
            Color bdColor = !Enabled ? Theme.Border : (_hovered ? Theme.BorderHover : Theme.Border);
            using (GraphicsPath p = Theme.RoundedRect(r, Theme.S(6)))
            using (SolidBrush br = new SolidBrush(fill))
            using (Pen bd = new Pen(bdColor, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(bd, p);
            }

            int sepX = Width - ArrowWidth() - Theme.S(7);
            using (Pen sp = new Pen(Theme.Border, 1f))
            {
                g.DrawLine(sp, sepX, Theme.S(5), sepX, Height - Theme.S(6));
            }

            Rectangle vr = ValueRect();
            Color numColor = Enabled ? Theme.Text : Theme.TextDim;
            if (!_editing)
            {
                TextRenderer.DrawText(g, _value.ToString() + _suffix, Font, vr, numColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            DrawArrow(g, UpRect(), _hoverUp, _pressedUp, true);
            DrawArrow(g, DownRect(), _hoverDown, _pressedDown, false);
        }

        private void DrawArrow(Graphics g, Rectangle r, bool hovered, bool pressed, bool up)
        {
            Color c = !Enabled ? Theme.TextDim : (pressed ? Theme.Accent : (hovered ? Theme.AccentHover : Theme.TextMuted));
            int cx = r.X + r.Width / 2;
            int cy = r.Y + r.Height / 2;
            int half = Math.Max(2, Math.Min(r.Width, r.Height) / 2 - 1);

            using (Pen pen = new Pen(c, Math.Max(1.4f, 1.4f * Theme.Scale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (up)
                {
                    g.DrawLine(pen, cx - half, cy + 1, cx, cy - 1);
                    g.DrawLine(pen, cx, cy - 1, cx + half, cy + 1);
                }
                else
                {
                    g.DrawLine(pen, cx - half, cy - 1, cx, cy + 1);
                    g.DrawLine(pen, cx, cy + 1, cx + half, cy - 1);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_repeatTimer != null) { _repeatTimer.Stop(); _repeatTimer.Dispose(); _repeatTimer = null; }
            }
            base.Dispose(disposing);
        }
    }
}
