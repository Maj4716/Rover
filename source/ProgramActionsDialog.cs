using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class ProgramActionsDialog : Form
    {
        private readonly Font dialogFont = new Font("Microsoft YaHei UI", 9f);
        private readonly Rectangle workArea;
        private readonly Func<ProgramActionRule[], bool> save;
        private readonly Dictionary<string, ProgramActionRule> rules = new Dictionary<string, ProgramActionRule>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProgramEntry> programs = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProgramEntry> manual = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly TextBox search = new TextBox { AccessibleName = "搜索程序" };
        private readonly Button scan = new Button { Text = "重新扫描" };
        private readonly ListView appList = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            AccessibleName = "程序列表"
        };
        private readonly Label name = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TextBox path = new TextBox { ReadOnly = true, AccessibleName = "程序路径" };
        private readonly CheckedListBox actions = new CheckedListBox
        {
            CheckOnClick = true, IntegralHeight = false, AccessibleName = "可触发的动作"
        };
        private readonly Label status = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private ProgramEntry selected;
        private bool populating;
        private bool updatingActions;
        private bool scanning;
        private bool scanFailed;

        public ProgramActionsDialog(ProgramActionRule[] existing, Icon icon, Rectangle workArea, Func<ProgramActionRule[], bool> save)
        {
            this.workArea = workArea;
            this.save = save;
            foreach (ProgramActionRule rule in existing)
            {
                rules[rule.Program.Path] = rule;
                programs[rule.Program.Path] = rule.Program;
            }

            SuspendLayout();
            Text = "Rover 程序触发动作";
            Icon = icon;
            Font = dialogFont;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;
            Location = workArea.Location;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(720, 446);
            MinimumSize = new Size(560, 370);

            appList.Columns.Add("程序");
            appList.Columns.Add("已绑定", -1, HorizontalAlignment.Center);
            appList.Resize += delegate { SizeColumns(); };
            appList.SelectedIndexChanged += delegate { if (!populating) RefreshActions(); };
            actions.Items.AddRange(RoverAction.Bindable);
            actions.ItemCheck += ChangeActions;
            search.TextChanged += delegate { RefreshPrograms(selected == null ? null : selected.Path); };
            scan.Click += delegate { StartScan(); };
            var add = new Button { Text = "添加程序…" };
            add.Click += delegate { ChoosePrograms(); };

            var ok = new Button { Text = "确定", Size = new Size(76, 27) };
            ok.Click += delegate
            {
                if (save(rules.Values.ToArray()))
                    DialogResult = DialogResult.OK;
                else
                    MessageBox.Show(this, "保存绑定失败。请确认配置文件可以写入后重试。", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var cancel = new Button { Text = "取消", Size = new Size(76, 27), DialogResult = DialogResult.Cancel };
            AcceptButton = ok;
            CancelButton = cancel;

            int width = ClientSize.Width, height = ClientSize.Height;
            const AnchorStyles topRow = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            const AnchorStyles allEdges = topRow | AnchorStyles.Bottom;
            var searchLabel = new Label { Text = "搜索程序", AutoSize = true, Location = new Point(12, 16) };
            search.SetBounds(76, 13, width - 276, 23);
            search.Anchor = topRow;
            scan.SetBounds(width - 193, 10, 84, 28);
            add.SetBounds(width - 104, 10, 92, 28);
            scan.Anchor = add.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            int listHeight = height - 96;
            appList.SetBounds(12, 48, 312, listHeight);
            appList.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            int detailWidth = width - 348;
            var detail = new Panel
            {
                Location = new Point(336, 48), Size = new Size(detailWidth, listHeight), Anchor = allEdges
            };
            var detailHeader = new Panel { Dock = DockStyle.Top, Size = new Size(detailWidth, 83) };
            var hint = new Label { Text = "程序打开时按列表顺序播放勾选的动作。", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            name.SetBounds(0, 0, detailWidth, 24);
            path.SetBounds(0, 27, detailWidth, 23);
            hint.SetBounds(0, 56, detailWidth, 24);
            name.Anchor = path.Anchor = hint.Anchor = topRow;
            detailHeader.Controls.AddRange(new Control[] { name, path, hint });
            actions.Dock = DockStyle.Fill;
            detail.Controls.Add(actions);
            detail.Controls.Add(detailHeader);

            status.SetBounds(12, height - 39, width - 185, 27);
            status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            ok.Location = new Point(width - 169, height - 39);
            cancel.Location = new Point(width - 88, height - 39);
            ok.Anchor = cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.AddRange(new Control[] { searchLabel, search, scan, add, appList, detail, status, ok, cancel });
            ResumeLayout(true);
            RefreshPrograms(null);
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
            StartScan();
        }

        private void StartScan()
        {
            if (scanning)
                return;
            scanning = true;
            scanFailed = false;
            scan.Enabled = false;
            UpdateStatus();
            var worker = new Thread(() =>
            {
                ProgramEntry[] found = null;
                try { found = WindowsPrograms.Scan(); }
                catch (Exception error) { Trace.TraceWarning("Rover program scan: {0}", error.GetType().Name); }
                try { BeginInvoke((Action)(() => CompleteScan(found))); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void CompleteScan(ProgramEntry[] found)
        {
            if (IsDisposed)
                return;
            if (found != null)
            {
                programs.Clear();
                foreach (ProgramEntry entry in found)
                    programs[entry.Path] = entry;
                foreach (ProgramEntry entry in manual.Values)
                    programs[entry.Path] = entry;
                foreach (ProgramActionRule rule in rules.Values)
                    if (!programs.ContainsKey(rule.Program.Path)) programs.Add(rule.Program.Path, rule.Program);
            }
            scanning = false;
            scanFailed = found == null;
            scan.Enabled = true;
            RefreshPrograms(selected == null ? null : selected.Path);
        }

        private void ChoosePrograms()
        {
            using (var picker = new OpenFileDialog
            {
                Title = "选择要绑定的程序", Filter = "程序文件 (*.exe)|*.exe",
                CheckFileExists = true, Multiselect = true, RestoreDirectory = true
            })
            {
                if (picker.ShowDialog(this) == DialogResult.OK)
                    AddPrograms(picker.FileNames);
            }
        }

        private void AddPrograms(IEnumerable<string> files)
        {
            string first = null;
            foreach (string file in files)
            {
                ProgramEntry entry = WindowsPrograms.FromFile(file);
                if (entry == null)
                    continue;
                ProgramEntry known;
                if (programs.TryGetValue(entry.Path, out known))
                    entry = known;
                manual[entry.Path] = entry;
                programs[entry.Path] = entry;
                if (first == null) first = entry.Path;
            }
            if (first != null)
            {
                search.Clear();
                RefreshPrograms(first);
            }
        }

        private void RefreshPrograms(string selectedPath)
        {
            string term = search.Text.Trim();
            populating = true;
            appList.BeginUpdate();
            try
            {
                appList.Items.Clear();
                ListViewItem match = null;
                foreach (ProgramEntry entry in programs.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
                {
                    if (entry.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) < 0
                        && entry.Path.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var item = new ListViewItem(entry.Name) { Tag = entry, ToolTipText = entry.Path };
                    item.SubItems.Add(BoundCount(entry.Path));
                    appList.Items.Add(item);
                    if (String.Equals(entry.Path, selectedPath, StringComparison.OrdinalIgnoreCase))
                        match = item;
                }
                if (match == null && appList.Items.Count > 0)
                    match = appList.Items[0];
                if (match != null)
                {
                    match.Selected = true;
                    match.Focused = true;
                    match.EnsureVisible();
                }
            }
            finally
            {
                populating = false;
                appList.EndUpdate();
            }
            RefreshActions();
            UpdateStatus();
        }

        private void RefreshActions()
        {
            selected = appList.SelectedItems.Count == 0 ? null : (ProgramEntry)appList.SelectedItems[0].Tag;
            actions.Enabled = selected != null;
            name.Text = selected == null ? "请选择要绑定的程序" : selected.Name;
            path.Text = selected == null ? "" : selected.Path;
            ProgramActionRule rule = null;
            if (selected != null) rules.TryGetValue(selected.Path, out rule);
            updatingActions = true;
            try
            {
                for (int i = 0; i < actions.Items.Count; i++)
                    actions.SetItemChecked(i, rule != null && Array.IndexOf(rule.Actions, RoverAction.Bindable[i].Key) >= 0);
            }
            finally { updatingActions = false; }
        }

        private void ChangeActions(object sender, ItemCheckEventArgs e)
        {
            if (updatingActions || selected == null)
                return;
            var keys = new List<string>();
            for (int i = 0; i < actions.Items.Count; i++)
                if (i == e.Index ? e.NewValue == CheckState.Checked : actions.GetItemChecked(i))
                    keys.Add(RoverAction.Bindable[i].Key);

            if (keys.Count == 0) rules.Remove(selected.Path);
            else rules[selected.Path] = new ProgramActionRule(selected, keys);
            appList.SelectedItems[0].SubItems[1].Text = BoundCount(selected.Path);
            UpdateStatus();
        }

        private string BoundCount(string programPath)
        {
            ProgramActionRule rule;
            return rules.TryGetValue(programPath, out rule) ? rule.Actions.Length.ToString(CultureInfo.CurrentCulture) : "—";
        }

        private void UpdateStatus()
        {
            status.Text = scanning ? "正在扫描程序…" : scanFailed ? "扫描失败，可以重试或手动添加。"
                : String.Format("{0} 个程序 · {1} 个已绑定", appList.Items.Count, rules.Count);
        }

        private void SizeColumns()
        {
            int count = TextRenderer.MeasureText("已绑定", appList.Font).Width + 18;
            appList.Columns[1].Width = count;
            appList.Columns[0].Width = Math.Max(count, appList.ClientSize.Width - count - SystemInformation.VerticalScrollBarWidth - 4);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) dialogFont.Dispose();
        }
    }
}
