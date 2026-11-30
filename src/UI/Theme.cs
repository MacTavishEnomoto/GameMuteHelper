using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using GameMuteHelper.Win32;

namespace GameMuteHelper.UI
{
    internal static class Theme
    {
        public static float Scale = 1.0f;

        public static int S(int px)
        {
            return (int)Math.Round(px * Scale);
        }

        public static void InitScale(Control ctrl)
        {
            try
            {
                using (Graphics g = ctrl.CreateGraphics())
                {
                    Scale = g.DpiX / 96f;
                }
            }
            catch
            {
                Scale = 1.0f;
            }
            if (Scale < 1.0f) Scale = 1.0f;
        }

        // Flat Minimalist Neutral Palette
        public static readonly Color Bg = Color.FromArgb(250, 250, 250);
        public static readonly Color Surface = Color.FromArgb(255, 255, 255);
        public static readonly Color CardBg = Color.FromArgb(255, 255, 255);
        public static readonly Color CardHover = Color.FromArgb(248, 248, 249);
        public static readonly Color InputBg = Color.FromArgb(244, 244, 245);
        public static readonly Color InputHover = Color.FromArgb(232, 232, 236);
        public static readonly Color Border = Color.FromArgb(234, 234, 236);
        public static readonly Color BorderHover = Color.FromArgb(209, 209, 214);

        public static readonly Color Text = Color.FromArgb(24, 24, 27);
        public static readonly Color TextMuted = Color.FromArgb(113, 113, 122);
        public static readonly Color TextDim = Color.FromArgb(161, 161, 170);

        public static readonly Color Accent = Color.FromArgb(24, 24, 27);
        public static readonly Color AccentHover = Color.FromArgb(52, 52, 58);
        public static readonly Color AccentSoft = Color.FromArgb(244, 244, 245);

        public static readonly Color Green = Color.FromArgb(22, 163, 74);
        public static readonly Color GreenSoft = Color.FromArgb(240, 253, 244);

        public static readonly Color Amber = Color.FromArgb(180, 83, 9);
        public static readonly Color AmberSoft = Color.FromArgb(254, 243, 199);

        public static readonly Color Red = Color.FromArgb(220, 38, 38);
        public static readonly Color RedSoft = Color.FromArgb(254, 242, 242);

        public static readonly Font FontBrand = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
        public static readonly Font FontHeading = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font FontBody = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Regular);
        public static readonly Font FontBodyBold = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
        public static readonly Font FontSmall = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular);
        public static readonly Font FontSmallBold = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold);

        public static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Icon CreateAppIcon(Color accentColor, bool mutedSlash)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (GraphicsPath bgPath = RoundedRect(new Rectangle(2, 2, 28, 28), 8))
                using (SolidBrush bg = new SolidBrush(accentColor))
                using (SolidBrush fg = new SolidBrush(Color.White))
                using (Pen wave = new Pen(Color.White, 2.2f))
                {
                    g.FillPath(bg, bgPath);

                    Point[] pts = new Point[]
                    {
                        new Point(7, 13), new Point(12, 13), new Point(17, 8),
                        new Point(17, 24), new Point(12, 19), new Point(7, 19)
                    };
                    g.FillPolygon(fg, pts);

                    wave.StartCap = LineCap.Round;
                    wave.EndCap = LineCap.Round;
                    if (mutedSlash)
                    {
                        g.DrawLine(wave, 20, 13, 25, 19);
                        g.DrawLine(wave, 25, 13, 20, 19);
                    }
                    else
                    {
                        g.DrawArc(wave, 15, 11, 8, 10, -50, 100);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }
}
