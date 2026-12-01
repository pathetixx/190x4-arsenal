using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Arsenal
{
    // The window: the catalog as a checklist and one button that installs everything checked.
    // Painted by hand in the 190x4 style; layout is in 96-dpi units scaled by k.
    sealed class MainForm : Form
    {
        const int W = 860, Top0 = 104, RowH = 50, GroupH = 28, FootH = 84;
        enum Phase { Loading, Failed, Ready, Running, Finished }

        static readonly Color Bg = Color.FromArgb(10, 10, 15), HoverBg = Color.FromArgb(18, 18, 26), Rule = Color.FromArgb(30, 30, 42),
            Ink = Color.FromArgb(236, 236, 242), Soft = Color.FromArgb(150, 150, 166), Faint = Color.FromArgb(96, 96, 112),
            Red = Color.FromArgb(255, 45, 77), Amber = Color.FromArgb(240, 168, 72);
        static readonly StringFormat Typo = StringFormat.GenericTypographic;
        static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

        readonly PrivateFontCollection fonts = new PrivateFontCollection();
        readonly Image mark = Image.FromStream(new MemoryStream(Program.Resource("mark.png")));
        readonly List<Row> rows = new List<Row>();
        readonly List<KeyValuePair<float, string>> groups = new List<KeyValuePair<float, string>>();
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 50 };
        Catalog catalog;
        List<Row> jobs;
        Phase phase = Phase.Loading;
        string headline = "", note = "";
        float k = 1, footY = 572, spin;
        object hover;
        bool closeConfirmed;
        Font fWord, fSub, fName, fDesc, fMeta, fGroup, fButton, fHead;

        [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, out uint n);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);

        public MainForm()
        {
            var font = Program.Resource("Orbitron-Bold.ttf");
            var mem = Marshal.AllocCoTaskMem(font.Length);
            Marshal.Copy(font, 0, mem, font.Length);
            uint added;
            AddFontMemResourceEx(mem, (uint)font.Length, IntPtr.Zero, out added);
            fonts.AddMemoryFont(mem, font.Length);
            Text = Program.Name;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            BackColor = Bg;
            Icon = new Icon(new MemoryStream(Program.Resource("app.ico")));
            AutoScaleMode = AutoScaleMode.None;
            k = DeviceDpi / 96f;
            MakeFonts();
            SetHeight(footY);
            ticker.Tick += (s, e) => { spin = (spin + 12) % 360; Invalidate(); };
            Summarize();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000;      // WS_MINIMIZEBOX: the taskbar button minimizes and restores
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LoadCatalog();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            k = e.DeviceDpiNew / 96f;
            MakeFonts();
            ClientSize = new Size((int)(W * k), (int)((footY + FootH) * k));
            Invalidate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (phase == Phase.Running && !closeConfirmed)
            {
                if (MessageBox.Show(this, "Установка ещё идёт. Прервать её?", Program.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                closeConfirmed = true;
                Runner.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        // ---- data ----

        async void LoadCatalog()
        {
            phase = Phase.Loading;
            Summarize();
            ticker.Start();
            try
            {
                var c = await Task.Run(() => Catalog.Load());
                var list = c.Apps.Select(a => new Row { App = a }).ToList();
                await Task.Run(() =>
                {
                    foreach (var r in list)
                    {
                        r.Installed = Detect.Version(r.App);
                        r.Checked = r.Installed == null;
                    }
                });
                catalog = c;
                rows.Clear();
                rows.AddRange(list);
                LayoutRows();
                phase = Phase.Ready;
                LoadIcons();
            }
            catch (Exception e)
            {
                Log.Write("catalog: " + e);
                phase = Phase.Failed;
            }
            ticker.Stop();
            Summarize();
            Invalidate();
        }

        void LoadIcons()
        {
            foreach (var r in rows)
            {
                var row = r;
                if (string.IsNullOrEmpty(row.App.IconUrl)) continue;
                Task.Run(() =>
                {
                    try
                    {
                        Image img;
                        using (var ms = new MemoryStream(Http.GetBytes(row.App.IconUrl, 15000)))
                        using (var src = Image.FromStream(ms))
                            img = new Bitmap(src);
                        BeginInvoke((Action)(() => { row.Icon = img; Invalidate(); }));
                    }
                    catch (Exception e) { Log.Write("icon " + row.App.Id + ": " + e.Message); }
                });
            }
        }

        async void Act()
        {
            if (phase == Phase.Failed) { LoadCatalog(); return; }
            if (phase == Phase.Finished) { Close(); return; }
            if (phase != Phase.Ready) return;
            jobs = rows.Where(r => r.Checked).ToList();
            if (jobs.Count == 0) return;
            phase = Phase.Running;
            hover = null;
            Cursor = Cursors.Default;
            ticker.Start();
            try { await Task.Run(() => Runner.Run(jobs, catalog)); }
            catch (Exception e) { Log.Write("run: " + e); }
            ticker.Stop();
            foreach (var r in rows) r.Installed = Detect.Version(r.App);
            phase = Phase.Finished;
            Summarize();
            Invalidate();
            Activate();
        }

        void Toggle(Row r)
        {
            r.Checked = !r.Checked;
            if (r.Checked)
            {
                // Checking a program checks what it needs (Bloodmoon needs Steam) unless that is already installed.
                foreach (var id in r.App.Requires)
                {
                    var dep = rows.FirstOrDefault(x => x.App.Id == id);
                    if (dep != null && dep.Installed == null) dep.Checked = true;
                }
            }
            else if (r.Installed == null)
            {
                foreach (var x in rows)
                    if (x.Checked && x.App.Requires.Contains(r.App.Id)) x.Checked = false;
            }
            Summarize();
            Invalidate();
        }

        void Summarize()
        {
            switch (phase)
            {
                case Phase.Loading:
                    headline = "Загружаю список программ";
                    note = "Сервер 190x4, запасной путь через GitHub";
                    break;
                case Phase.Failed:
                    headline = "Список программ недоступен";
                    note = "Проверь интернет и нажми «Повторить»";
                    break;
                case Phase.Ready:
                    var sel = rows.Where(r => r.Checked).ToList();
                    if (sel.Count == 0)
                    {
                        headline = rows.All(r => r.Installed != null) ? "Всё уже установлено" : "Ничего не выбрано";
                        note = "Отметь программы, которые нужно поставить";
                        break;
                    }
                    headline = "Выбрано: " + sel.Count + " · " + HumanSize(sel.Sum(r => r.App.Size));
                    var windows = sel.Where(r => r.App.Window).Select(r => Short(r.App.Name)).ToList();
                    note = windows.Count == 0
                        ? "Всё поставится само, Windows может спросить разрешение"
                        : "В конце по очереди откроются окна: " + string.Join(", ", windows);
                    break;
                case Phase.Finished:
                    var ok = jobs.Count(r => r.State == RowState.Done);
                    var bad = jobs.Where(r => r.State == RowState.Failed || r.State == RowState.Skipped).Select(r => Short(r.App.Name)).ToList();
                    headline = bad.Count == 0 ? "Готово, всё установлено" : "Установлено " + ok + " из " + jobs.Count;
                    note = bad.Count == 0 ? "Окно можно закрывать" : "Не получилось: " + string.Join(", ", bad);
                    break;
            }
        }

        void LayoutRows()
        {
            groups.Clear();
            float y = Top0;
            string group = null;
            foreach (var r in rows)
            {
                if (r.App.Group != group)
                {
                    group = r.App.Group;
                    if (group.Length > 0)
                    {
                        groups.Add(new KeyValuePair<float, string>(y, group));
                        y += GroupH;
                    }
                }
                r.Rect = new RectangleF(16, y, W - 32, RowH);
                y += RowH;
            }
            SetHeight(Math.Max(y + 12, 360));
        }

        void SetHeight(float foot)
        {
            footY = foot;
            var visible = Visible;
            var center = new Point(Left + Width / 2, Top + Height / 2);
            ClientSize = new Size((int)(W * k), (int)((foot + FootH) * k));
            if (visible) Location = new Point(center.X - Width / 2, center.Y - Height / 2);
        }

        static string Short(string name) { return name.StartsWith("190x4 ") ? name.Substring(6) : name; }

        static string HumanSize(long bytes)
        {
            if (bytes <= 0) return "";
            var mb = bytes / 1048576.0;
            if (mb >= 1000) return (mb / 1024).ToString("0.0", Ru) + " ГБ";
            return Math.Max(1, Math.Round(mb)).ToString("0", Ru) + " МБ";
        }

        static string Meta(App a)
        {
            return string.Join(" · ", new[] { a.Version, HumanSize(a.Size) }.Where(s => !string.IsNullOrEmpty(s)));
        }

        // ---- input ----

        RectangleF R(float x, float y, float w, float h) { return new RectangleF(x * k, y * k, w * k, h * k); }
        RectangleF S(RectangleF r) { return R(r.X, r.Y, r.Width, r.Height); }
        RectangleF CloseRect { get { return R(W - 52, 10, 40, 34); } }
        RectangleF MinRect { get { return R(W - 96, 10, 40, 34); } }
        RectangleF ButtonRect { get { return R(W - 252, footY + 16, 220, 52); } }
        RectangleF LogRect { get { return R(W - 252 - 156, footY + 30, 140, 24); } }

        bool LogVisible
        {
            get { return phase == Phase.Finished && jobs != null && jobs.Any(r => r.State == RowState.Failed || r.State == RowState.Skipped); }
        }

        bool ButtonEnabled
        {
            get { return phase == Phase.Failed || phase == Phase.Finished || (phase == Phase.Ready && rows.Any(r => r.Checked)); }
        }

        string ButtonText
        {
            get
            {
                switch (phase)
                {
                    case Phase.Loading: return "ЗАГРУЗКА";
                    case Phase.Failed: return "ПОВТОРИТЬ";
                    case Phase.Running: return "УСТАНОВКА";
                    case Phase.Finished: return "ЗАКРЫТЬ";
                    default: return "УСТАНОВИТЬ";
                }
            }
        }

        object HitTest(Point p)
        {
            if (CloseRect.Contains(p)) return "close";
            if (MinRect.Contains(p)) return "min";
            if (ButtonEnabled && ButtonRect.Contains(p)) return "button";
            if (LogVisible && LogRect.Contains(p)) return "log";
            if (phase == Phase.Ready)
                foreach (var r in rows)
                    if (S(r.Rect).Contains(p)) return r;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var h = HitTest(e.Location);
            if (!Equals(h, hover)) { hover = h; Invalidate(); }
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != null) { hover = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var h = HitTest(e.Location);
            var row = h as Row;
            if (row != null) { Toggle(row); return; }
            switch (h as string)
            {
                case "close": Close(); return;
                case "min": WindowState = FormWindowState.Minimized; return;
                case "button": Act(); return;
                case "log": OpenLog(); return;
            }
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        }

        static void OpenLog()
        {
            try { Process.Start(new ProcessStartInfo(Log.Path) { UseShellExecute = true }); }
            catch (Exception e) { Log.Write("open log: " + e.Message); }
        }

        // ---- painting ----

        void MakeFonts()
        {
            foreach (var old in new[] { fWord, fSub, fName, fDesc, fMeta, fGroup, fButton, fHead })
                if (old != null) old.Dispose();
            var orb = fonts.Families[0];
            fWord = new Font(orb, 22 * k, orb.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel);
            fSub = Ui(13);
            fName = Ui(14.5f, true);
            fDesc = Ui(12.5f);
            fMeta = Ui(12);
            fGroup = Tech(11.5f);
            fButton = Tech(16);
            fHead = Ui(14.5f, true);
        }

        Font Ui(float px, bool semibold = false)
        {
            return new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", px * k, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        // Bahnschrift ships with Windows 10 1709 and later; anything older falls back to Segoe UI.
        Font Tech(float px)
        {
            var f = new Font("Bahnschrift SemiBold", px * k, FontStyle.Regular, GraphicsUnit.Pixel);
            if (f.Name == "Bahnschrift SemiBold") return f;
            f.Dispose();
            return Ui(px, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Bg);
            PaintHeader(g);
            if (phase == Phase.Loading || phase == Phase.Failed) PaintCenter(g);
            else
            {
                foreach (var grp in groups) PaintGroup(g, grp.Key, grp.Value);
                for (var i = 0; i < rows.Count; i++) PaintRow(g, rows[i], i == rows.Count - 1);
            }
            PaintFooter(g);
            using (var p = new Pen(Color.FromArgb(70, Red), 1)) g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        void Draw(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment align = StringAlignment.Near)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = align, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                g.DrawString(s, f, b, r, sf);
        }

        void PaintHeader(Graphics g)
        {
            g.DrawImage(mark, R(26, 22, 44, 44));
            using (var white = new SolidBrush(Ink))
            using (var red = new SolidBrush(Red))
            {
                var x = 84 * k;
                var y = 20 * k;
                g.DrawString("190x4", fWord, white, x, y, Typo);
                x += g.MeasureString("190x4", fWord, PointF.Empty, Typo).Width + 12 * k;
                g.DrawString("ARSENAL", fWord, red, x, y, Typo);
            }
            Draw(g, "Программы 190x4 на свежую Windows · v" + Program.Version.ToString(3), fSub, Soft, R(85, 50, 560, 22));

            var mr = MinRect;
            var cr = CloseRect;
            if (Equals(hover, "min")) using (var b = new SolidBrush(HoverBg)) g.FillRectangle(b, mr);
            if (Equals(hover, "close")) using (var b = new SolidBrush(Color.FromArgb(70, Red))) g.FillRectangle(b, cr);
            using (var p = new Pen(Ink, 1.6f * k))
            {
                g.DrawLine(p, mr.X + 14 * k, mr.Y + 17 * k, mr.X + 26 * k, mr.Y + 17 * k);
                g.DrawLine(p, cr.X + 14 * k, cr.Y + 11 * k, cr.X + 26 * k, cr.Y + 23 * k);
                g.DrawLine(p, cr.X + 26 * k, cr.Y + 11 * k, cr.X + 14 * k, cr.Y + 23 * k);
            }

            var rule = R(24, 84, W - 48, 1.5f);
            using (var b = new LinearGradientBrush(new RectangleF(rule.X - 1, rule.Y, rule.Width + 2, rule.Height + 1), Color.FromArgb(230, Red), Color.FromArgb(0, Red), LinearGradientMode.Horizontal))
                g.FillRectangle(b, rule);
        }

        void PaintCenter(Graphics g)
        {
            var mid = Top0 + (footY - Top0) / 2;
            if (phase == Phase.Loading)
                using (var p = new Pen(Red, 2.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(p, (W / 2 - 14) * k, (mid - 44) * k, 28 * k, 28 * k, spin, 270);
            Draw(g, phase == Phase.Loading ? "Получаю список программ" : "Не удалось получить список программ",
                fHead, phase == Phase.Failed ? Amber : Soft, R(0, mid, W, 28), StringAlignment.Center);
        }

        void PaintGroup(Graphics g, float y, string name)
        {
            var label = name.ToUpper(Ru).Replace("190X4", "190x4");
            var r = R(34, y + 6, W - 68, GroupH - 8);
            Draw(g, label, fGroup, Faint, r);
            var w = g.MeasureString(label, fGroup).Width;
            using (var p = new Pen(Rule, 1))
                g.DrawLine(p, r.X + w + 8 * k, r.Y + r.Height / 2, (W - 32) * k, r.Y + r.Height / 2);
        }

        void PaintRow(Graphics g, Row r, bool last)
        {
            var y = r.Rect.Y;
            var idle = phase == Phase.Ready || r.State == RowState.Idle;
            var outside = phase != Phase.Ready && r.State == RowState.Idle;   // not part of this run
            if (phase == Phase.Ready && hover == r)
                using (var b = new SolidBrush(HoverBg)) g.FillRectangle(b, S(r.Rect));

            var box = R(34, y + 16, 18, 18);
            if (idle) PaintCheck(g, box, r.Checked, phase == Phase.Ready);
            else PaintState(g, box, r);

            var icon = R(66, y + 9, 32, 32);
            if (r.Icon != null) g.DrawImage(r.Icon, icon);
            else PaintMonogram(g, icon, r.App.Name);

            var textW = W - 112 - 312;
            var nameColor = outside ? Faint : (r.Checked || phase != Phase.Ready ? Ink : Soft);
            Draw(g, r.App.Name, fName, nameColor, R(112, y + 5, textW, 22));
            Draw(g, r.App.Description, fDesc, outside ? Faint : Soft, R(112, y + 25, textW, 20));

            var line1 = R(W - 312, y + 5, 280, 22);
            var line2 = R(W - 312, y + 25, 280, 20);
            if (idle)
            {
                Draw(g, Meta(r.App), fMeta, outside ? Faint : Soft, line1, StringAlignment.Far);
                var state = r.Installed != null
                    ? "установлено" + (r.Installed.Length > 0 ? " · " + r.Installed : "")
                    : (r.App.Window ? "своё окно установки" : "ставится без окон");
                Draw(g, state, fMeta, Faint, line2, StringAlignment.Far);
            }
            else
            {
                Draw(g, StatusText(r), fMeta, StatusColor(r), line1, StringAlignment.Far);
                Draw(g, Meta(r.App), fMeta, Faint, line2, StringAlignment.Far);
            }

            if (r.State == RowState.Downloading)
            {
                var bar = R(112, y + RowH - 4, W - 144, 2);
                using (var b = new SolidBrush(Rule)) g.FillRectangle(b, bar);
                using (var b = new SolidBrush(Red)) g.FillRectangle(b, bar.X, bar.Y, bar.Width * r.Percent / 100f, bar.Height);
            }
            else if (!last)
                using (var p = new Pen(Color.FromArgb(22, 22, 32), 1))
                    g.DrawLine(p, 112 * k, (y + RowH) * k - 0.5f, (W - 32) * k, (y + RowH) * k - 0.5f);
        }

        static string StatusText(Row r)
        {
            return r.State == RowState.Downloading ? "Скачиваю · " + r.Percent + "%" : r.Status;
        }

        static Color StatusColor(Row r)
        {
            switch (r.State)
            {
                case RowState.Done: return Ink;
                case RowState.Failed: return Amber;
                case RowState.Installing:
                case RowState.Waiting: return Red;
                case RowState.Downloading:
                case RowState.Verifying: return Soft;
                default: return Faint;
            }
        }

        // The 190x4 plate: top-left and bottom-right corners cut.
        static GraphicsPath Cut(RectangleF r, float c)
        {
            var path = new GraphicsPath();
            path.AddPolygon(new[]
            {
                new PointF(r.X + c, r.Y), new PointF(r.Right, r.Y), new PointF(r.Right, r.Bottom - c),
                new PointF(r.Right - c, r.Bottom), new PointF(r.X, r.Bottom), new PointF(r.X, r.Y + c)
            });
            return path;
        }

        void PaintCheck(Graphics g, RectangleF r, bool on, bool active)
        {
            using (var path = Cut(r, 4 * k))
            {
                if (!on)
                {
                    using (var p = new Pen(active ? Soft : Faint, 1.4f * k)) g.DrawPath(p, path);
                    return;
                }
                using (var b = new SolidBrush(active ? Red : Color.FromArgb(110, Red))) g.FillPath(b, path);
            }
            using (var p = new Pen(Color.White, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(p, new[] { new PointF(r.X + 4.5f * k, r.Y + 9.5f * k), new PointF(r.X + 7.8f * k, r.Y + 12.8f * k), new PointF(r.X + 13.5f * k, r.Y + 5.5f * k) });
        }

        void PaintState(Graphics g, RectangleF r, Row row)
        {
            var cx = r.X + r.Width / 2;
            var cy = r.Y + r.Height / 2;
            switch (row.State)
            {
                case RowState.Done:
                    PaintCheck(g, r, true, true);
                    break;
                case RowState.Failed:
                    using (var path = Cut(r, 4 * k))
                    using (var p = new Pen(Amber, 1.6f * k))
                        g.DrawPath(p, path);
                    using (var p = new Pen(Amber, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(p, cx, r.Y + 4.5f * k, cx, r.Y + 10.5f * k);
                        g.DrawLine(p, cx, r.Y + 13.6f * k, cx, r.Y + 13.8f * k);
                    }
                    break;
                case RowState.Skipped:
                    using (var p = new Pen(Faint, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(p, r.X + 4 * k, cy, r.Right - 4 * k, cy);
                    break;
                case RowState.Queued:
                case RowState.Ready:
                    using (var p = new Pen(Faint, 1.4f * k))
                        g.DrawEllipse(p, cx - 5 * k, cy - 5 * k, 10 * k, 10 * k);
                    break;
                default:
                    using (var p = new Pen(Red, 2.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(p, cx - 7 * k, cy - 7 * k, 14 * k, 14 * k, spin, 270);
                    break;
            }
        }

        void PaintMonogram(Graphics g, RectangleF r, string name)
        {
            using (var path = Cut(r, 6 * k))
            {
                using (var b = new SolidBrush(Color.FromArgb(20, 20, 28))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(120, Red), 1.2f * k)) g.DrawPath(p, path);
            }
            Draw(g, name.Substring(0, 1).ToUpper(Ru), fName, Ink, r, StringAlignment.Center);
        }

        void PaintFooter(Graphics g)
        {
            var y = footY;
            using (var p = new Pen(Rule, 1)) g.DrawLine(p, 16 * k, y * k, (W - 16) * k, y * k);
            var head = headline;
            var sub = note;
            if (phase == Phase.Running && jobs != null && jobs.Count > 0)
            {
                var done = jobs.Count(r => r.State >= RowState.Done);
                using (var b = new SolidBrush(Red)) g.FillRectangle(b, 16 * k, y * k - 1, (W - 32) * k * done / jobs.Count, 2 * k);
                head = "Установка: " + done + " из " + jobs.Count;
                var cur = jobs.FirstOrDefault(r => r.State == RowState.Installing || r.State == RowState.Waiting);
                sub = cur != null ? Short(cur.App.Name) + " · " + cur.Status : "Скачиваю установщики";
            }
            var left = ButtonRect.X / k - 32 - 24 - (LogVisible ? 160 : 0);
            Draw(g, head, fHead, Ink, R(32, y + 16, left, 24));
            Draw(g, sub, fDesc, Soft, R(32, y + 42, left, 22));
            if (LogVisible) Draw(g, "Открыть журнал", fMeta, Equals(hover, "log") ? Ink : Soft, LogRect, StringAlignment.Far);
            PaintButton(g);
        }

        void PaintButton(Graphics g)
        {
            var r = ButtonRect;
            var on = ButtonEnabled;
            var hot = on && Equals(hover, "button");
            using (var path = Cut(r, 12 * k))
            {
                if (on)
                {
                    using (var glow = new Pen(Color.FromArgb(hot ? 70 : 36, Red), 6 * k) { LineJoin = LineJoin.Round })
                        g.DrawPath(glow, path);
                    using (var b = new LinearGradientBrush(r, hot ? Color.FromArgb(255, 86, 112) : Color.FromArgb(255, 58, 88),
                        hot ? Color.FromArgb(224, 36, 64) : Color.FromArgb(196, 22, 50), LinearGradientMode.Vertical))
                        g.FillPath(b, path);
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(30, 18, 24))) g.FillPath(b, path);
                    using (var p = new Pen(Color.FromArgb(70, Red), 1)) g.DrawPath(p, path);
                }
            }
            Draw(g, ButtonText, fButton, on ? Color.White : Faint, r, StringAlignment.Center);
        }
    }
}
