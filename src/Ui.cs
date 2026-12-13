using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSweep
{
    public enum RowKind { Item, Header, Note }

    public sealed class RowButton
    {
        public string Glyph;   // icon font glyph
        public string Text;    // label (shown for text buttons, or when no icon font exists)
        public string Tip;
        public bool Danger;
        public bool Primary;
        public Action Click;
        public bool Disabled;
    }

    public sealed class Row
    {
        public RowKind Kind = RowKind.Item;
        public string Text = "";
        public string SubText;
        public string SizeText;
        public string Badge;          // extra highlighted text, e.g. "+103 GB data"
        public Color Marker = Color.Empty;
        public double Fraction = -1;  // 0..1 small bar, -1 = none
        public Image Icon;
        public string IconGlyph;
        public List<RowButton> Buttons = new List<RowButton>();
        public Action Open;           // double-click / Enter
        public Action Delete;         // Delete key
        public object Tag;
    }

    public sealed class Segment
    {
        public string Label;
        public long Bytes;
        public Color Color;
    }

    public sealed class ViewModel
    {
        public string Title = "";
        public string Subtitle;
        public List<Segment> Bar;     // null = no bar
        public long BarTotal;         // capacity the bar represents
        public string BarRightText;
        public List<Row> Rows = new List<Row>();
        public Func<ViewModel> Rebuild;
        public int Selected;
        public float Scroll;
        public string Key;            // identity used to keep selection after rebuild
    }

    public static class Fmt
    {
        public static string Size(long bytes)
        {
            if (bytes < 0) bytes = 0;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1000 && u < units.Length - 1) { v /= 1024; u++; }
            string f = u == 0 ? "0" : (v >= 100 ? "0.0" : "0.00");
            return v.ToString(f, CultureInfo.CurrentCulture) + " " + units[u];
        }

        public static string Count(long n)
        {
            return n.ToString("N0", CultureInfo.CurrentCulture);
        }
    }

    /// <summary>The whole window is painted by this one control, PlayStation storage-screen style.</summary>
    public sealed class StorageScreen : Control
    {
        // ---------- theme
        static readonly Color BgTop = Color.FromArgb(9, 44, 120);
        static readonly Color BgBottom = Color.FromArgb(3, 17, 62);
        static readonly Color TextMain = Color.FromArgb(245, 248, 255);
        static readonly Color TextDim = Color.FromArgb(170, 190, 228);
        static readonly Color Accent = Color.FromArgb(255, 196, 60);
        static readonly Color DangerC = Color.FromArgb(255, 110, 100);
        public static readonly Color FreeColor = Color.FromArgb(44, 62, 122);

        Font fTitle, fSub, fRow, fRowSub, fSize, fHeader, fSmall, fGlyph, fGlyphBig, fBusy;
        string glyphFamily;
        float s = 1f; // DPI scale

        // ---------- state
        public ViewModel Current;
        readonly Stack<ViewModel> history = new Stack<ViewModel>();
        float scrollTarget;
        int hoverRow = -1;
        Hit hoverHit;
        readonly List<Hit> hits = new List<Hit>();
        readonly Timer anim = new Timer();
        readonly ToolTip tip = new ToolTip();
        string lastTip;
        Bitmap bgCache;

        public List<KeyValuePair<string, Action>> DrivePills = new List<KeyValuePair<string, Action>>();
        public string ActiveDrive;
        public List<RowButton> TopButtons = new List<RowButton>();
        public string StatusText = "";

        // Busy overlay (scanning)
        public bool Busy;
        public string BusyTitle = "", BusyLine1 = "", BusyLine2 = "";
        public double BusyProgress;
        public Action BusyCancel;

        // Banner (e.g. waiting for an uninstaller)
        public string BannerText;
        public List<RowButton> BannerButtons = new List<RowButton>();

        string toast;
        DateTime toastUntil;

        class Hit
        {
            public Rectangle R;
            public int Row = -1;
            public RowButton Btn;
            public Action Act;
            public string Tip;
        }

        public StorageScreen()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            anim.Interval = 15;
            anim.Tick += (o, e) => Animate();
            anim.Start();
            tip.InitialDelay = 400;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            CreateFonts();
        }

        void CreateFonts()
        {
            glyphFamily = null;
            using (var fonts = new InstalledFontCollection())
            {
                foreach (var ff in fonts.Families)
                {
                    if (ff.Name == "Segoe Fluent Icons") { glyphFamily = ff.Name; break; }
                    if (ff.Name == "Segoe MDL2 Assets") glyphFamily = ff.Name;
                }
            }
            fTitle = new Font("Segoe UI Light", 24f);
            fSub = new Font("Segoe UI", 9.5f);
            fRow = new Font("Segoe UI", 11.5f);
            fRowSub = new Font("Segoe UI", 8.5f);
            fSize = new Font("Segoe UI", 11f);
            fHeader = new Font("Segoe UI Semibold", 9f);
            fSmall = new Font("Segoe UI", 9f);
            fBusy = new Font("Segoe UI Light", 20f);
            if (glyphFamily != null)
            {
                fGlyph = new Font(glyphFamily, 11.5f);
                fGlyphBig = new Font(glyphFamily, 14f);
            }
        }

        int S(float v) { return (int)Math.Round(v * s); }

        // ---------- navigation
        public void ShowRoot(ViewModel vm)
        {
            history.Clear();
            SetCurrent(vm);
        }

        public void Navigate(ViewModel vm)
        {
            if (Current != null) history.Push(Current);
            SetCurrent(vm);
        }

        public bool CanGoBack { get { return history.Count > 0; } }

        public void Back()
        {
            if (history.Count == 0) return;
            var prev = history.Pop();
            if (prev.Rebuild != null) prev = RebuildKeeping(prev);
            SetCurrent(prev);
        }

        /// <summary>Rebuilds every view in the stack (after a delete/rescan) while keeping position.</summary>
        public void RefreshAll()
        {
            var list = new List<ViewModel>(history);
            list.Reverse();
            history.Clear();
            foreach (var v in list) history.Push(v.Rebuild != null ? RebuildKeeping(v) : v);
            if (Current != null && Current.Rebuild != null) Current = RebuildKeeping(Current);
            ClampSelection();
            Invalidate();
        }

        ViewModel RebuildKeeping(ViewModel old)
        {
            ViewModel vm;
            try { vm = old.Rebuild(); }
            catch { return old; }
            if (vm == null) return old;
            vm.Rebuild = old.Rebuild;
            vm.Selected = Math.Min(old.Selected, Math.Max(0, vm.Rows.Count - 1));
            vm.Scroll = old.Scroll;
            return vm;
        }

        void SetCurrent(ViewModel vm)
        {
            Current = vm;
            if (vm != null)
            {
                scrollTarget = vm.Scroll;
                ClampSelection();
                if (vm.Rows.Count > 0 && vm.Rows[vm.Selected].Kind != RowKind.Item) MoveSelection(1);
            }
            hoverRow = -1;
            Invalidate();
        }

        void ClampSelection()
        {
            if (Current == null) return;
            if (Current.Selected >= Current.Rows.Count) Current.Selected = Current.Rows.Count - 1;
            if (Current.Selected < 0) Current.Selected = 0;
        }

        public void Toast(string msg)
        {
            toast = msg;
            toastUntil = DateTime.Now.AddSeconds(4.5);
            Invalidate();
        }

        // ---------- layout helpers
        int MarginX { get { return S(64); } }
        int FooterH { get { return S(48); } }

        int HeaderBottom()
        {
            int y = S(112);
            if (Current != null && Current.Bar != null) y += S(44);
            if (!string.IsNullOrEmpty(BannerText)) y += S(54);
            return y;
        }

        int RowHeight(Row r)
        {
            switch (r.Kind)
            {
                case RowKind.Header: return S(46);
                case RowKind.Note: return S(36);
                default: return string.IsNullOrEmpty(r.SubText) ? S(50) : S(60);
            }
        }

        Rectangle ListRect
        {
            get
            {
                int top = HeaderBottom();
                return new Rectangle(0, top, Width, Math.Max(0, Height - top - FooterH));
            }
        }

        int ContentHeight()
        {
            if (Current == null) return 0;
            int h = 0;
            foreach (var r in Current.Rows) h += RowHeight(r) + S(4);
            return h + S(16);
        }

        int RowTop(int index)
        {
            int y = 0;
            for (int i = 0; i < index; i++) y += RowHeight(Current.Rows[i]) + S(4);
            return y;
        }

        float MaxScroll { get { return Math.Max(0, ContentHeight() - ListRect.Height); } }

        void EnsureVisible(int index)
        {
            if (Current == null || index < 0 || index >= Current.Rows.Count) return;
            int top = RowTop(index);
            int h = RowHeight(Current.Rows[index]);
            var lr = ListRect;
            if (top < scrollTarget + S(8)) scrollTarget = Math.Max(0, top - S(8));
            else if (top + h > scrollTarget + lr.Height - S(8)) scrollTarget = top + h - lr.Height + S(8);
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, scrollTarget));
        }

        void Animate()
        {
            if (Current == null) return;
            bool dirty = false;
            float d = scrollTarget - Current.Scroll;
            if (Math.Abs(d) > 0.5f) { Current.Scroll += d * 0.35f; dirty = true; }
            else if (d != 0) { Current.Scroll = scrollTarget; dirty = true; }
            if (toast != null && DateTime.Now > toastUntil) { toast = null; dirty = true; }
            if (Busy) dirty = true;
            if (dirty) Invalidate();
        }

        // ---------- input
        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.Enter: case Keys.Escape: case Keys.Back: case Keys.Delete:
                case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Current == null || Busy) return;
            switch (e.KeyCode)
            {
                case Keys.Down: MoveSelection(1); break;
                case Keys.Up: MoveSelection(-1); break;
                case Keys.PageDown: for (int i = 0; i < 8; i++) MoveSelection(1); break;
                case Keys.PageUp: for (int i = 0; i < 8; i++) MoveSelection(-1); break;
                case Keys.Home: Current.Selected = 0; MoveSelection(0); break;
                case Keys.End: Current.Selected = Current.Rows.Count - 1; MoveSelection(0); break;
                case Keys.Enter: case Keys.Right: OpenSelected(); break;
                case Keys.Escape: case Keys.Back: case Keys.Left: Back(); break;
                case Keys.Delete:
                    {
                        var r = SelectedRow();
                        if (r != null && r.Delete != null) r.Delete();
                        break;
                    }
            }
            e.Handled = true;
        }

        Row SelectedRow()
        {
            if (Current == null || Current.Selected < 0 || Current.Selected >= Current.Rows.Count) return null;
            return Current.Rows[Current.Selected];
        }

        void OpenSelected()
        {
            var r = SelectedRow();
            if (r != null && r.Kind == RowKind.Item && r.Open != null) r.Open();
        }

        void MoveSelection(int dir)
        {
            if (Current == null || Current.Rows.Count == 0) return;
            int i = Current.Selected;
            int step = dir == 0 ? 1 : dir;
            int guard = 0;
            if (dir != 0) i += dir;
            while (i >= 0 && i < Current.Rows.Count && Current.Rows[i].Kind != RowKind.Item && guard++ < 1000) i += step;
            if (i < 0 || i >= Current.Rows.Count)
            {
                // nothing selectable in that direction; keep current
                if (dir == 0) return;
                if (i < 0) scrollTarget = 0;
                Invalidate();
                return;
            }
            Current.Selected = i;
            EnsureVisible(i);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Current == null) return;
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, scrollTarget - e.Delta * S(110) / 120f));
        }

        Hit HitAt(Point p)
        {
            // buttons first (they sit on top of rows)
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].R.Contains(p) && (hits[i].Btn != null || hits[i].Act != null)) return hits[i];
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].R.Contains(p)) return hits[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var h = HitAt(e.Location);
            int row = h != null ? h.Row : -1;
            if (h != hoverHit || row != hoverRow)
            {
                hoverHit = h;
                hoverRow = row;
                Cursor = (h != null && (h.Btn != null || h.Act != null)) ? Cursors.Hand : Cursors.Default;
                string t = h != null ? (h.Tip ?? (h.Btn != null ? h.Btn.Tip : null)) : null;
                if (t != lastTip) { tip.SetToolTip(this, t); lastTip = t; }
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverHit = null;
            hoverRow = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.XButton1) { if (!Busy) Back(); return; }
            if (e.Button != MouseButtons.Left) return;
            var h = HitAt(e.Location);
            if (h == null) return;
            if (h.Btn != null)
            {
                if (h.Row >= 0 && Current != null) Current.Selected = h.Row;
                if (!h.Btn.Disabled && h.Btn.Click != null) h.Btn.Click();
                Invalidate();
                return;
            }
            if (h.Act != null) { h.Act(); Invalidate(); return; }
            if (h.Row >= 0 && Current != null && !Busy)
            {
                if (Current.Rows[h.Row].Kind == RowKind.Item) Current.Selected = h.Row;
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || Busy) return;
            var h = HitAt(e.Location);
            if (h == null || h.Btn != null || h.Act != null || h.Row < 0) return;
            Current.Selected = h.Row;
            OpenSelected();
        }

        // ---------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            PaintAll(e.Graphics, ClientSize);
        }

        public Bitmap Snapshot()
        {
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var g = Graphics.FromImage(bmp)) PaintAll(g, ClientSize);
            return bmp;
        }

        /// <summary>Jumps scrolling straight to its target (used for screenshots).</summary>
        public void SettleScroll()
        {
            if (Current != null) Current.Scroll = scrollTarget;
        }

        public void SelectRow(int index)
        {
            if (Current == null) return;
            Current.Selected = index;
            ClampSelection();
            EnsureVisible(Current.Selected);
            SettleScroll();
            Invalidate();
        }

        void PaintAll(Graphics g, Size size)
        {
            if (fTitle == null) { s = g.DpiX / 96f; CreateFonts(); }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            hits.Clear();
            DrawBackground(g, size);
            DrawHeader(g, size);
            if (Busy) DrawBusy(g, size);
            else DrawRows(g, size);
            DrawFooter(g, size);
            if (toast != null) DrawToast(g, size);
        }

        void DrawBackground(Graphics g, Size size)
        {
            if (bgCache == null || bgCache.Width != size.Width || bgCache.Height != size.Height)
            {
                if (bgCache != null) bgCache.Dispose();
                bgCache = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height));
                using (var bg = Graphics.FromImage(bgCache))
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    var rect = new Rectangle(0, 0, bgCache.Width, bgCache.Height);
                    using (var br = new LinearGradientBrush(rect, BgTop, BgBottom, 75f)) bg.FillRectangle(br, rect);
                    // PS4-like light waves
                    int w = size.Width, h = size.Height;
                    for (int i = 0; i < 9; i++)
                    {
                        using (var p = new Pen(Color.FromArgb(10 + i * 2, 160, 200, 255), S(1.2f + i * 0.5f)))
                        {
                            float o = i * h * 0.035f;
                            bg.DrawBezier(p,
                                new PointF(w * 0.30f, h + 10),
                                new PointF(w * 0.55f, h * 0.55f + o),
                                new PointF(w * 0.80f, h * 0.15f - o),
                                new PointF(w * 1.05f, h * 0.05f + o * 0.5f));
                        }
                    }
                    using (var glow = new GraphicsPath())
                    {
                        glow.AddEllipse(w * 0.45f, -h * 0.4f, w * 0.9f, h * 1.1f);
                        using (var pgb = new PathGradientBrush(glow))
                        {
                            pgb.CenterColor = Color.FromArgb(40, 90, 150, 255);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, 90, 150, 255) };
                            bg.FillPath(pgb, glow);
                        }
                    }
                }
            }
            g.DrawImageUnscaled(bgCache, 0, 0);
        }

        void DrawText(Graphics g, string text, Font f, Color c, float x, float y)
        {
            using (var b = new SolidBrush(c)) g.DrawString(text ?? "", f, b, x, y);
        }

        void DrawTextRect(Graphics g, string text, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v)
        {
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat())
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.Trimming = StringTrimming.EllipsisPath;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text ?? "", f, b, r, sf);
            }
        }

        void DrawTextRectEnd(Graphics g, string text, Font f, Color c, RectangleF r)
        {
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat())
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text ?? "", f, b, r, sf);
            }
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(1, rad * 2);
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        int MeasureButton(Graphics g, RowButton b)
        {
            bool textBtn = glyphFamily == null || string.IsNullOrEmpty(b.Glyph) || b.Primary;
            if (!textBtn) return S(36);
            var sz = g.MeasureString(b.Text ?? "", fSmall);
            int glyphW = (glyphFamily != null && !string.IsNullOrEmpty(b.Glyph)) ? S(22) : 0;
            return (int)sz.Width + S(26) + glyphW;
        }

        void DrawButton(Graphics g, RowButton b, Rectangle r, int row, bool rowActive)
        {
            bool hover = hoverHit != null && hoverHit.Btn == b;
            bool textBtn = glyphFamily == null || string.IsNullOrEmpty(b.Glyph) || b.Primary;
            Color baseC = b.Danger ? DangerC : (b.Primary ? Accent : TextMain);
            int alphaBg = b.Disabled ? 0 : hover ? 70 : (rowActive ? 26 : 0);
            using (var path = Rounded(r, S(textBtn ? 15 : 6)))
            {
                if (alphaBg > 0)
                    using (var br = new SolidBrush(Color.FromArgb(alphaBg, baseC))) g.FillPath(br, path);
                if (textBtn)
                    using (var pen = new Pen(Color.FromArgb(b.Disabled ? 50 : (hover ? 230 : 150), baseC), S(1.2f))) g.DrawPath(pen, path);
            }
            Color fg = Color.FromArgb(b.Disabled ? 80 : (hover || rowActive ? 255 : 200), baseC);
            if (textBtn)
            {
                float x = r.X + S(13);
                if (glyphFamily != null && !string.IsNullOrEmpty(b.Glyph))
                {
                    DrawTextRect(g, b.Glyph, fGlyph, fg, new RectangleF(x - S(2), r.Y, S(22), r.Height), StringAlignment.Center, StringAlignment.Center);
                    x += S(22);
                }
                DrawTextRect(g, b.Text, fSmall, fg, new RectangleF(x, r.Y, r.Right - x - S(8), r.Height), StringAlignment.Near, StringAlignment.Center);
            }
            else
            {
                DrawTextRect(g, b.Glyph, fGlyphBig, fg, r, StringAlignment.Center, StringAlignment.Center);
            }
            hits.Add(new Hit { R = r, Row = row, Btn = b, Tip = b.Tip ?? b.Text });
        }

        void DrawHeader(Graphics g, Size size)
        {
            int mx = MarginX;
            int x = mx;
            // back arrow
            if (CanGoBack && !Busy)
            {
                var br = new Rectangle(mx - S(48), S(34), S(38), S(38));
                bool hov = hoverHit != null && hoverHit.R == br && hoverHit.Act != null;
                using (var path = Rounded(br, S(19)))
                {
                    if (hov) using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillPath(b, path);
                }
                string glyph = glyphFamily != null ? "" : "<";
                DrawTextRect(g, glyph, glyphFamily != null ? fGlyphBig : fRow, TextMain, br, StringAlignment.Center, StringAlignment.Center);
                hits.Add(new Hit { R = br, Act = Back, Tip = "Back (Esc)" });
            }
            string title = Current != null ? Current.Title : "System Storage";
            var tsize = g.MeasureString(title, fTitle);
            float maxTitleW = size.Width - mx - S(480);
            DrawTextRectEnd(g, title, fTitle, TextMain, new RectangleF(x - S(4), S(26), Math.Max(S(200), maxTitleW), tsize.Height + S(4)));
            if (Current != null && !string.IsNullOrEmpty(Current.Subtitle))
                DrawTextRect(g, Current.Subtitle, fSub, TextDim, new RectangleF(x, S(74), size.Width - 2 * mx, S(22)), StringAlignment.Near, StringAlignment.Center);

            // right side: top buttons then drive pills (laid out right-to-left)
            int rx = size.Width - mx + S(8);
            int ty = S(36);
            for (int i = TopButtons.Count - 1; i >= 0; i--)
            {
                var b = TopButtons[i];
                int w = MeasureButton(g, b);
                if (w == S(36)) w = S(34);
                rx -= w;
                DrawButton(g, b, new Rectangle(rx, ty, w, S(32)), -1, true);
                rx -= S(8);
            }
            rx -= S(10);
            for (int i = DrivePills.Count - 1; i >= 0; i--)
            {
                var kv = DrivePills[i];
                var sz = g.MeasureString(kv.Key, fSmall);
                int w = (int)sz.Width + S(24);
                rx -= w;
                var r = new Rectangle(rx, ty, w, S(32));
                bool active = string.Equals(kv.Key, ActiveDrive, StringComparison.OrdinalIgnoreCase);
                bool hov = hoverHit != null && hoverHit.R == r;
                using (var path = Rounded(r, S(16)))
                {
                    if (active) using (var b = new SolidBrush(Color.FromArgb(235, 255, 255, 255))) g.FillPath(b, path);
                    else
                    {
                        if (hov) using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillPath(b, path);
                        using (var p = new Pen(Color.FromArgb(120, 255, 255, 255), S(1))) g.DrawPath(p, path);
                    }
                }
                DrawTextRect(g, kv.Key, fSmall, active ? BgBottom : TextMain, r, StringAlignment.Center, StringAlignment.Center);
                if (!Busy) hits.Add(new Hit { R = r, Act = kv.Value, Tip = "Show drive " + kv.Key });
                rx -= S(6);
            }

            int y = S(112);
            if (Current != null && Current.Bar != null)
            {
                DrawBar(g, new Rectangle(mx, y, size.Width - 2 * mx - S(130), S(20)), Current.Bar, Current.BarTotal);
                DrawTextRect(g, Current.BarRightText ?? "", fSize, TextMain,
                    new RectangleF(size.Width - mx - S(122), y - S(4), S(122), S(28)), StringAlignment.Far, StringAlignment.Center);
                y += S(44);
            }
            if (!string.IsNullOrEmpty(BannerText))
            {
                var r = new Rectangle(mx, y, size.Width - 2 * mx, S(44));
                using (var path = Rounded(r, S(8)))
                using (var b = new SolidBrush(Color.FromArgb(60, Accent)))
                using (var p = new Pen(Color.FromArgb(160, Accent), S(1)))
                {
                    g.FillPath(b, path);
                    g.DrawPath(p, path);
                }
                int bx = r.Right - S(10);
                for (int i = BannerButtons.Count - 1; i >= 0; i--)
                {
                    var bb = BannerButtons[i];
                    int w = MeasureButton(g, bb);
                    bx -= w;
                    DrawButton(g, bb, new Rectangle(bx, r.Y + S(6), w, S(32)), -1, true);
                    bx -= S(8);
                }
                DrawTextRectEnd(g, BannerText, fSmall, TextMain, new RectangleF(r.X + S(16), r.Y, bx - r.X - S(24), r.Height));
            }
        }

        void DrawBar(Graphics g, Rectangle r, List<Segment> segs, long total)
        {
            using (var b = new SolidBrush(FreeColor)) g.FillRectangle(b, r);
            long sum = 0;
            foreach (var sg in segs) sum += Math.Max(0, sg.Bytes);
            if (total <= 0) total = Math.Max(1, sum);
            double scale = sum > total ? (double)total / sum : 1.0;
            double x = r.X;
            foreach (var sg in segs)
            {
                if (sg.Bytes <= 0) continue;
                double w = r.Width * (sg.Bytes * scale / total);
                var rect = new RectangleF((float)x, r.Y, (float)Math.Max(w, 1.5), r.Height);
                using (var b = new SolidBrush(sg.Color)) g.FillRectangle(b, rect);
                hits.Add(new Hit { R = Rectangle.Round(rect), Tip = sg.Label + ": " + Fmt.Size(sg.Bytes) });
                x += w;
            }
            using (var p = new Pen(Color.FromArgb(40, 255, 255, 255), 1)) g.DrawRectangle(p, r);
        }

        void DrawRows(Graphics g, Size size)
        {
            if (Current == null) return;
            var lr = ListRect;
            var oldClip = g.Clip;
            g.SetClip(lr);
            int mx = MarginX;
            int w = size.Width - 2 * mx;
            float y = lr.Y + S(6) - Current.Scroll;
            bool focused = Focused || true;
            for (int i = 0; i < Current.Rows.Count; i++)
            {
                var row = Current.Rows[i];
                int h = RowHeight(row);
                if (y + h >= lr.Y && y <= lr.Bottom)
                {
                    var rr = new Rectangle(mx, (int)y, w, h);
                    DrawRow(g, row, rr, i, focused && i == Current.Selected);
                }
                y += h + S(4);
            }
            if (Current.Rows.Count == 0)
                DrawTextRect(g, "Nothing here.", fRow, TextDim, new RectangleF(mx, lr.Y + S(20), w, S(40)), StringAlignment.Near, StringAlignment.Center);

            // scrollbar
            float content = ContentHeight();
            if (content > lr.Height)
            {
                float track = lr.Height - S(20);
                float th = Math.Max(S(30), track * lr.Height / content);
                float ty = lr.Y + S(10) + (track - th) * (Current.Scroll / Math.Max(1, MaxScroll));
                using (var path = Rounded(new RectangleF(size.Width - S(22), ty, S(5), th), S(2.5f)))
                using (var b = new SolidBrush(Color.FromArgb(90, 255, 255, 255))) g.FillPath(b, path);
            }
            g.Clip = oldClip;
        }

        void DrawRow(Graphics g, Row row, Rectangle r, int index, bool selected)
        {
            if (row.Kind == RowKind.Header)
            {
                float ty = r.Y + S(18);
                DrawText(g, row.Text, fHeader, TextDim, r.X + S(4), ty);
                var tw = g.MeasureString(row.Text, fHeader).Width;
                float lx = r.X + S(4) + tw + S(10);
                float ly = ty + S(10);
                if (!string.IsNullOrEmpty(row.SizeText))
                {
                    var sw = g.MeasureString(row.SizeText, fHeader).Width;
                    DrawText(g, row.SizeText, fHeader, TextDim, r.Right - sw - S(4), ty);
                    using (var p = new Pen(Color.FromArgb(45, 255, 255, 255), 1)) g.DrawLine(p, lx, ly, r.Right - sw - S(14), ly);
                }
                else using (var p = new Pen(Color.FromArgb(45, 255, 255, 255), 1)) g.DrawLine(p, lx, ly, r.Right, ly);
                return;
            }
            if (row.Kind == RowKind.Note)
            {
                DrawTextRectEnd(g, row.Text, fSmall, TextDim, new RectangleF(r.X + S(18), r.Y, r.Width - S(36), r.Height));
                return;
            }

            bool hover = hoverRow == index;
            if (selected)
            {
                for (int k = 3; k >= 1; k--)
                {
                    var gr = Rectangle.Inflate(r, S(k * 1.5f), S(k * 1.5f));
                    using (var path = Rounded(gr, S(4 + k)))
                    using (var p = new Pen(Color.FromArgb(22, 180, 220, 255), S(2))) g.DrawPath(p, path);
                }
                using (var path = Rounded(r, S(3)))
                {
                    using (var b = new SolidBrush(Color.FromArgb(30, 255, 255, 255))) g.FillPath(b, path);
                    using (var p = new Pen(Color.White, S(2))) g.DrawPath(p, path);
                }
            }
            else if (hover)
            {
                using (var path = Rounded(r, S(3)))
                using (var b = new SolidBrush(Color.FromArgb(16, 255, 255, 255))) g.FillPath(b, path);
            }
            hits.Add(new Hit { R = r, Row = index });

            // buttons, right to left
            int bx = r.Right - S(10);
            for (int i = row.Buttons.Count - 1; i >= 0; i--)
            {
                var b = row.Buttons[i];
                int bw = MeasureButton(g, b);
                bx -= bw;
                DrawButton(g, b, new Rectangle(bx, r.Y + (r.Height - S(32)) / 2, bw, S(32)), index, selected || hover);
                bx -= S(6);
            }

            // size text
            int sizeW = S(112);
            int sx = bx - sizeW - S(8);
            if (!string.IsNullOrEmpty(row.SizeText))
                DrawTextRect(g, row.SizeText, fSize, TextMain, new RectangleF(sx, r.Y, sizeW, r.Height), StringAlignment.Far, StringAlignment.Center);

            int rightLimit = sx - S(10);
            if (!string.IsNullOrEmpty(row.Badge))
            {
                var bwid = g.MeasureString(row.Badge, fSmall).Width + S(18);
                var brc = new RectangleF(rightLimit - bwid, r.Y + (r.Height - S(24)) / 2f, bwid, S(24));
                using (var path = Rounded(brc, S(12)))
                using (var b = new SolidBrush(Color.FromArgb(55, Accent)))
                    g.FillPath(b, path);
                DrawTextRect(g, row.Badge, fSmall, Accent, brc, StringAlignment.Center, StringAlignment.Center);
                rightLimit = (int)(brc.X - S(10));
            }
            if (row.Fraction >= 0)
            {
                int fw = S(120);
                var fr = new RectangleF(rightLimit - fw, r.Y + r.Height / 2f - S(2), fw, S(4));
                using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillRectangle(b, fr);
                var fill = new RectangleF(fr.X, fr.Y, (float)(fw * Math.Min(1, row.Fraction)), fr.Height);
                Color fc = row.Marker.IsEmpty ? Color.FromArgb(200, 255, 255, 255) : row.Marker;
                using (var b = new SolidBrush(fc)) g.FillRectangle(b, fill);
                rightLimit -= fw + S(14);
            }

            // left: marker / icon
            int tx = r.X + S(18);
            int cy = r.Y + r.Height / 2;
            if (row.Icon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(row.Icon, new Rectangle(tx, cy - S(14), S(28), S(28)));
                tx += S(40);
            }
            else if (!string.IsNullOrEmpty(row.IconGlyph) && glyphFamily != null)
            {
                Color gc = row.Marker.IsEmpty ? TextDim : row.Marker;
                DrawTextRect(g, row.IconGlyph, fGlyphBig, gc, new RectangleF(tx - S(2), cy - S(16), S(32), S(32)), StringAlignment.Center, StringAlignment.Center);
                tx += S(40);
            }
            else if (!row.Marker.IsEmpty)
            {
                using (var p = new Pen(row.Marker, S(3.5f)))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLine(p, tx + S(2), cy, tx + S(22), cy);
                }
                tx += S(40);
            }
            else tx += S(4);

            float textW = Math.Max(S(60), rightLimit - tx);
            if (string.IsNullOrEmpty(row.SubText))
                DrawTextRectEnd(g, row.Text, fRow, TextMain, new RectangleF(tx, r.Y, textW, r.Height));
            else
            {
                DrawTextRectEnd(g, row.Text, fRow, TextMain, new RectangleF(tx, r.Y + S(7), textW, S(26)));
                DrawTextRect(g, row.SubText, fRowSub, TextDim, new RectangleF(tx, r.Y + S(33), textW, S(20)), StringAlignment.Near, StringAlignment.Center);
            }
        }

        void DrawBusy(Graphics g, Size size)
        {
            var lr = ListRect;
            int mx = MarginX;
            int w = Math.Min(size.Width - 2 * mx, S(720));
            int x = (size.Width - w) / 2;
            int y = lr.Y + Math.Max(S(20), lr.Height / 2 - S(110));
            DrawTextRect(g, BusyTitle, fBusy, TextMain, new RectangleF(x, y, w, S(44)), StringAlignment.Center, StringAlignment.Center);
            y += S(64);
            var bar = new Rectangle(x, y, w, S(8));
            using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillRectangle(b, bar);
            double p = Math.Max(0, Math.Min(1, BusyProgress));
            if (p > 0)
                using (var b = new SolidBrush(Analysis.CatColors[0])) g.FillRectangle(b, new RectangleF(x, y, (float)(w * p), S(8)));
            else
            {
                // indeterminate shimmer
                double t = (DateTime.Now.TimeOfDay.TotalMilliseconds % 1600) / 1600.0;
                float sw = w * 0.25f;
                float sx = (float)(x - sw + (w + sw) * t);
                var rr = RectangleF.Intersect(new RectangleF(sx, y, sw, S(8)), bar);
                using (var b = new SolidBrush(Analysis.CatColors[0])) g.FillRectangle(b, rr);
            }
            y += S(24);
            DrawTextRect(g, BusyLine1, fSize, TextMain, new RectangleF(x, y, w, S(28)), StringAlignment.Center, StringAlignment.Center);
            y += S(30);
            DrawTextRect(g, BusyLine2, fSmall, TextDim, new RectangleF(x, y, w, S(24)), StringAlignment.Center, StringAlignment.Center);
            y += S(44);
            if (BusyCancel != null)
            {
                var cb = new RowButton { Text = "Cancel", Click = BusyCancel };
                int bw = MeasureButton(g, cb);
                DrawButton(g, cb, new Rectangle((size.Width - bw) / 2, y, bw, S(32)), -1, true);
            }
        }

        void DrawFooter(Graphics g, Size size)
        {
            int fy = size.Height - FooterH;
            using (var p = new Pen(Color.FromArgb(40, 255, 255, 255), 1)) g.DrawLine(p, 0, fy, size.Width, fy);
            float x = MarginX;
            float cy = fy + FooterH / 2f;
            var hintsList = new List<string[]>();
            hintsList.Add(new[] { "Enter", "Open" });
            hintsList.Add(new[] { "Esc", "Back" });
            hintsList.Add(new[] { "Del", "Move to Recycle Bin" });
            foreach (var h in hintsList)
            {
                var kw = g.MeasureString(h[0], fSmall).Width + S(12);
                var kr = new RectangleF(x, cy - S(11), kw, S(22));
                using (var path = Rounded(kr, S(11)))
                using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), S(1))) g.DrawPath(pen, path);
                DrawTextRect(g, h[0], fSmall, TextMain, kr, StringAlignment.Center, StringAlignment.Center);
                x += kw + S(6);
                var tw = g.MeasureString(h[1], fSmall).Width;
                DrawTextRect(g, h[1], fSmall, TextDim, new RectangleF(x, cy - S(11), tw + S(4), S(22)), StringAlignment.Near, StringAlignment.Center);
                x += tw + S(22);
            }
            float sx = x + S(10);
            DrawTextRect(g, StatusText, fSmall, TextDim, new RectangleF(sx, cy - S(11), size.Width - MarginX - sx, S(22)), StringAlignment.Far, StringAlignment.Center);
        }

        void DrawToast(Graphics g, Size size)
        {
            var tw = Math.Min(size.Width - S(80), g.MeasureString(toast, fSize).Width + S(40));
            var r = new RectangleF((size.Width - tw) / 2f, size.Height - FooterH - S(64), tw, S(44));
            using (var path = Rounded(r, S(22)))
            {
                using (var b = new SolidBrush(Color.FromArgb(235, 18, 36, 84))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(160, 255, 255, 255), S(1))) g.DrawPath(p, path);
            }
            DrawTextRect(g, toast, fSize, TextMain, r, StringAlignment.Center, StringAlignment.Center);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Current != null) scrollTarget = Math.Max(0, Math.Min(MaxScroll, scrollTarget));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose();
                tip.Dispose();
                if (bgCache != null) bgCache.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
