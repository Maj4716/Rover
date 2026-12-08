using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class KeyboardSettingsDialog : Form
    {
        private readonly Font dialogFont = new Font("Microsoft YaHei UI", 9f);
        private readonly Dictionary<KeyboardFeatures, CheckBox> flags = new Dictionary<KeyboardFeatures, CheckBox>();
        private readonly Dictionary<KeyboardLimit, NumericUpDown> limits = new Dictionary<KeyboardLimit, NumericUpDown>();
        private readonly TabControl tabs = new TabControl { Location = new Point(12, 44), Size = new Size(434, 334) };
        private readonly Rectangle workArea;
        public KeyboardSettings Settings { get; private set; }

        public KeyboardSettingsDialog(KeyboardSettings options, Icon icon, Rectangle workArea)
        {
            Settings = options.Copy();
            this.workArea = workArea;
            SuspendLayout();
            Text = "Rover 键盘联动";
            Icon = icon;
            Font = dialogFont;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;
            Location = workArea.Location;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(458, 428);

            AddCheck(this, KeyboardFeatures.Enabled, "启用键盘联动", 14, 12);
            var typing = new TabPage("打字");
            var shortcuts = new TabPage("零星按键");
            var game = new TabPage("游戏");
            tabs.TabPages.AddRange(new[] { typing, shortcuts, game });
            AddCheck(typing, KeyboardFeatures.Typing, "连续打字时敲键盘", 16, 10);
            AddLimit(typing, KeyboardSettings.TypingWindow, 44);
            AddLimit(typing, KeyboardSettings.TypingCount, 76);
            AddLimit(typing, KeyboardSettings.TypingIdle, 108);
            AddLabel(typing, "字母、数字、标点和空格计入。长按连发只算首次。", 16, 150);

            AddCheck(shortcuts, KeyboardFeatures.Enter, "回车拍键帽", 16, 10);
            AddCheck(shortcuts, KeyboardFeatures.Backspace, "退格拨键帽", 190, 10);
            AddCheck(shortcuts, KeyboardFeatures.Copy, "Ctrl+C 复制便签", 16, 37);
            AddCheck(shortcuts, KeyboardFeatures.Paste, "Ctrl+V 拍平便签", 190, 37);
            AddLimit(shortcuts, KeyboardSettings.QuietWindow, 77);
            AddLimit(shortcuts, KeyboardSettings.QuietCount, 109);
            AddLimit(shortcuts, KeyboardSettings.ShortcutGap, 141);
            AddLabel(shortcuts, "在零星输入时播放单次动作。", 16, 183);

            AddCheck(game, KeyboardFeatures.Game, "在指定游戏里使用手柄", 16, 7);
            var select = new Button { Text = "选择游戏程序…", Bounds = new Rectangle(16, 33, 112, 26) };
            Label selected = AddLabel(game, "", 139, 38);
            selected.Text = "已选 " + Settings.GamePrograms.Length + " 个程序";
            select.Click += delegate
            {
                using (var dialog = new GameProgramsDialog(Settings.GamePrograms, icon, workArea))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        Settings.GamePrograms = dialog.Selection;
                        selected.Text = "已选 " + Settings.GamePrograms.Length + " 个程序";
                    }
            };
            game.Controls.Add(select);
            AddCheck(game, KeyboardFeatures.Wasd, "WASD", 16, 66);
            AddCheck(game, KeyboardFeatures.Arrows, "方向键", 190, 66);
            AddCheck(game, KeyboardFeatures.GameHold, "长按触发", 16, 90);
            AddCheck(game, KeyboardFeatures.GameBurst, "连按触发", 190, 90);
            AddLimit(game, KeyboardSettings.GameHold, 117);
            AddLimit(game, KeyboardSettings.GameWindow, 149);
            AddLimit(game, KeyboardSettings.GameCount, 181);
            AddLimit(game, KeyboardSettings.GameDirections, 213);
            AddLimit(game, KeyboardSettings.GameIdle, 245);

            var ok = new Button { Text = "确定", Bounds = new Rectangle(285, 390, 76, 27) };
            var cancel = new Button { Text = "取消", Bounds = new Rectangle(370, 390, 76, 27), DialogResult = DialogResult.Cancel };
            ok.Click += delegate
            {
                if (flags[KeyboardFeatures.GameBurst].Checked &&
                    limits[KeyboardSettings.GameCount].Value < limits[KeyboardSettings.GameDirections].Value)
                {
                    tabs.SelectedTab = game;
                    MessageBox.Show(this, "连按次数至少要等于方向数。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Settings.Features = 0;
                foreach (var flag in flags)
                    if (flag.Value.Checked) Settings.Features |= flag.Key;
                foreach (var limit in limits)
                    Settings[limit.Key] = (int)limit.Value.Value;
                DialogResult = DialogResult.OK;
            };
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { tabs, ok, cancel });
            ResumeLayout(true);
        }

        private static Label AddLabel(Control parent, string text, int x, int y)
        {
            var label = new Label { Text = text, AutoSize = true, Location = new Point(x, y) };
            parent.Controls.Add(label);
            return label;
        }

        private void AddCheck(Control parent, KeyboardFeatures flag, string label, int x, int y)
        {
            var check = new CheckBox { Text = label, Checked = Settings.Has(flag), AutoSize = true, Location = new Point(x, y) };
            flags.Add(flag, check);
            parent.Controls.Add(check);
        }

        private void AddLimit(Control parent, KeyboardLimit limit, int y)
        {
            AddLabel(parent, limit.Label, 16, y + 3);
            var number = new NumericUpDown
            {
                AccessibleName = limit.Label, TextAlign = HorizontalAlignment.Right,
                Minimum = limit.Minimum, Maximum = limit.Maximum, Increment = limit.Step, Value = Settings[limit],
                Location = new Point(234, y), Width = 86
            };
            limits.Add(limit, number);
            parent.Controls.Add(number);
            AddLabel(parent, limit.Unit, 330, y + 3);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            int margin = tabs.Left;
            tabs.Size = new Size(ClientSize.Width - 2 * margin, ((Button)AcceptButton).Top - tabs.Top - margin / 2);
            Location = new Point(workArea.Left + Math.Max(0, (workArea.Width - Width) / 2),
                workArea.Top + Math.Max(0, (workArea.Height - Height) / 2));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) dialogFont.Dispose();
        }
    }
}
