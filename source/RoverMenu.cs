using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class RoverMenu : ContextMenuStrip
    {
        private static readonly int[] ZoomAmounts = { 100, 135, 180 };
        private static readonly string[] ZoomLabels = { "经典 100%", "标准 135%", "放大 180%" };
        private readonly ToolStripMenuItem sleep;
        private readonly ToolStripMenuItem rest;
        private readonly ToolStripMenuItem visibility;
        private readonly ToolStripMenuItem[] sizes;
        private readonly ToolStripMenuItem onTop;
        private readonly ToolStripMenuItem autoPlay;
        private readonly ToolStripMenuItem classicIdle;
        private readonly ToolStripMenuItem autoNap;
        private readonly ToolStripMenuItem roam;
        private readonly ToolStripMenuItem bubbles;
        private readonly ToolStripMenuItem tracking;
        private readonly ToolStripMenuItem pixelMode;
        private readonly ToolStripMenuItem heading;
        private readonly ToolStripDropDown[] submenus;
        private Font menuFont;
        private Font titleFont;
        private int menuDpi;

        public RoverMenu(PetWindow pet)
        {
            Renderer = new RoverMenuRenderer();
            heading = new ToolStripMenuItem("Rover 桌宠") { Name = "Heading", Enabled = false };
            var actions = new ToolStripMenuItem("表演动作");
            actions.DropDownItems.AddRange(new ToolStripItem[]
            {
                Item("摇尾巴", () => pet.Act("Wag", null)),
                Item("东张西望", () => pet.Act("Look", null)),
                Item("回头看看", () => pet.Act("LookBehind", null)),
                Item("贴地嗅闻", () => pet.Act("Sniff", null)),
                Item("站着嗅闻", () => pet.Act("HighSniff", null)),
                Item("挠挠耳朵", () => pet.Act("Scratch", null)),
                Item("翻翻书", () => pet.Act("Read", null)),
                Item("吃根骨头", () => pet.Act("Treat", null)),
                new ToolStripSeparator(),
                Item("汪一声", () => pet.Act("Bark", null)),
                Item("舔一下", () => pet.Act("Lick", null)),
                Item("亮出爪印", () => pet.Act("PawPrints", null)),
                Item("走几步", pet.TakeWalk)
            });

            sleep = Item("打个盹", pet.ToggleSleep);
            rest = Item("趴一会儿", pet.ToggleRest);
            var appearance = new ToolStripMenuItem("外观与行为");
            var size = new ToolStripMenuItem("桌宠大小");
            sizes = new ToolStripMenuItem[ZoomAmounts.Length];
            for (int i = 0; i < sizes.Length; i++)
            {
                int amount = ZoomAmounts[i];
                int scale = i + 1;
                sizes[i] = Item(ZoomLabels[i], () =>
                {
                    if (pet.Options.RetroPixels) pet.ChangeRetroScale(scale);
                    else pet.ChangeZoom(amount);
                });
            }
            size.DropDownItems.AddRange(sizes);
            onTop = Item("始终置顶", pet.ToggleOnTop);
            autoPlay = Item("自动待机动作", pet.ToggleAutoPlay);
            classicIdle = Item("经典待机表演", pet.ToggleClassicIdle);
            autoNap = Item("自动打盹", pet.ToggleAutoNap);
            roam = Item("自动在桌面散步", pet.ToggleRoam);
            bubbles = Item("显示互动气泡", pet.ToggleBubbles);
            tracking = Item("眼睛跟随鼠标", pet.ToggleTracking);
            pixelMode = Item("复古像素", pet.TogglePixelMode);
            pixelMode.ToolTipText = "勾选后按整数倍放大，取消勾选切换到平滑显示";
            appearance.DropDownItems.AddRange(new ToolStripItem[]
            {
                size, pixelMode, new ToolStripSeparator(), onTop, tracking, autoPlay, classicIdle, autoNap, roam, bubbles
            });
            visibility = Item("隐藏到托盘", pet.ToggleVisible);

            Items.AddRange(new ToolStripItem[]
            {
                heading, Item("打个招呼", () => pet.Act("Paw", "嗨，见到你真好！")), actions, rest, sleep,
                new ToolStripSeparator(), appearance, visibility, new ToolStripSeparator(), Item("退出 Rover", pet.Close)
            });
            Opening += delegate
            {
                ApplyDpi(Native.MonitorDpi(Cursor.Position));
                var options = pet.Options;
                sleep.Text = pet.IsNapping ? "叫醒 Rover" : "打个盹";
                rest.Text = pet.IsResting ? "坐起来" : "趴一会儿";
                visibility.Text = pet.Visible && !pet.IsLeaving ? "隐藏到托盘" : "显示 Rover";
                onTop.Checked = options.StayOnTop;
                autoPlay.Checked = options.AutoPlay;
                classicIdle.Checked = options.ClassicIdle;
                classicIdle.Enabled = options.AutoPlay;
                autoNap.Checked = options.AutoNap;
                roam.Checked = options.Roam;
                bubbles.Checked = options.Bubbles;
                tracking.Checked = options.TrackEyes;
                pixelMode.Checked = options.RetroPixels;
                UpdateSizes(pet);
            };
            submenus = new[] { actions.DropDown, appearance.DropDown, size.DropDown };
            foreach (ToolStripDropDown submenu in submenus)
                submenu.Renderer = Renderer;
            ApplyDpi(96);
            UpdateSizes(pet);
        }

        private void UpdateSizes(PetWindow pet)
        {
            var options = pet.Options;
            for (int i = 0; i < sizes.Length; i++)
            {
                int scale = i + 1;
                sizes[i].Text = options.RetroPixels ? scale + "×" : ZoomLabels[i];
                sizes[i].Checked = options.RetroPixels ? options.RetroScale == scale : options.Zoom == ZoomAmounts[i];
            }
        }

        internal void ApplyDpi(int dpi)
        {
            if (dpi == menuDpi)
                return;
            var font = new Font("Microsoft YaHei UI", 12f * dpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
            var bold = new Font(font, FontStyle.Bold);
            Font = font;
            heading.Font = bold;
            foreach (ToolStripDropDown submenu in submenus)
                submenu.Font = font;
            if (menuFont != null) menuFont.Dispose();
            if (titleFont != null) titleFont.Dispose();
            menuFont = font;
            titleFont = bold;
            menuDpi = dpi;
        }

        private static ToolStripMenuItem Item(string text, Action click)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += delegate { click(); };
            return item;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                if (titleFont != null) titleFont.Dispose();
                if (menuFont != null) menuFont.Dispose();
            }
        }
    }

    internal sealed class RoverMenuRenderer : ToolStripProfessionalRenderer
    {
        public RoverMenuRenderer() : base(new RoverMenuColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Name != "Heading")
            {
                base.OnRenderMenuItemBackground(e);
                return;
            }
            Rectangle area = new Rectangle(Point.Empty, e.Item.Size);
            using (var gloss = new LinearGradientBrush(area, Color.FromArgb(91, 153, 234), Color.FromArgb(29, 79, 167), 90f))
            {
                gloss.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(141, 186, 244), Color.FromArgb(62, 125, 219), Color.FromArgb(32, 82, 170), Color.FromArgb(56, 111, 202) },
                    Positions = new[] { 0f, .22f, .38f, 1f }
                };
                e.Graphics.FillRectangle(gloss, area);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Name == "Heading")
            {
                Rectangle shadow = e.TextRectangle;
                shadow.Offset(0, 1);
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, shadow, Color.FromArgb(32, 60, 111), e.TextFormat);
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, Color.White, e.TextFormat);
                return;
            }
            base.OnRenderItemText(e);
        }
    }

    internal sealed class RoverMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(255, 254, 248); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(236, 244, 255); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(219, 232, 248); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(206, 223, 245); } }
        public override Color MenuBorder { get { return Color.FromArgb(57, 91, 147); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(120, 170, 231); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(213, 234, 254); } }
        public override Color SeparatorDark { get { return Color.FromArgb(195, 208, 225); } }
        public override Color SeparatorLight { get { return Color.White; } }
        public override Color CheckBackground { get { return Color.FromArgb(196, 224, 180); } }
        public override Color CheckSelectedBackground { get { return Color.FromArgb(168, 211, 150); } }
    }
}
