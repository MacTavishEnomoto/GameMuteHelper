using System;
using System.Drawing;
using System.Windows.Forms;

namespace GameMuteHelper.UI.Controls
{
    internal sealed class WheelScrollFilter : IMessageFilter
    {
        private const int WM_MOUSEWHEEL = 0x020A;

        private readonly Form _form;
        private readonly Panel _host;

        public WheelScrollFilter(Form form, Panel host)
        {
            _form = form;
            _host = host;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            if (_form == null || _form.IsDisposed || !_form.Visible) return false;
            if (_host == null || _host.IsDisposed || !_host.VerticalScroll.Visible) return false;

            Point pt = Control.MousePosition;
            Rectangle hostRect = _host.Parent != null
                ? _host.Parent.RectangleToScreen(_host.Bounds)
                : _host.RectangleToScreen(_host.ClientRectangle);
            if (!hostRect.Contains(pt)) return false;

            int delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xffff));
            if (delta == 0) return false;
            int notchStep = Math.Max(36, _host.Font.Height * 3);
            int move = (int)Math.Round(notchStep * (delta / 120.0));
            if (move == 0) move = delta > 0 ? 12 : -12;

            int curDown = -_host.AutoScrollPosition.Y;
            int newDown = curDown - move;
            int maxDown = Math.Max(0, _host.VerticalScroll.Maximum - _host.VerticalScroll.LargeChange + 1);
            if (newDown < 0) newDown = 0;
            if (newDown > maxDown) newDown = maxDown;
            Point cur = _host.AutoScrollPosition;
            _host.AutoScrollPosition = new Point(-cur.X, newDown);
            return true;
        }
    }
}
