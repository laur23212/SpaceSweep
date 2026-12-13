using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSweep
{
    public enum RowKind { Item, Header, Note, Drive, Para }

    public sealed class RowButton
    {
        public string Glyph;   // icon font glyph
        public string Text;    // label (text buttons, or fallback when no icon font exists)
        public string Tip;
        public bool Danger;
        public bool Primary;   // show as a labelled pill
        public Action Click;
        public bool Disabled;
    }

    public sealed class Row
    {
        public RowKind Kind = RowKind.Item;
        public string Text = "";
        public string SubText;
        public string SizeText;
        public string Badge;
        public Color Marker = Color.Empty;
        public double Fraction = -1;
        public Image Icon;
        public string IconGlyph;
        public List<RowButton> Buttons = new List<RowButton>();
        public Action Open;
        public Action Delete;
        public object Tag;
        // Drive cards
        public List<Segment> Segments;
        public long SegTotal;
        public string RingText;
        // Para rows: measured height cache
        internal int CachedW = -1, CachedH;
    }

    public sealed class Segment
    {
        public string Label;
        public long Bytes;
        public Color Color;
    }

    public sealed class Crumb
    {
        public string Text;
        public Action Click;
    }

    public sealed class NavItem
    {
        public string Key;      // null for section labels
        public string Glyph;
        public string Text;
        public string Sub;
        public double Fraction = -1;
        public Action Click;
    }

    public sealed class ViewModel
    {
        public string Title = "";
        public string Subtitle;
        public List<Crumb> Crumbs;
        public List<Segment> Bar;
        public long BarTotal;
        public string BarRightText;
        public List<Row> Rows = new List<Row>();
        public Func<ViewModel> Rebuild;
        public int Selected;
        public float Scroll;
        public string NavKey;
        // Type-to-search
        public bool Searchable;
        public string SearchHint = "Type to search";
        public string Filter = "";
        public List<Row> AllRows;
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

    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(18, 20, 24);
        public static readonly Color Side = Color.FromArgb(13, 15, 18);
        public static readonly Color Line = Color.FromArgb(36, 40, 47);
        public static readonly Color Card = Color.FromArgb(27, 30, 35);
        public static readonly Color CardHover = Color.FromArgb(33, 37, 43);
        public static readonly Color Text = Color.FromArgb(238, 241, 244);
        public static readonly Color Dim = Color.FromArgb(138, 147, 160);
        public static readonly Color Faint = Color.FromArgb(86, 94, 106);
        public static readonly Color Accent = Color.FromArgb(62, 230, 181);   // mint
        public static readonly Color Danger = Color.FromArgb(255, 107, 107);
        public static readonly Color Warn = Color.FromArgb(255, 181, 71);
        public static readonly Color Free = Color.FromArgb(44, 49, 57);
    }

    /// <summary>The whole window is painted by this one control.</summary>
    public sealed class StorageScreen : Control
    {
        Font fTitle, fSub, fRow, fRowSub, fSize, fHeader, fSmall, fNav, fNavSub, fGlyph, fGlyphBig, fGlyphNav, fGlyphSmall, fPara, fBrand, fRing, fRingSmall, fDrive;
        string glyphFamily;
        float s = 1f;
        Bitmap measureBmp;
        Graphics measureG;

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
        int lastBlink;

        public List<NavItem> Nav = new List<NavItem>();
        public List<RowButton> SideButtons = new List<RowButton>();
        public string StatusText = "";

        public bool Busy;
        public string BusyTitle = "", BusyLine1 = "", BusyLine2 = "";
        public List<string> BusyDetails = new List<string>();
        public double BusyProgress;
        public Action BusyCancel;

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
            fTitle = new Font("Segoe UI Semibold", 19f);
            fSub = new Font("Segoe UI", 9.5f);
            fRow = new Font("Segoe UI Semibold", 10.5f);
            fRowSub = new Font("Segoe UI", 8.5f);
            fSize = new Font("Segoe UI Semibold", 10.5f);
            fHeader = new Font("Segoe UI Semibold", 8.5f);
            fSmall = new Font("Segoe UI", 9f);
            fNav = new Font("Segoe UI", 10f);
            fNavSub = new Font("Segoe UI", 8f);
            fBrand = new Font("Segoe UI Semibold", 13f);
            fRing = new Font("Segoe UI Semibold", 15f);
            fRingSmall = new Font("Segoe UI", 8f);
            fDrive = new Font("Segoe UI Semibold", 13f);
            fPara = new Font("Segoe UI", 9.5f);
            measureBmp = new Bitmap(1, 1);
            measureG = Graphics.FromImage(measureBmp);
            measureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (glyphFamily != null)
            {
                fGlyph = new Font(glyphFamily, 11f);
                fGlyphBig = new Font(glyphFamily, 13f);
                fGlyphNav = new Font(glyphFamily, 11.5f);
                fGlyphSmall = new Font(glyphFamily, 7f);
            }
        }

        int S(float v) { return (int)Math.Round(v * s); }

        public bool HasGlyphs { get { return glyphFamily != null; } }

        // ---------- navigation
        public void ShowRoot(ViewModel vm)
        {
            history.Clear();
            SetCurrent(vm);
        }

        public void Navigate(ViewModel vm)
        {
            if (Current != null)
            {
                if (vm.NavKey == null) vm.NavKey = Current.NavKey;
                history.Push(Current);
            }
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
            if (vm.NavKey == null) vm.NavKey = old.NavKey;
            if (vm.Searchable) { vm.Filter = old.Filter ?? ""; ApplyFilter(vm); }
            vm.Selected = Math.Min(old.Selected, Math.Max(0, vm.Rows.Count - 1));
            vm.Scroll = old.Scroll;
            return vm;
        }

        void SetCurrent(ViewModel vm)
        {
            Current = vm;
            if (vm != null && vm.Searchable && vm.AllRows == null) ApplyFilter(vm);
            if (vm != null)
            {
                scrollTarget = vm.Scroll;
                ClampSelection();
                if (vm.Rows.Count > 0 && !Selectable(vm.Rows[vm.Selected])) MoveSelection(1);
            }
            hoverRow = -1;
            Invalidate();
        }

        /// <summary>Shows only the rows whose text contains every typed word.</summary>
        static void ApplyFilter(ViewModel vm)
        {
            if (vm.AllRows == null) vm.AllRows = vm.Rows;
            string f = (vm.Filter ?? "").Trim();
            if (f.Length == 0) { vm.Rows = vm.AllRows; return; }
            var words = f.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var rows = new List<Row>();
            foreach (var r in vm.AllRows)
            {
                if (r.Kind != RowKind.Item) continue;
                string hay = r.Text + " " + (r.SubText ?? "");
                bool all = true;
                foreach (var w in words) if (hay.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) { all = false; break; }
                if (all) rows.Add(r);
            }
            if (rows.Count == 0) rows.Add(new Row { Kind = RowKind.Note, Text = "Nothing matches “" + f + "”." });
            vm.Rows = rows;
        }

        public void SetFilter(string f)
        {
            if (Current == null || !Current.Searchable) return;
            Current.Filter = f ?? "";
            ApplyFilter(Current);
            Current.Selected = 0;
            Current.Scroll = 0;
            scrollTarget = 0;
            if (Current.Rows.Count > 0 && !Selectable(Current.Rows[0])) MoveSelection(1);
            Invalidate();
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (Busy || Current == null || !Current.Searchable || char.IsControl(e.KeyChar)) return;
            if (e.KeyChar == ' ' && (Current.Filter ?? "").Length == 0) return;
            SetFilter((Current.Filter ?? "") + e.KeyChar);
            e.Handled = true;
        }

        static bool Selectable(Row r) { return r.Kind == RowKind.Item || r.Kind == RowKind.Drive; }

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

        // ---------- layout
        int SideW { get { return S(236); } }
        int ContentX { get { return SideW + S(36); } }
        int ContentRight { get { return Width - S(36); } }
        int FooterH { get { return S(44); } }

        int HeaderBottom()
        {
            int y = S(104);
            if (Current != null && Current.Bar != null) y += S(58);
            if (!string.IsNullOrEmpty(BannerText)) y += S(56);
            return y;
        }

        int RowHeight(Row r)
        {
            switch (r.Kind)
            {
                case RowKind.Header: return S(40);
                case RowKind.Note: return S(34);
                case RowKind.Drive: return S(136);
                case RowKind.Para: return ParaHeight(r);
                default: return string.IsNullOrEmpty(r.SubText) ? S(54) : S(62);
            }
        }

        int Gap { get { return S(8); } }

        int ParaHeight(Row r)
        {
            int w = Math.Max(S(200), ContentRight - ContentX - S(40));
            if (r.CachedW == w) return r.CachedH;
            if (measureG == null) return S(40);
            var sz = measureG.MeasureString(r.Text ?? "", fPara, w);
            r.CachedW = w;
            r.CachedH = (int)Math.Ceiling(sz.Height) + S(14);
            return r.CachedH;
        }

        Rectangle ListRect
        {
            get
            {
                int top = HeaderBottom();
                return new Rectangle(SideW, top, Width - SideW, Math.Max(0, Height - top - FooterH));
            }
        }

        int ContentHeight()
        {
            if (Current == null) return 0;
            int h = 0;
            foreach (var r in Current.Rows) h += RowHeight(r) + Gap;
            return h + S(16);
        }

        int RowTop(int index)
        {
            int y = 0;
            for (int i = 0; i < index; i++) y += RowHeight(Current.Rows[i]) + Gap;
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
            if (Current == null && !Busy) return;
            bool dirty = false;
            if (Current != null)
            {
                float d = scrollTarget - Current.Scroll;
                if (Math.Abs(d) > 0.5f) { Current.Scroll += d * 0.35f; dirty = true; }
                else if (d != 0) { Current.Scroll = scrollTarget; dirty = true; }
            }
            if (toast != null && DateTime.Now > toastUntil) { toast = null; dirty = true; }
            if (Busy) dirty = true;
            if (Current != null && Current.Searchable)
            {
                int blink = (int)(DateTime.Now.TimeOfDay.TotalMilliseconds / 530) % 2;
                if (blink != lastBlink) { lastBlink = blink; dirty = true; }
            }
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
            if (Current.Searchable && !string.IsNullOrEmpty(Current.Filter) && (e.KeyCode == Keys.Back || e.KeyCode == Keys.Escape))
            {
                SetFilter(e.KeyCode == Keys.Escape ? "" : Current.Filter.Substring(0, Current.Filter.Length - 1));
                e.Handled = true;
                return;
            }
            if (Current.Searchable && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)) { e.Handled = true; return; }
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
            if (r != null && Selectable(r) && r.Open != null) r.Open();
        }

        void MoveSelection(int dir)
        {
            if (Current == null || Current.Rows.Count == 0) return;
            int i = Current.Selected;
            int step = dir == 0 ? 1 : dir;
            if (dir != 0) i += dir;
            while (i >= 0 && i < Current.Rows.Count && !Selectable(Current.Rows[i])) i += step;
            if (i < 0 || i >= Current.Rows.Count)
            {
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
                if (Selectable(Current.Rows[h.Row])) Current.Selected = h.Row;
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
            DrawSidebar(g, size);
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
                    bg.Clear(Theme.Bg);
                    int w = size.Width, h = size.Height;
                    // soft mint glow in the top-right corner
                    using (var glow = new GraphicsPath())
                    {
                        glow.AddEllipse(w * 0.55f, -h * 0.55f, w * 0.75f, h * 0.95f);
                        using (var pgb = new PathGradientBrush(glow))
                        {
                            pgb.CenterColor = Color.FromArgb(26, Theme.Accent);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) };
                            bg.FillPath(pgb, glow);
                        }
                    }
                    // faint dot grid
                    using (var b = new SolidBrush(Color.FromArgb(10, 255, 255, 255)))
                        for (int y = S(20); y < h; y += S(24))
                            for (int x = SideW + S(20); x < w; x += S(24))
                                bg.FillRectangle(b, x, y, Math.Max(1, S(1.2f)), Math.Max(1, S(1.2f)));
                    using (var b = new SolidBrush(Theme.Side)) bg.FillRectangle(b, 0, 0, SideW, h);
                    using (var p = new Pen(Theme.Line, 1)) bg.DrawLine(p, SideW, 0, SideW, h);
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
            DrawTextRect(g, text, f, c, r, h, v, StringTrimming.EllipsisPath);
        }

        void DrawTextRect(Graphics g, string text, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v, StringTrimming trim)
        {
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat())
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.Trimming = trim;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text ?? "", f, b, r, sf);
            }
        }

        void DrawTextEnd(Graphics g, string text, Font f, Color c, RectangleF r)
        {
            DrawTextRect(g, text, f, c, r, StringAlignment.Near, StringAlignment.Center, StringTrimming.EllipsisCharacter);
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(1, rad * 2);
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (var path = Rounded(r, rad))
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
        }

        void StrokeRound(Graphics g, RectangleF r, float rad, Color c, float width)
        {
            using (var path = Rounded(r, rad))
            using (var p = new Pen(c, width)) g.DrawPath(p, path);
        }

        bool IsTextButton(RowButton b)
        {
            return glyphFamily == null || string.IsNullOrEmpty(b.Glyph) || b.Primary;
        }

        int MeasureButton(Graphics g, RowButton b)
        {
            if (!IsTextButton(b)) return S(34);
            var sz = g.MeasureString(b.Text ?? "", fSmall);
            int glyphW = (glyphFamily != null && !string.IsNullOrEmpty(b.Glyph)) ? S(20) : 0;
            return (int)sz.Width + S(24) + glyphW;
        }

        void DrawButton(Graphics g, RowButton b, Rectangle r, int row, bool rowActive)
        {
            bool hover = hoverHit != null && hoverHit.Btn == b;
            bool textBtn = IsTextButton(b);
            Color baseC = b.Danger ? Theme.Danger : (b.Primary ? Theme.Accent : Theme.Text);
            if (textBtn)
            {
                int a = b.Disabled ? 14 : hover ? 70 : 32;
                FillRound(g, r, S(8), Color.FromArgb(a, baseC));
                Color fg = b.Disabled ? Theme.Faint : baseC;
                float x = r.X + S(12);
                if (glyphFamily != null && !string.IsNullOrEmpty(b.Glyph))
                {
                    DrawTextRect(g, b.Glyph, fGlyph, fg, new RectangleF(x - S(3), r.Y, S(20), r.Height), StringAlignment.Center, StringAlignment.Center);
                    x += S(20);
                }
                DrawTextRect(g, b.Text, fSmall, fg, new RectangleF(x, r.Y, r.Right - x - S(6), r.Height), StringAlignment.Near, StringAlignment.Center);
            }
            else
            {
                if (hover) FillRound(g, r, S(8), Color.FromArgb(40, baseC));
                Color fg = b.Disabled ? Theme.Faint : (hover ? baseC : Color.FromArgb(rowActive ? 230 : 150, baseC));
                DrawTextRect(g, b.Glyph, fGlyphBig, fg, r, StringAlignment.Center, StringAlignment.Center);
            }
            hits.Add(new Hit { R = r, Row = row, Btn = b, Tip = b.Tip ?? b.Text });
        }

        // ---------- sidebar
        void DrawLogo(Graphics g, Rectangle r)
        {
            FillRound(g, r, S(7), Color.FromArgb(40, Theme.Accent));
            float bx = r.X + S(6), bw = r.Width - S(12);
            float[] w = { 1f, 0.75f, 0.5f };
            for (int i = 0; i < 3; i++)
            {
                var rr = new RectangleF(bx, r.Y + S(8) + i * S(6), bw * w[i], S(3.5f));
                FillRound(g, rr, S(1.75f), i == 0 ? Theme.Accent : Color.FromArgb(200 - i * 50, Theme.Accent));
            }
        }

        void DrawSidebar(Graphics g, Size size)
        {
            int x = S(20);
            int w = SideW - S(40);
            DrawLogo(g, new Rectangle(x, S(26), S(30), S(30)));
            float tx = x + S(42);
            DrawText(g, "Space", fBrand, Theme.Text, tx, S(28));
            float sw = g.MeasureString("Space", fBrand).Width - S(6);
            DrawText(g, "Sweep", fBrand, Theme.Accent, tx + sw, S(28));

            int y = S(84);
            foreach (var item in Nav)
            {
                if (item.Key == null)
                {
                    DrawText(g, item.Text.ToUpperInvariant(), fHeader, Theme.Faint, x + S(10), y + S(10));
                    y += S(34);
                    continue;
                }
                bool hasSub = !string.IsNullOrEmpty(item.Sub) || item.Fraction >= 0;
                int h = hasSub ? S(52) : S(38);
                var r = new Rectangle(x, y, w, h);
                bool active = Current != null && item.Key == Current.NavKey;
                bool hover = hoverHit != null && hoverHit.R == r;
                if (active)
                {
                    FillRound(g, r, S(9), Color.FromArgb(26, Theme.Accent));
                    FillRound(g, new RectangleF(r.X, r.Y + S(10), S(3), r.Height - S(20)), S(1.5f), Theme.Accent);
                }
                else if (hover) FillRound(g, r, S(9), Color.FromArgb(14, 255, 255, 255));
                Color fg = active ? Theme.Text : (hover ? Theme.Text : Theme.Dim);
                int ix = r.X + S(14);
                if (glyphFamily != null && !string.IsNullOrEmpty(item.Glyph))
                    DrawTextRect(g, item.Glyph, fGlyphNav, active ? Theme.Accent : fg, new RectangleF(ix - S(4), r.Y + S(hasSub ? 6 : 0), S(26), S(hasSub ? 26 : 38)), StringAlignment.Center, StringAlignment.Center);
                int lx = ix + S(30);
                DrawTextEnd(g, item.Text, fNav, fg, new RectangleF(lx, r.Y + S(hasSub ? 6 : 0), r.Right - lx - S(8), S(hasSub ? 24 : 38)));
                if (!string.IsNullOrEmpty(item.Sub))
                    DrawTextEnd(g, item.Sub, fNavSub, Theme.Faint, new RectangleF(lx, r.Y + S(27), r.Right - lx - S(8), S(16)));
                if (item.Fraction >= 0)
                {
                    var br = new RectangleF(lx, r.Bottom - S(8), r.Right - lx - S(14), S(3));
                    FillRound(g, br, S(1.5f), Theme.Free);
                    Color fc = item.Fraction > 0.9 ? Theme.Danger : item.Fraction > 0.75 ? Theme.Warn : Theme.Accent;
                    if (item.Fraction > 0) FillRound(g, new RectangleF(br.X, br.Y, (float)(br.Width * Math.Min(1, item.Fraction)), br.Height), S(1.5f), fc);
                }
                if (!Busy) hits.Add(new Hit { R = r, Act = item.Click, Tip = item.Text });
                y += h + S(4);
            }

            // bottom buttons
            int by = size.Height - S(20);
            for (int i = SideButtons.Count - 1; i >= 0; i--)
            {
                var b = SideButtons[i];
                by -= S(36);
                var r = new Rectangle(x, by, w, S(36));
                bool hover = hoverHit != null && hoverHit.Btn == b;
                Color c = b.Primary ? Theme.Warn : Theme.Dim;
                FillRound(g, r, S(9), Color.FromArgb(hover ? 40 : 18, b.Primary ? Theme.Warn : Color.White));
                if (glyphFamily != null && !string.IsNullOrEmpty(b.Glyph))
                    DrawTextRect(g, b.Glyph, fGlyph, c, new RectangleF(r.X + S(10), r.Y, S(26), r.Height), StringAlignment.Center, StringAlignment.Center);
                DrawTextEnd(g, b.Text, fSmall, hover ? Theme.Text : c, new RectangleF(r.X + S(44), r.Y, r.Width - S(50), r.Height));
                if (!Busy || b.Primary) hits.Add(new Hit { R = r, Btn = b, Tip = b.Tip });
                by -= S(8);
            }
        }

        // ---------- header
        void DrawHeader(Graphics g, Size size)
        {
            int x = ContentX;
            int right = ContentRight;
            if (CanGoBack && !Busy)
            {
                var br = new Rectangle(x, S(28), S(36), S(36));
                bool hov = hoverHit != null && hoverHit.R == br && hoverHit.Act != null;
                FillRound(g, br, S(10), Color.FromArgb(hov ? 50 : 22, 255, 255, 255));
                DrawTextRect(g, glyphFamily != null ? "" : "<", glyphFamily != null ? fGlyph : fRow, Theme.Text, br, StringAlignment.Center, StringAlignment.Center);
                hits.Add(new Hit { R = br, Act = Back, Tip = "Back (Esc)" });
                x += S(50);
            }
            string title = Current != null ? Current.Title : "";
            int titleRight = right;
            if (Current != null && Current.Searchable && !Busy)
            {
                var sr = new Rectangle(right - S(320), S(28), S(320), S(38));
                titleRight = sr.X - S(16);
                DrawSearchBox(g, sr);
            }
            DrawTextEnd(g, title, fTitle, Theme.Text, new RectangleF(x - S(2), S(24), titleRight - x, S(44)));

            int sy = S(70);
            if (Current != null && Current.Crumbs != null && Current.Crumbs.Count > 0 && !Busy)
            {
                float cx = ContentX;
                for (int i = 0; i < Current.Crumbs.Count; i++)
                {
                    var c = Current.Crumbs[i];
                    bool last = i == Current.Crumbs.Count - 1;
                    var tw = g.MeasureString(c.Text, fSub).Width;
                    if (cx + tw > right) { DrawText(g, "…", fSub, Theme.Dim, cx, sy); break; }
                    var r = new Rectangle((int)cx - S(4), sy - S(2), (int)tw + S(8), S(24));
                    bool hov = hoverHit != null && hoverHit.R == r;
                    if (hov && !last) FillRound(g, r, S(6), Color.FromArgb(26, 255, 255, 255));
                    DrawText(g, c.Text, fSub, last ? Theme.Text : (hov ? Theme.Accent : Theme.Dim), cx, sy);
                    if (!last && c.Click != null) hits.Add(new Hit { R = r, Act = c.Click, Tip = "Go to " + c.Text });
                    cx += tw + S(2);
                    if (!last)
                    {
                        string sep = glyphFamily != null ? "" : "›";
                        var gw = S(16);
                        DrawTextRect(g, sep, glyphFamily != null ? fGlyphSmall : fSub, Theme.Faint, new RectangleF(cx, sy + S(1), gw, S(20)), StringAlignment.Center, StringAlignment.Center);
                        cx += gw + S(4);
                    }
                }
            }
            else if (Current != null && !string.IsNullOrEmpty(Current.Subtitle))
                DrawTextEnd(g, Current.Subtitle, fSub, Theme.Dim, new RectangleF(ContentX, sy - S(2), right - ContentX, S(24)));

            int y = S(104);
            if (Current != null && Current.Bar != null && !Busy)
            {
                var barR = new Rectangle(ContentX, y, right - ContentX - S(110), S(12));
                DrawCapsuleBar(g, barR, Current.Bar, Current.BarTotal, true);
                DrawTextRect(g, Current.BarRightText ?? "", fSize, Theme.Text, new RectangleF(right - S(104), y - S(6), S(104), S(24)), StringAlignment.Far, StringAlignment.Center);
                DrawLegend(g, Current.Bar, new RectangleF(ContentX, y + S(22), right - ContentX, S(22)));
                y += S(58);
            }
            if (!string.IsNullOrEmpty(BannerText))
            {
                var r = new Rectangle(ContentX, y, right - ContentX, S(44));
                FillRound(g, r, S(10), Color.FromArgb(34, Theme.Warn));
                FillRound(g, new RectangleF(r.X, r.Y, S(4), r.Height), S(2), Theme.Warn);
                int bx = r.Right - S(8);
                for (int i = BannerButtons.Count - 1; i >= 0; i--)
                {
                    var bb = BannerButtons[i];
                    int w = MeasureButton(g, bb);
                    bx -= w;
                    DrawButton(g, bb, new Rectangle(bx, r.Y + S(6), w, S(32)), -1, true);
                    bx -= S(8);
                }
                DrawTextEnd(g, BannerText, fSmall, Theme.Text, new RectangleF(r.X + S(18), r.Y, bx - r.X - S(26), r.Height));
            }
        }

        void DrawSearchBox(Graphics g, Rectangle r)
        {
            string f = Current.Filter ?? "";
            FillRound(g, r, S(10), Theme.Card);
            StrokeRound(g, r, S(10), f.Length > 0 ? Theme.Accent : Theme.Line, Math.Max(1f, S(1.2f)));
            int x = r.X + S(12);
            if (glyphFamily != null)
            {
                DrawTextRect(g, "\uE721", fGlyph, f.Length > 0 ? Theme.Accent : Theme.Dim, new RectangleF(x - S(2), r.Y, S(22), r.Height), StringAlignment.Center, StringAlignment.Center);
                x += S(26);
            }
            int textRight = r.Right - S(40);
            if (f.Length == 0)
                DrawTextEnd(g, Current.SearchHint, fSmall, Theme.Faint, new RectangleF(x, r.Y, textRight - x, r.Height));
            else
            {
                DrawTextEnd(g, f, fSmall, Theme.Text, new RectangleF(x, r.Y, textRight - x, r.Height));
                var cr = new Rectangle(r.Right - S(34), r.Y + S(5), S(28), S(28));
                bool hov = hoverHit != null && hoverHit.R == cr;
                if (hov) FillRound(g, cr, S(7), Color.FromArgb(40, 255, 255, 255));
                DrawTextRect(g, glyphFamily != null ? "\uE711" : "x", glyphFamily != null ? fGlyphSmall : fSmall, Theme.Dim, cr, StringAlignment.Center, StringAlignment.Center);
                hits.Add(new Hit { R = cr, Act = () => SetFilter(""), Tip = "Clear search (Esc)" });
            }
            if (lastBlink == 0 && Focused)
            {
                float cw = f.Length == 0 ? 0 : Math.Min(textRight - x, g.MeasureString(f, fSmall).Width - S(3));
                using (var p = new Pen(Theme.Accent, Math.Max(1f, S(1.5f))))
                    g.DrawLine(p, x + cw + S(2), r.Y + S(10), x + cw + S(2), r.Bottom - S(10));
            }
            hits.Add(new Hit { R = r, Tip = "Just start typing to search" });
        }

        void DrawCapsuleBar(Graphics g, Rectangle r, List<Segment> segs, long total, bool tips)
        {
            using (var clip = Rounded(r, r.Height / 2f))
            {
                var old = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);
                using (var b = new SolidBrush(Theme.Free)) g.FillRectangle(b, r);
                long sum = 0;
                foreach (var sg in segs) sum += Math.Max(0, sg.Bytes);
                if (total <= 0) total = Math.Max(1, sum);
                double scale = sum > total ? (double)total / sum : 1.0;
                double x = r.X;
                float gap = Math.Max(1, S(2));
                foreach (var sg in segs)
                {
                    if (sg.Bytes <= 0) continue;
                    double w = r.Width * (sg.Bytes * scale / total);
                    var rect = new RectangleF((float)x, r.Y, (float)Math.Max(w - gap, 1.5), r.Height);
                    using (var b = new SolidBrush(sg.Color)) g.FillRectangle(b, rect);
                    if (tips) hits.Add(new Hit { R = Rectangle.Round(rect), Tip = sg.Label + ": " + Fmt.Size(sg.Bytes) });
                    x += w;
                }
                g.Clip = old;
            }
        }

        void DrawLegend(Graphics g, List<Segment> segs, RectangleF area)
        {
            float x = area.X;
            foreach (var sg in segs)
            {
                if (sg.Bytes < 1024L * 1024) continue;
                string t = sg.Label + "  " + Fmt.Size(sg.Bytes);
                var tw = g.MeasureString(t, fRowSub).Width;
                if (x + tw + S(18) > area.Right) break;
                float cy = area.Y + area.Height / 2f;
                using (var b = new SolidBrush(sg.Color)) g.FillEllipse(b, x, cy - S(4), S(8), S(8));
                DrawTextRect(g, t, fRowSub, Theme.Dim, new RectangleF(x + S(12), area.Y, tw + S(4), area.Height), StringAlignment.Near, StringAlignment.Center, StringTrimming.None);
                x += tw + S(22);
            }
        }

        void DrawRing(Graphics g, RectangleF r, List<Segment> segs, long total, float thickness, string center, string centerSmall)
        {
            var arc = RectangleF.Inflate(r, -thickness / 2f, -thickness / 2f);
            using (var p = new Pen(Theme.Free, thickness)) g.DrawEllipse(p, arc);
            long sum = 0;
            if (segs != null) foreach (var sg in segs) sum += Math.Max(0, sg.Bytes);
            if (total <= 0) total = Math.Max(1, sum);
            double scale = sum > total ? (double)total / sum : 1.0;
            float start = -90f;
            if (segs != null)
                foreach (var sg in segs)
                {
                    if (sg.Bytes <= 0) continue;
                    float sweep = (float)(360.0 * sg.Bytes * scale / total);
                    if (sweep > 2.5f)
                        using (var p = new Pen(sg.Color, thickness)) g.DrawArc(p, arc, start + 1f, sweep - 2f);
                    else if (sweep > 0.3f)
                        using (var p = new Pen(sg.Color, thickness)) g.DrawArc(p, arc, start, sweep);
                    start += sweep;
                }
            if (center != null)
            {
                DrawTextRect(g, center, fRing, Theme.Text, new RectangleF(r.X, r.Y + r.Height / 2f - S(18), r.Width, S(26)), StringAlignment.Center, StringAlignment.Center, StringTrimming.None);
                DrawTextRect(g, centerSmall ?? "", fRingSmall, Theme.Dim, new RectangleF(r.X, r.Y + r.Height / 2f + S(6), r.Width, S(16)), StringAlignment.Center, StringAlignment.Center, StringTrimming.None);
            }
        }

        // ---------- rows
        void DrawRows(Graphics g, Size size)
        {
            if (Current == null) return;
            var lr = ListRect;
            var oldClip = g.Clip;
            g.SetClip(lr);
            int x0 = ContentX;
            int w = ContentRight - ContentX;
            float y = lr.Y + S(6) - Current.Scroll;
            for (int i = 0; i < Current.Rows.Count; i++)
            {
                var row = Current.Rows[i];
                int h = RowHeight(row);
                if (y + h >= lr.Y && y <= lr.Bottom)
                {
                    var rr = new Rectangle(x0, (int)y, w, h);
                    if (row.Kind == RowKind.Drive) DrawDriveCard(g, row, rr, i, i == Current.Selected);
                    else DrawRow(g, row, rr, i, i == Current.Selected);
                }
                y += h + Gap;
            }
            if (Current.Rows.Count == 0)
                DrawTextEnd(g, "Nothing here.", fRow, Theme.Dim, new RectangleF(x0, lr.Y + S(20), w, S(40)));

            float content = ContentHeight();
            if (content > lr.Height)
            {
                float track = lr.Height - S(20);
                float th = Math.Max(S(30), track * lr.Height / content);
                float ty = lr.Y + S(10) + (track - th) * (Current.Scroll / Math.Max(1, MaxScroll));
                FillRound(g, new RectangleF(size.Width - S(16), ty, S(4), th), S(2), Color.FromArgb(70, 255, 255, 255));
            }
            g.Clip = oldClip;
        }

        void CardBackground(Graphics g, Rectangle r, bool selected, bool hover)
        {
            FillRound(g, r, S(12), hover || selected ? Theme.CardHover : Theme.Card);
            if (selected)
            {
                FillRound(g, r, S(12), Color.FromArgb(14, Theme.Accent));
                StrokeRound(g, RectangleF.Inflate(r, -0.75f, -0.75f), S(12), Theme.Accent, Math.Max(1.5f, S(1.5f)));
            }
        }

        void DrawTile(Graphics g, Row row, int x, int cy)
        {
            var tile = new RectangleF(x, cy - S(18), S(36), S(36));
            if (row.Icon != null)
            {
                FillRound(g, tile, S(9), Color.FromArgb(14, 255, 255, 255));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(row.Icon, new Rectangle(x + S(4), cy - S(14), S(28), S(28)));
                return;
            }
            Color c = row.Marker.IsEmpty ? Theme.Dim : row.Marker;
            FillRound(g, tile, S(9), Color.FromArgb(38, c));
            if (!string.IsNullOrEmpty(row.IconGlyph) && glyphFamily != null)
                DrawTextRect(g, row.IconGlyph, fGlyphBig, c, tile, StringAlignment.Center, StringAlignment.Center);
            else
                using (var b = new SolidBrush(c)) g.FillEllipse(b, tile.X + S(13), tile.Y + S(13), S(10), S(10));
        }

        void DrawRow(Graphics g, Row row, Rectangle r, int index, bool selected)
        {
            if (row.Kind == RowKind.Header)
            {
                float ty = r.Bottom - S(22);
                DrawText(g, row.Text.ToUpperInvariant(), fHeader, Theme.Dim, r.X + S(2), ty);
                if (!string.IsNullOrEmpty(row.SizeText))
                {
                    var sw = g.MeasureString(row.SizeText, fHeader).Width;
                    DrawText(g, row.SizeText, fHeader, Theme.Faint, r.Right - sw - S(2), ty);
                }
                return;
            }
            if (row.Kind == RowKind.Para)
            {
                using (var b = new SolidBrush(row.Marker.IsEmpty ? Theme.Dim : row.Marker))
                    g.DrawString(row.Text ?? "", fPara, b, new RectangleF(r.X + S(4), r.Y + S(6), Math.Max(S(200), ContentRight - ContentX - S(40)), r.Height));
                return;
            }
            if (row.Kind == RowKind.Note)
            {
                if (glyphFamily != null)
                    DrawTextRect(g, "", fGlyph, Theme.Faint, new RectangleF(r.X + S(2), r.Y, S(20), r.Height), StringAlignment.Center, StringAlignment.Center);
                DrawTextEnd(g, row.Text, fSmall, Theme.Dim, new RectangleF(r.X + S(28), r.Y, r.Width - S(36), r.Height));
                return;
            }

            bool hover = hoverRow == index;
            CardBackground(g, r, selected, hover);
            hits.Add(new Hit { R = r, Row = index });

            int bx = r.Right - S(12);
            for (int i = row.Buttons.Count - 1; i >= 0; i--)
            {
                var b = row.Buttons[i];
                int bw = MeasureButton(g, b);
                bx -= bw;
                DrawButton(g, b, new Rectangle(bx, r.Y + (r.Height - S(32)) / 2, bw, S(32)), index, selected || hover);
                bx -= S(6);
            }

            int sizeW = S(100);
            int sx = bx - sizeW - S(8);
            if (!string.IsNullOrEmpty(row.SizeText))
                DrawTextRect(g, row.SizeText, fSize, Theme.Text, new RectangleF(sx, r.Y, sizeW, r.Height), StringAlignment.Far, StringAlignment.Center);

            int rightLimit = sx - S(12);
            if (!string.IsNullOrEmpty(row.Badge))
            {
                var bwid = g.MeasureString(row.Badge, fRowSub).Width + S(16);
                var brc = new RectangleF(rightLimit - bwid, r.Y + (r.Height - S(22)) / 2f, bwid, S(22));
                FillRound(g, brc, S(6), Color.FromArgb(34, Theme.Warn));
                DrawTextRect(g, row.Badge, fRowSub, Theme.Warn, brc, StringAlignment.Center, StringAlignment.Center, StringTrimming.None);
                rightLimit = (int)(brc.X - S(12));
            }
            if (row.Fraction >= 0)
            {
                int fw = S(110);
                var fr = new RectangleF(rightLimit - fw, r.Y + r.Height / 2f - S(2), fw, S(4));
                FillRound(g, fr, S(2), Theme.Free);
                float fillW = (float)(fw * Math.Min(1, row.Fraction));
                if (fillW >= 1)
                    FillRound(g, new RectangleF(fr.X, fr.Y, Math.Max(fillW, S(4)), fr.Height), S(2), row.Marker.IsEmpty ? Theme.Accent : row.Marker);
                rightLimit -= fw + S(14);
            }

            int cy = r.Y + r.Height / 2;
            int tx = r.X + S(14);
            DrawTile(g, row, tx, cy);
            tx += S(50);

            float textW = Math.Max(S(60), rightLimit - tx);
            if (string.IsNullOrEmpty(row.SubText))
                DrawTextEnd(g, row.Text, fRow, Theme.Text, new RectangleF(tx, r.Y, textW, r.Height));
            else
            {
                DrawTextEnd(g, row.Text, fRow, Theme.Text, new RectangleF(tx, r.Y + S(9), textW, S(24)));
                DrawTextRect(g, row.SubText, fRowSub, Theme.Dim, new RectangleF(tx, r.Y + S(33), textW, S(18)), StringAlignment.Near, StringAlignment.Center);
            }
        }

        void DrawDriveCard(Graphics g, Row row, Rectangle r, int index, bool selected)
        {
            bool hover = hoverRow == index;
            CardBackground(g, r, selected, hover);
            hits.Add(new Hit { R = r, Row = index });
            int ring = S(100);
            var rr = new RectangleF(r.X + S(18), r.Y + (r.Height - ring) / 2f, ring, ring);
            DrawRing(g, rr, row.Segments, row.SegTotal, S(11), row.RingText, row.Segments != null ? "used" : "");
            int tx = r.X + S(18) + ring + S(24);
            int right = r.Right - S(48);
            DrawTextEnd(g, row.Text, fDrive, Theme.Text, new RectangleF(tx, r.Y + S(16), right - tx - S(110), S(28)));
            if (!string.IsNullOrEmpty(row.SizeText))
                DrawTextRect(g, row.SizeText, fSize, Theme.Text, new RectangleF(right - S(110), r.Y + S(16), S(110), S(28)), StringAlignment.Far, StringAlignment.Center);
            if (!string.IsNullOrEmpty(row.SubText))
                DrawTextEnd(g, row.SubText, fRowSub, Theme.Dim, new RectangleF(tx, r.Y + S(44), right - tx, S(18)));
            if (row.Segments != null)
            {
                DrawCapsuleBar(g, new Rectangle(tx, r.Y + S(72), right - tx, S(8)), row.Segments, row.SegTotal, false);
                DrawLegend(g, row.Segments, new RectangleF(tx, r.Y + S(90), right - tx, S(22)));
            }
            if (glyphFamily != null)
                DrawTextRect(g, "", fGlyph, hover || selected ? Theme.Accent : Theme.Faint, new RectangleF(r.Right - S(40), r.Y, S(24), r.Height), StringAlignment.Center, StringAlignment.Center);
        }

        void DrawBusy(Graphics g, Size size)
        {
            var lr = new Rectangle(ContentX, S(100), ContentRight - ContentX, size.Height - S(100) - FooterH);
            int ring = S(150);
            float cx = lr.X + lr.Width / 2f;
            float y = lr.Y + Math.Max(S(10), lr.Height / 2f - S(170));
            var rr = new RectangleF(cx - ring / 2f, y, ring, ring);
            double p = Math.Max(0, Math.Min(1, BusyProgress));
            var arc = RectangleF.Inflate(rr, -S(6), -S(6));
            using (var pen = new Pen(Theme.Free, S(10))) g.DrawEllipse(pen, arc);
            if (p > 0)
                using (var pen = new Pen(Theme.Accent, S(10)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, arc, -90, (float)(360 * p));
            else
            {
                float a = (float)((DateTime.Now.TimeOfDay.TotalMilliseconds / 3) % 360);
                using (var pen = new Pen(Theme.Accent, S(10)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, arc, a, 70);
            }
            DrawTextRect(g, p > 0 ? ((int)(p * 100)).ToString() + "%" : "…", fRing, Theme.Text, rr, StringAlignment.Center, StringAlignment.Center, StringTrimming.None);
            y += ring + S(26);
            var w = Math.Min(lr.Width, S(700));
            DrawTextRect(g, BusyTitle, fTitle, Theme.Text, new RectangleF(cx - w / 2f, y, w, S(40)), StringAlignment.Center, StringAlignment.Center);
            y += S(46);
            DrawTextRect(g, BusyLine1, fSize, Theme.Text, new RectangleF(cx - w / 2f, y, w, S(24)), StringAlignment.Center, StringAlignment.Center);
            y += S(28);
            foreach (var d in BusyDetails)
            {
                DrawTextRect(g, d, fSmall, Theme.Dim, new RectangleF(cx - w / 2f, y, w, S(22)), StringAlignment.Center, StringAlignment.Center);
                y += S(22);
            }
            DrawTextRect(g, BusyLine2, fRowSub, Theme.Faint, new RectangleF(cx - w / 2f, y + S(6), w, S(20)), StringAlignment.Center, StringAlignment.Center);
            y += S(44);
            if (BusyCancel != null)
            {
                var cb = new RowButton { Text = "Cancel", Click = BusyCancel };
                int bw = MeasureButton(g, cb);
                DrawButton(g, cb, new Rectangle((int)(cx - bw / 2f), (int)y, bw, S(32)), -1, true);
            }
        }

        void DrawFooter(Graphics g, Size size)
        {
            int fy = size.Height - FooterH;
            using (var p = new Pen(Theme.Line, 1)) g.DrawLine(p, SideW, fy, size.Width, fy);
            float x = ContentX;
            float cy = fy + FooterH / 2f;
            var hintsList = new[] { new[] { "Enter", "Open" }, new[] { "Esc", "Back" }, new[] { "Del", "Delete" } };
            foreach (var h in hintsList)
            {
                var kw = g.MeasureString(h[0], fRowSub).Width + S(12);
                var kr = new RectangleF(x, cy - S(10), kw, S(20));
                FillRound(g, kr, S(5), Color.FromArgb(34, 255, 255, 255));
                DrawTextRect(g, h[0], fRowSub, Theme.Text, kr, StringAlignment.Center, StringAlignment.Center, StringTrimming.None);
                x += kw + S(6);
                var tw = g.MeasureString(h[1], fRowSub).Width;
                DrawTextRect(g, h[1], fRowSub, Theme.Dim, new RectangleF(x, cy - S(10), tw + S(4), S(20)), StringAlignment.Near, StringAlignment.Center, StringTrimming.None);
                x += tw + S(20);
            }
            float sx = x + S(10);
            DrawTextRect(g, StatusText, fRowSub, Theme.Faint, new RectangleF(sx, cy - S(10), ContentRight - sx, S(20)), StringAlignment.Far, StringAlignment.Center);
        }

        void DrawToast(Graphics g, Size size)
        {
            float area = ContentRight - ContentX;
            var tw = Math.Min(area, g.MeasureString(toast, fSmall).Width + S(56));
            var r = new RectangleF(ContentX + (area - tw) / 2f, size.Height - FooterH - S(62), tw, S(42));
            FillRound(g, r, S(12), Color.FromArgb(245, 34, 38, 45));
            StrokeRound(g, r, S(12), Theme.Line, 1);
            if (glyphFamily != null)
                DrawTextRect(g, "", fGlyph, Theme.Accent, new RectangleF(r.X + S(10), r.Y, S(24), r.Height), StringAlignment.Center, StringAlignment.Center);
            DrawTextRect(g, toast, fSmall, Theme.Text, new RectangleF(r.X + S(38), r.Y, r.Width - S(48), r.Height), StringAlignment.Near, StringAlignment.Center);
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
