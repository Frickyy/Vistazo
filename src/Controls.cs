using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Vistazo
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(20, 22, 26), Card = Color.FromArgb(29, 32, 38),
            Field = Color.FromArgb(42, 46, 54), FieldHot = Color.FromArgb(56, 61, 72), Text = Color.FromArgb(236, 238, 242),
            Dim = Color.FromArgb(156, 163, 175), Accent = Color.FromArgb(255, 107, 74), AccentHot = Color.FromArgb(255, 128, 99),
            OnAccent = Color.FromArgb(28, 12, 8), Ok = Color.FromArgb(74, 201, 126);

        public static readonly float Scale = GetScale();
        static float GetScale() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
        public static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static readonly Font Normal = new Font("Segoe UI", 9.5f), Small = new Font("Segoe UI", 8.5f),
            Bold = new Font("Segoe UI Semibold", 10f), Big = new Font("Segoe UI Semibold", 13f);

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void FocusRing(Control c, Graphics g, float rad)
        {
            if (!c.Focused) return;
            using (var p = Round(new RectangleF(1, 1, c.Width - 3, c.Height - 3), rad))
            using (var pen = new Pen(Text, 1.5f)) g.DrawPath(pen, p);
        }
    }

    /// <summary>Base de los controles dibujados a mano.</summary>
    class Widget : Control
    {
        protected bool Hot;
        public event EventHandler Changed;

        public Widget()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.Normal; TabStop = true;
        }
        protected void RaiseChanged() { Invalidate(); if (Changed != null) Changed(this, EventArgs.Empty); }
        protected override void OnMouseEnter(EventArgs e) { Hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
    }

    class Btn : Widget
    {
        public bool Primary;
        bool selected;
        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }

        readonly bool instant;
        /// <param name="instant">Actua al apretar el raton, sin esperar a que se suelte.</param>
        public Btn(string text, bool instant = false)
        {
            Text = text; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.PushButton;
            this.instant = instant;
            if (instant) SetStyle(ControlStyles.StandardClick, false);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (instant && e.Button == MouseButtons.Left) OnClick(EventArgs.Empty);
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool strong = (Primary || Selected) && Enabled;
            Color back = strong ? (Hot ? Theme.AccentHot : Theme.Accent) : (Hot && Enabled ? Theme.FieldHot : Theme.Field);
            Theme.Fill(e.Graphics, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(7), back);
            Theme.FocusRing(this, e.Graphics, Theme.S(7));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, !Enabled ? Theme.Dim : strong ? Theme.OnAccent : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Boton de ventana (minimizar, restaurar, cerrar), como los de Windows.</summary>
    class CaptionBtn : Widget
    {
        readonly Color hot;
        public CaptionBtn(string icon, Color hot)
        {
            Text = icon; this.hot = hot; TabStop = false; AccessibleRole = AccessibleRole.PushButton;
            SetStyle(ControlStyles.Selectable, false);
        }
        protected override void OnMouseDown(MouseEventArgs e) { } // sin quedarse con el teclado
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Hot ? hot : BackColor);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Lo que se ve con un archivo de audio: una nota y el nombre.</summary>
    class SongView : Control
    {
        readonly Font note = new Font("Segoe MDL2 Assets", 54f);
        public SongView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black; ForeColor = Theme.Text; Font = Theme.Big;
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            int m = Theme.S(40), wide = Math.Max(1, Width - 2 * m), icon = Theme.S(84), gap = Theme.S(22), line = Theme.S(28);
            int lines = TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(wide, 0), flags | TextFormatFlags.WordBreak).Height > line * 3 / 2 ? 2 : 1;
            int y = (Height - icon - gap - lines * line) / 2;
            TextRenderer.DrawText(e.Graphics, "\uE8D6", note, new Rectangle(0, y, Width, icon), Theme.Accent, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(m, y + icon + gap, wide, lines * line), ForeColor, flags | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        }
    }

    /// <summary>Deslizador por pasos: los valores no tienen que estar repartidos por igual.</summary>
    class Slider : Widget
    {
        readonly int[] steps;
        int value;
        public int Value { get { return value; } set { this.value = value; Invalidate(); } }

        public Slider(int[] steps) { this.steps = steps; value = steps[0]; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.Slider; }

        float Position
        {
            get
            {
                if (value <= steps[0]) return 0;
                for (int i = 1; i < steps.Length; i++)
                    if (value <= steps[i]) return (i - 1 + (value - steps[i - 1]) / (float)(steps[i] - steps[i - 1])) / (steps.Length - 1);
                return 1;
            }
        }

        int Pad { get { return Theme.S(9); } }

        void FromMouse(int x)
        {
            int i = (int)Math.Round((x - Pad) / (float)(Width - 2 * Pad) * (steps.Length - 1));
            Go(steps[Theme.Clamp(i, 0, steps.Length - 1)]);
        }
        void Go(int v) { if (v != value) { value = v; RaiseChanged(); } }
        void Step(int dir)
        {
            if (dir > 0) { foreach (int s in steps) if (s > value) { Go(s); return; } }
            else for (int i = steps.Length - 1; i >= 0; i--) if (steps[i] < value) { Go(steps[i]); return; }
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) FromMouse(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) FromMouse(e.X); base.OnMouseMove(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Right) Step(1);
            if (e.KeyCode == Keys.Left) Step(-1);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float y = Height / 2f, w = Width - 2 * Pad, x = Pad + w * Position, t = Theme.S(4), r = Theme.S(8);
            Theme.Fill(e.Graphics, new RectangleF(Pad, y - t / 2, w, t), t / 2, Theme.FieldHot);
            if (x > Pad + t) Theme.Fill(e.Graphics, new RectangleF(Pad, y - t / 2, x - Pad, t), t / 2, Theme.Accent);
            using (var b = new SolidBrush(Hot ? Theme.AccentHot : Theme.Accent)) e.Graphics.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
            if (Focused) using (var pen = new Pen(Theme.Text, 1.5f)) e.Graphics.DrawEllipse(pen, x - r, y - r, 2 * r, 2 * r);
        }
    }
}
