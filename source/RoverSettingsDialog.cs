using System;
using System.Drawing;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class RoverSettingsDialog : Form
    {
        private readonly Font dialogFont;
        private readonly Rectangle workArea;
        private readonly CheckBox autoPlay;
        private readonly CheckBox roam;
        private readonly NumericUpDown actionInterval;
        private readonly NumericUpDown napAfter;

        public bool AutoPlay { get { return autoPlay.Checked; } }
        public bool Roam { get { return roam.Checked; } }
        public int AutomaticActionMinutes { get { return (int)actionInterval.Value; } }
        public int IdleNapMinutes { get { return (int)napAfter.Value; } }
        public KeyboardSettings Keyboard { get; private set; }

        public RoverSettingsDialog(Preferences options, Icon icon, Rectangle workArea)
        {
            this.workArea = workArea;
            Keyboard = options.Keyboard;
            dialogFont = new Font("Microsoft YaHei UI", 9f);
            SuspendLayout();
            Text = "Rover 设置";
            Icon = icon;
            Font = dialogFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = workArea.Location;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(372, 273);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 12, 16, 12),
                ColumnCount = 3,
                RowCount = 7
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int row = 0; row < 5; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            autoPlay = new CheckBox { Text = "自动待机动作", Checked = options.AutoPlay, AutoSize = true, TabIndex = 0 };
            roam = new CheckBox { Text = "自动在桌面散步", Checked = options.Roam, AutoSize = true, TabIndex = 1 };
            AddFullRow(layout, autoPlay, 0);
            AddFullRow(layout, roam, 1);
            actionInterval = AddMinutes(layout, 2, "随机动作间隔", 1, options.AutomaticActionMinutes);
            napAfter = AddMinutes(layout, 3, "空闲打盹等待", 0, options.IdleNapMinutes);
            var help = new Label
            {
                Text = "自动散步也使用此间隔，范围为 1–" + Preferences.MaxTimingMinutes + " 分钟。\n打盹等待设为 0 可关闭自动打盹。",
                AutoSize = true,
                Margin = new Padding(3, 7, 3, 0)
            };
            AddFullRow(layout, help, 4);

            var keyboard = new Button { Text = "键盘联动…", AutoSize = true, Anchor = AnchorStyles.Left, TabIndex = 4 };
            keyboard.Click += delegate
            {
                using (var dialog = new KeyboardSettingsDialog(Keyboard, icon, workArea))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        Keyboard = dialog.Settings;
            };
            AddFullRow(layout, keyboard, 5);

            var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Size = new Size(76, 27), TabIndex = 0 };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Size = new Size(76, 27), TabIndex = 1 };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty,
                TabIndex = 5
            };
            buttons.Controls.AddRange(new Control[] { cancel, ok });
            AddFullRow(layout, buttons, 6);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(layout);
            ResumeLayout(true);
        }

        private static void AddFullRow(TableLayoutPanel layout, Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 3);
        }

        private static NumericUpDown AddMinutes(TableLayoutPanel layout, int row, string caption, int minimum, int current)
        {
            var input = new NumericUpDown
            {
                AccessibleName = caption,
                Width = 86,
                Minimum = minimum,
                Maximum = Preferences.MaxTimingMinutes,
                Value = current,
                TextAlign = HorizontalAlignment.Right,
                TabIndex = row
            };
            layout.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            layout.Controls.Add(input, 1, row);
            layout.Controls.Add(new Label { Text = "分钟", AutoSize = true, Anchor = AnchorStyles.Left }, 2, row);
            return input;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Location = new Point(workArea.Left + Math.Max(0, (workArea.Width - Width) / 2),
                workArea.Top + Math.Max(0, (workArea.Height - Height) / 2));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                dialogFont.Dispose();
        }
    }
}
