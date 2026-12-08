using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class GameProgramsDialog : Form
    {
        private readonly Font dialogFont = new Font("Microsoft YaHei UI", 9f);
        private readonly Rectangle workArea;
        private readonly Dictionary<string, ProgramEntry> chosen = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProgramEntry> programs = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly TextBox search = new TextBox { AccessibleName = "搜索游戏程序" };
        private readonly ListView rows = new ListView
        {
            View = View.Details, FullRowSelect = true, CheckBoxes = true, ShowItemToolTips = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = "游戏程序"
        };
        private readonly Label summary = new Label { AutoSize = true };
        private bool filling;
        private bool scanning;
        public ProgramEntry[] Selection { get { return chosen.Values.ToArray(); } }

        public GameProgramsDialog(ProgramEntry[] selection, Icon icon, Rectangle workArea)
        {
            this.workArea = workArea;
            foreach (ProgramEntry entry in selection)
                chosen[entry.Path] = programs[entry.Path] = entry;

            SuspendLayout();
            Text = "选择游戏程序";
            Icon = icon;
            Font = dialogFont;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;
            Location = workArea.Location;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(573, 402);
            var caption = new Label { Text = "搜索程序", AutoSize = true, Location = new Point(12, 15) };
            search.SetBounds(76, 12, 384, 24);
            var add = new Button { Text = "添加程序…", Bounds = new Rectangle(469, 10, 92, 28) };
            add.Click += delegate { AddProgramFiles(); };
            rows.SetBounds(12, 47, 549, 305);
            rows.Columns.Add("程序", 197);
            rows.Columns.Add("路径", 320);
            rows.Resize += delegate
            {
                rows.Columns[0].Width = rows.ClientSize.Width * 35 / 100;
                rows.Columns[1].Width = Math.Max(50, rows.ClientSize.Width - rows.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 4);
            };
            rows.ItemChecked += delegate(object sender, ItemCheckedEventArgs e)
            {
                if (filling || e.Item.Tag == null) return;
                var app = (ProgramEntry)e.Item.Tag;
                if (e.Item.Checked) chosen[app.Path] = app;
                else chosen.Remove(app.Path);
                UpdateSummary();
            };
            search.TextChanged += delegate { RefreshRows(); };
            summary.Location = new Point(12, 371);
            var ok = new Button { Text = "确定", Bounds = new Rectangle(400, 364, 76, 27), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Bounds = new Rectangle(485, 364, 76, 27), DialogResult = DialogResult.Cancel };
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { caption, search, add, rows, summary, ok, cancel });
            ResumeLayout(true);
            RefreshRows();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Location = new Point(workArea.Left + Math.Max(0, (workArea.Width - Width) / 2),
                workArea.Top + Math.Max(0, (workArea.Height - Height) / 2));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            scanning = true;
            UpdateSummary();
            var worker = new Thread(() =>
            {
                ProgramEntry[] found = new ProgramEntry[0];
                try { found = WindowsPrograms.Scan(); }
                catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Rover game program scan: {0}", error.GetType().Name); }
                try { BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    foreach (ProgramEntry app in found)
                        if (!programs.ContainsKey(app.Path)) programs[app.Path] = app;
                    scanning = false;
                    RefreshRows();
                })); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void AddProgramFiles()
        {
            using (var picker = new OpenFileDialog
            {
                Title = "选择游戏的可执行文件", Filter = "程序文件 (*.exe)|*.exe",
                CheckFileExists = true, Multiselect = true, RestoreDirectory = true
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                foreach (string file in picker.FileNames)
                {
                    ProgramEntry app = WindowsPrograms.FromFile(file);
                    if (app != null) chosen[app.Path] = programs[app.Path] = app;
                }
                search.Clear();
                RefreshRows();
            }
        }

        private void RefreshRows()
        {
            filling = true;
            rows.BeginUpdate();
            try
            {
                rows.Items.Clear();
                string term = search.Text.Trim();
                foreach (ProgramEntry app in programs.Values.OrderByDescending(program => chosen.ContainsKey(program.Path))
                    .ThenBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (app.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) < 0
                        && app.Path.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var row = new ListViewItem(app.Name) { Tag = app, ToolTipText = app.Path, Checked = chosen.ContainsKey(app.Path) };
                    row.SubItems.Add(app.Path);
                    rows.Items.Add(row);
                }
            }
            finally
            {
                rows.EndUpdate();
                filling = false;
            }
            UpdateSummary();
        }

        private void UpdateSummary() { summary.Text = (scanning ? "正在扫描程序…  " : "") + "已选 " + chosen.Count + " 个游戏程序"; }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) dialogFont.Dispose();
        }
    }
}
