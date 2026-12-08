using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed partial class PetWindow : Form
    {
        public const string WindowTitle = "Rover 桌宠";
        private const float LegacyGroundY = 89f;
        private readonly Artwork art;
        private readonly Timer timer;
        private readonly NotifyIcon tray;
        private readonly RoverMenu menu;
        public readonly Preferences Options;

        private LayeredCanvas canvas;
        private LayeredCanvas decorationCanvas;
        private DecorationWindow decoration;
        private Font bubbleFont;
        private Rectangle sprite;
        private int dpi;
        private int bubbleMargin;
        private int groundOffset;
        private bool rebuilding;
        private bool movingLayers;
        private bool docked;
        private bool presentFailed;
        private int previousFrame = -1;
        private bool presentedLiveEyes;
        private string previousBubble;
        private int previousDreamStep = -1;
        private PointF previousGaze;
        private bool previousFacingRight;

        private bool held;
        private bool dragging;
        private Point pressAt;
        private Point dragOrigin;
        private long pressedAt;
        internal bool IsSettingsOpen { get; private set; }

        public PetWindow(Artwork art, Preferences options)
        {
            this.art = art;
            Options = options;
            keyboard = new KeyboardActivity(options.Keyboard);
            gaze = glance = art.NeutralGaze;
            Text = WindowTitle;
            Icon = art.Icon;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = options.StayOnTop;

            Screen screen = StartupScreen();
            Rectangle work = screen.WorkingArea;
            int initialDpi = ScreenDpi(screen);
            options.MigrateRetroScale(initialDpi);
            RebuildSurface(initialDpi);
            var initial = options.Position ?? new Point(work.Right - sprite.Right - Px(17), work.Bottom - groundOffset);
            if (options.Placement != null)
                initial = options.Placement.Restore(work) - new Size(sprite.Left + sprite.Width / 2, groundOffset);
            else if (options.Position.HasValue)
                initial.Y += GroundOffsetAt(sprite.Size, initialDpi, LegacyGroundY) - groundOffset;
            Location = OnWorkArea(initial, work, options.Placement == null);
            docked = Top + groundOffset == work.Bottom;
            Begin("Idle", clock.ElapsedMilliseconds);

            menu = new RoverMenu(this);
            tray = new NotifyIcon { Icon = art.Icon, Text = "Rover", ContextMenuStrip = menu, Visible = true };
            tray.MouseDoubleClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowPet(); };
            timer = new Timer { Interval = 50 };
            timer.Tick += delegate { Tick(); };
            programTimer.Tick += delegate { PollProgramActions(); };
            if (options.Placement == null && options.Position.HasValue)
                SavePosition();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var settings = base.CreateParams;
                settings.ExStyle |= Native.PetWindowStyle;
                return settings;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            int actualDpi = Native.WindowDpi(Handle, dpi);
            if (actualDpi != dpi)
                ApplyDpi(actualDpi, Bounds);
            long now = clock.ElapsedMilliseconds;
            if (!exitRequested)
            {
                Touch(now);
                ScheduleAutomaticAction(now);
                BeginArrival(now);
                if (Options.Placement == null && !Options.Position.HasValue)
                    Say("嘿，我是 Rover！", now, 2650);
            }
            RenderFrame(now);
            timer.Start();
            ResetProgramWatcher();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        private int Px(float pixels)
        {
            return Scale(pixels, dpi);
        }

        private static int Scale(float pixels, int dpi)
        {
            return (int)Math.Round(pixels * dpi / 96f);
        }

        private static int ScreenDpi(Screen screen)
        {
            Rectangle bounds = screen.Bounds;
            return Math.Max(96, Native.MonitorDpi(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)));
        }

        private Screen StartupScreen()
        {
            Screen[] screens = Screen.AllScreens;
            int primary = Math.Max(0, Array.FindIndex(screens, screen => screen.Primary));
            if (Options.Placement != null)
            {
                string[] ids = Array.ConvertAll(screens, screen => Native.MonitorId(screen.DeviceName));
                return screens[SavedPlacement.FindDisplay(Options.Placement.Display, ids, primary)];
            }
            if (!Options.Position.HasValue || screens.Length == 1)
                return screens[primary];

            Point oldOrigin = Options.Position.Value;
            int nearest = Array.IndexOf(screens, Screen.FromPoint(oldOrigin));
            Point[] offsets = Array.ConvertAll(screens, screen =>
            {
                int screenDpi = ScreenDpi(screen);
                Size size = SpriteSizeAt(screenDpi);
                return new Point(Math.Max(size.Width, Scale(150, screenDpi)) / 2, GroundOffsetAt(size, screenDpi, LegacyGroundY));
            });
            Rectangle[] bounds = Array.ConvertAll(screens, screen => screen.Bounds);
            return screens[SavedPlacement.FindLegacyDisplay(oldOrigin, bounds, offsets, nearest < 0 ? primary : nearest)];
        }

        private Size SpriteSizeAt(int screenDpi)
        {
            double zoom = Options.RetroPixels ? Options.RetroScaleAt(screenDpi) : Options.Zoom * screenDpi / 9600.0;
            return new Size((int)Math.Round(art.SpriteSize.Width * zoom), (int)Math.Round(art.SpriteSize.Height * zoom));
        }

        private int GroundOffsetAt(Size size, int screenDpi, float groundY)
        {
            return Scale(58, screenDpi) + (int)Math.Ceiling(groundY * size.Height / art.SpriteSize.Height);
        }

        private void RebuildSurface(int monitorDpi)
        {
            int newDpi = Math.Max(96, monitorDpi);
            int margin = Scale(58, newDpi);
            Size size = SpriteSizeAt(newDpi);
            int width = Math.Max(size.Width, Scale(150, newDpi));
            var next = new LayeredCanvas(new Size(width, size.Height + margin));
            LayeredCanvas nextDecoration = null;
            Font font;
            try
            {
                nextDecoration = new LayeredCanvas(next.Size);
                font = new Font("Microsoft YaHei UI", 12f * newDpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            catch
            {
                next.Dispose();
                if (nextDecoration != null) nextDecoration.Dispose();
                throw;
            }
            if (canvas != null) canvas.Dispose();
            if (decorationCanvas != null) decorationCanvas.Dispose();
            if (bubbleFont != null) bubbleFont.Dispose();
            canvas = next;
            decorationCanvas = nextDecoration;
            bubbleFont = font;
            dpi = newDpi;
            bubbleMargin = margin;
            sprite = new Rectangle((width - size.Width) / 2, margin, size.Width, size.Height);
            groundOffset = GroundOffsetAt(size, newDpi, art.GroundY);
            Size = next.Size;
            InvalidatePresentation();
        }

        private Rectangle CurrentWorkArea
        {
            get
            {
                Rectangle bounds = sprite;
                bounds.Offset(Location);
                return Screen.FromRectangle(bounds).WorkingArea;
            }
        }

        private int ClampLeft(int x, Rectangle work)
        {
            int left = work.Left - sprite.Left;
            int right = Math.Max(left, work.Right - sprite.Right);
            return Math.Min(Math.Max(x, left), right);
        }

        private Point OnWorkArea(Point target, Rectangle work, bool snap)
        {
            int ground = Math.Max(work.Top, work.Bottom - groundOffset);
            int x = ClampLeft(target.X, work);
            int y = Math.Min(Math.Max(target.Y, work.Top), ground);
            if (snap && ground - y <= Px(20))
                y = ground;
            return new Point(x, y);
        }

        private void ApplyDpi(int newDpi, Rectangle suggested)
        {
            if (newDpi <= 0 || newDpi == dpi || rebuilding || canvas == null)
                return;
            rebuilding = true;
            try
            {
                Point pointer = Cursor.Position;
                Point center = new Point(suggested.Left + suggested.Width / 2, suggested.Top + suggested.Height / 2);
                Rectangle work = Screen.FromPoint(held ? pointer : center).WorkingArea;
                RebuildSurface(newDpi);
                var point = new Point(suggested.Left, docked && !held ? work.Bottom - groundOffset : suggested.Top);
                Location = held ? point : OnWorkArea(point, work, false);
                ReanchorWalkPath();
                if (held)
                    dragOrigin = Location - new Size(pointer.X - pressAt.X, pointer.Y - pressAt.Y);
                docked = !held && Top + groundOffset == work.Bottom;
            }
            finally { rebuilding = false; }
        }

        internal void InvalidatePresentation()
        {
            previousFrame = -1;
        }

        private void PresentFrame(int frame, Rectangle target, byte opacity, string line, int dreams, PointF eyes)
        {
            if (!IsHandleCreated || rebuilding || canvas == null)
                return;
            if (frame == previousFrame && line == previousBubble && dreams == previousDreamStep
                && eyes == previousGaze && facingRight == previousFacingRight)
                return;

            Graphics graphics = canvas.Graphics;
            graphics.Clear(Color.Transparent);
            if (opacity > 0)
            {
                int block = Options.RetroPixels ? sprite.Width / art.SpriteSize.Width : 1;
                if (Options.RetroPixels && target.Size != sprite.Size)
                    art.DrawReduced(graphics, frame, target, facingRight, eyes, block);
                else
                    art.Draw(graphics, frame, target, facingRight, eyes);
            }
            // The solid pixels form the native hit region. The owned layer paints
            // translucent edges, shadows and captions with permanent click-through.
            canvas.MoveNonInputPixels(decorationCanvas, opacity >= 96);
            if (opacity > 0 && dreams >= 0)
                DrawSleepLetters(decorationCanvas.Graphics, target, dreams);
            if (opacity > 0 && line != null)
                DrawBubble(decorationCanvas.Graphics, line);
            if (decoration == null)
            {
                decoration = new DecorationWindow(Handle);
                decoration.SetStayOnTop(TopMost);
            }
            if (!canvas.TryPresent(Handle, Location, opacity) || !decorationCanvas.TryPresent(decoration.Handle, Location, opacity))
            {
                if (!presentFailed)
                    Trace.TraceWarning("Rover: layered window presentation failed, Win32 error {0}.", Marshal.GetLastWin32Error());
                presentFailed = true;
                InvalidatePresentation();
                return;
            }
            presentFailed = false;
            decoration.SetVisible(Visible);
            previousFrame = frame;
            presentedLiveEyes = art.HasLiveEyes(frame);
            previousBubble = line;
            previousDreamStep = dreams;
            previousGaze = eyes;
            previousFacingRight = facingRight;
        }

        private void DrawSleepLetters(Graphics graphics, Rectangle target, int step)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = target.Height / (float)art.SpriteSize.Height;
            for (int index = 0; index < 3; index++)
            {
                float age = ((step + index * 10) % 30) / 30f;
                float fade = Math.Min(1, Math.Min(age * 7, (1 - age) * 4.5f));
                float drift = .23f - .14f * age;
                float x = target.Left + target.Width * (facingRight ? 1 - drift : drift);
                float y = target.Top + target.Height * (.70f - .27f * age);
                float size = (4.5f + 4 * age) * scale;
                // Mirror the position only. The strokes still run left to right.
                var strokes = new[] { new PointF(x, y), new PointF(x + size, y), new PointF(x, y + size), new PointF(x + size, y + size) };
                using (var edge = new Pen(Color.FromArgb((int)(205 * fade), 26, 57, 105), Math.Max(2, 2.25f * scale)))
                using (var ink = new Pen(Color.FromArgb((int)(242 * fade), 192, 226, 255), Math.Max(1, 1.15f * scale)))
                {
                    graphics.DrawLines(edge, strokes);
                    graphics.DrawLines(ink, strokes);
                }
            }
        }

        private void DrawBubble(Graphics graphics, string line)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var path = new GraphicsPath())
            using (var alignment = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                var bounds = BubbleBounds(graphics, line, alignment);
                float bottom = bounds.Bottom;
                float tip = Math.Min(bounds.Right - Px(16), Math.Max(BubbleAnchor, bounds.Left + Px(16)));
                float corner = Px(10);
                path.AddArc(bounds.Left, bounds.Top, corner, corner, 180, 90);
                path.AddArc(bounds.Right - corner, bounds.Top, corner, corner, 270, 90);
                path.AddArc(bounds.Right - corner, bottom - corner, corner, corner, 0, 90);
                path.AddLine(tip + Px(6), bottom, tip - Px(1), bottom + Px(8));
                path.AddLine(tip - Px(1), bottom + Px(8), tip - Px(5), bottom);
                path.AddArc(bounds.Left, bottom - corner, corner, corner, 90, 90);
                path.CloseFigure();
                using (var shadow = new SolidBrush(Color.FromArgb(66, 64, 40, 15)))
                {
                    graphics.TranslateTransform(Px(1), Px(2));
                    graphics.FillPath(shadow, path);
                    graphics.ResetTransform();
                }
                using (var fill = new LinearGradientBrush(bounds, Color.FromArgb(255, 255, 246), Color.FromArgb(255, 240, 190), 90f))
                using (var edge = new Pen(Color.FromArgb(134, 102, 52), Math.Max(1, dpi / 96f)))
                using (var ink = new SolidBrush(Color.FromArgb(54, 44, 28)))
                {
                    graphics.FillPath(fill, path);
                    graphics.DrawPath(edge, path);
                    bounds.Inflate(-Px(6), -Px(3));
                    graphics.DrawString(line, bubbleFont, ink, bounds, alignment);
                }
            }
        }

        private float BubbleAnchor { get { return sprite.Left + sprite.Width * (facingRight ? .60f : .40f); } }

        private RectangleF BubbleBounds(Graphics graphics, string line, StringFormat format)
        {
            int padding = Px(16);
            Rectangle work = CurrentWorkArea;
            int viewportLeft = Math.Max(0, work.Left - Left);
            int viewportRight = Math.Min(Width, work.Right - Left);
            int limit = Math.Max(Px(22), viewportRight - viewportLeft - Px(10) - padding);
            SizeF text = graphics.MeasureString(line, bubbleFont, limit, format);
            float width = Math.Max(Px(36), (float)Math.Ceiling(text.Width) + padding);
            float height = Math.Max(Px(24), (float)Math.Ceiling(text.Height) + Px(9));
            float left = Math.Max(viewportLeft + Px(4), Math.Min(viewportRight - width - Px(4), BubbleAnchor - width / 2));
            return new RectangleF(left, Math.Max(Px(2), bubbleMargin - Px(12) - height), width, height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (exitRequested || e.Button != MouseButtons.Left)
                return;
            BeginPress(Cursor.Position);
            Capture = true;
        }

        private void BeginPress(Point pointer)
        {
            held = true;
            dragging = false;
            pressedAt = clock.ElapsedMilliseconds;
            pressAt = pointer;
            dragOrigin = Location;
            if (IsLeaving)
            {
                ReturnFromDeparture(pressedAt);
                RenderFrame(pressedAt);
            }
            UpdateTimerInterval();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (held)
                MovePress(Cursor.Position);
        }

        private void MovePress(Point pointer)
        {
            var offset = new Size(pointer.X - pressAt.X, pointer.Y - pressAt.Y);
            Size threshold = SystemInformation.DragSize;
            if (!dragging && Math.Abs(offset.Width) < threshold.Width / 2 && Math.Abs(offset.Height) < threshold.Height / 2)
                return;
            dragging = true;
            docked = false;
            clickDeadline = 0;
            MovePet(dragOrigin + offset);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (exitRequested)
                return;
            if (e.Button == MouseButtons.Right && !held)
            {
                clickDeadline = 0;
                menu.Show(this, e.Location);
                return;
            }
            if (e.Button == MouseButtons.Left && held)
                EndPress(Cursor.Position, clock.ElapsedMilliseconds);
        }

        private void EndPress(Point pointer, long now)
        {
            MovePress(pointer);
            held = false;
            Capture = false;
            if (IsWalking)
                began += Math.Max(0, now - pressedAt);
            UpdateTimerInterval();
            Touch(now);
            if (dragging)
            {
                dragging = false;
                Rectangle work = Screen.FromPoint(pointer).WorkingArea;
                MovePet(OnWorkArea(Location, work, true));
                docked = Top + groundOffset == work.Bottom;
                if (motion == "Stand")
                    ContinueAtSameFrame("SitDown", now);
                else if (motion == "Walk")
                {
                    strollDragged = true;
                    FinishWalkCycle(now);
                }
                SavePosition();
                return;
            }
            RegisterClick(pointer, now);
        }

        public void ChangeZoom(int amount)
        {
            if (Options.Zoom == amount)
                return;
            Options.Zoom = amount;
            ResizePresentation();
        }

        public void ChangeRetroScale(int amount)
        {
            if (amount < 1 || amount > Preferences.MaxRetroScale || Options.RetroScale == amount)
                return;
            Options.RetroScale = amount;
            ResizePresentation();
        }

        public void TogglePixelMode()
        {
            bool retro = !Options.RetroPixels;
            art.SetPixelMode(retro);
            Options.RetroPixels = retro;
            ResizePresentation();
        }

        private void ResizePresentation()
        {
            Rectangle before = Bounds;
            Rectangle work = CurrentWorkArea;
            int foot = before.Top + groundOffset;
            RebuildSurface(dpi);
            var anchor = new Point(before.Left + (before.Width - Width) / 2, (docked ? work.Bottom : foot) - groundOffset);
            MovePet(OnWorkArea(anchor, work, false));
            ReanchorWalkPath();
            if (held)
                dragOrigin.Offset(Left - before.Left, Top - before.Top);
            if (Visible) RenderFrame(clock.ElapsedMilliseconds);
            SavePosition();
        }

        private void ReanchorWalkPath()
        {
            if (motion == "Walk")
                strollOrigin = Left - WalkOffset(clock.ElapsedMilliseconds);
        }

        public void ToggleOnTop()
        {
            Options.StayOnTop = !Options.StayOnTop;
            TopMost = Options.StayOnTop;
            if (decoration != null) decoration.SetStayOnTop(TopMost);
            Options.Save();
        }

        public void ToggleAutoPlay()
        {
            ApplyAutomaticSettings(!Options.AutoPlay, Options.Roam, Options.AutomaticActionMinutes, Options.IdleNapMinutes);
        }

        public void ToggleRoam()
        {
            ApplyAutomaticSettings(Options.AutoPlay, !Options.Roam, Options.AutomaticActionMinutes, Options.IdleNapMinutes);
        }

        internal void ShowSettings()
        {
            if (IsDisposed || IsExiting || IsSettingsOpen)
                return;
            IsSettingsOpen = true;
            RefreshKeyboardRegistration();
            try
            {
                menu.Close();
                using (var dialog = new RoverSettingsDialog(Options, art.Icon, Screen.FromPoint(Cursor.Position).WorkingArea))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        Options.Keyboard = dialog.Keyboard;
                        keyboard.Configure(Options.Keyboard);
                        if (!ApplyAutomaticSettings(dialog.AutoPlay, dialog.Roam, dialog.AutomaticActionMinutes, dialog.IdleNapMinutes))
                            MessageBox.Show(this, "本次运行已应用设置。配置文件保存失败。", "Rover 设置",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            finally
            {
                IsSettingsOpen = false;
                RefreshKeyboardRegistration();
            }
        }

        private bool ApplyAutomaticSettings(bool autoPlay, bool roam, int actionMinutes, int napMinutes)
        {
            bool restartIdle = Options.AutoPlay != autoPlay || Options.IdleNapMinutes != napMinutes;
            bool restartActions = Options.AutoPlay != autoPlay || Options.Roam != roam
                || Options.AutomaticActionMinutes != actionMinutes;

            Options.AutoPlay = autoPlay;
            Options.Roam = roam;
            Options.AutomaticActionMinutes = actionMinutes;
            Options.IdleNapMinutes = napMinutes;
            long now = clock.ElapsedMilliseconds;
            if (restartIdle) Touch(now);
            if (restartActions) ScheduleAutomaticAction(now);
            return Options.Save();
        }

        public void ToggleBubbles()
        {
            Options.Bubbles = !Options.Bubbles;
            Options.Save();
            if (Visible) RenderFrame(clock.ElapsedMilliseconds);
        }

        public void ToggleTracking()
        {
            Options.TrackEyes = !Options.TrackEyes;
            Options.Save();
        }

        private void SavePosition()
        {
            Options.Position = Location;
            var feet = new Point(Left + sprite.Left + sprite.Width / 2, Top + groundOffset);
            Screen screen = Screen.FromPoint(new Point(feet.X, feet.Y - 1));
            Options.Placement = SavedPlacement.Capture(Native.MonitorId(screen.DeviceName), screen.WorkingArea, feet, docked);
            Options.Save();
        }

        private void MovePet(Point location)
        {
            if (location == Location)
                return;
            if (decoration != null && !movingLayers && !rebuilding)
            {
                movingLayers = true;
                try
                {
                    if (decoration.MoveWithOwner(Handle, location))
                    {
                        // A DPI transition can re-anchor the owner while Windows delivers move messages.
                        if (Location != location) decoration.Move(Location);
                        return;
                    }
                }
                finally { movingLayers = false; }
            }
            if (Location != location) Location = location;
            else if (decoration != null) decoration.Move(location);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (decoration != null && !movingLayers) decoration.Move(Location);
            if (previousBubble != null) InvalidatePresentation();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            RefreshKeyboardRegistration();
            if (decoration != null)
                decoration.SetVisible(Visible && previousFrame >= 0 && !presentFailed);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RefreshKeyboardRegistration();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            StopKeyboardInput();
            if (decoration != null)
            {
                decoration.Dispose();
                decoration = null;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == RawKeyboard.InputMessage)
                ReadKeyboardInput(message.LParam);
            else if (message.Msg == RawKeyboard.DeviceMessage && keyboard != null)
            {
                keyboard.Reset();
                keyboardForeground = IntPtr.Zero;
            }
            if (message.Msg == Native.ShowPetMessage)
            {
                ShowPet();
                return;
            }
            if (message.Msg == Native.DpiChanged && message.LParam != IntPtr.Zero && canvas != null)
            {
                var suggested = (Native.WindowRect)Marshal.PtrToStructure(message.LParam, typeof(Native.WindowRect));
                int monitorDpi = (int)(message.WParam.ToInt64() & 65535);
                ApplyDpi(monitorDpi, Rectangle.FromLTRB(suggested.Left, suggested.Top, suggested.Right, suggested.Bottom));
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
            if (canvas != null && (message.Msg == Native.DisplayChange || (message.Msg == Native.SettingChange && message.WParam.ToInt64() == 47)))
            {
                Rectangle work = CurrentWorkArea;
                MovePet(OnWorkArea(new Point(Left, docked ? work.Bottom - groundOffset : Top), work, false));
                InvalidatePresentation();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel)
                return;
            if (e.CloseReason == CloseReason.UserClosing && Visible)
            {
                e.Cancel = true;
                if (!exitRequested)
                    BeginExit(clock.ElapsedMilliseconds);
                return;
            }
            timer.Stop();
            programTimer.Stop();
            StopKeyboardInput();
            SavePosition();
            tray.Visible = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopKeyboardInput();
                if (timer != null) timer.Dispose();
                programTimer.Dispose();
                if (tray != null) tray.Dispose();
                if (menu != null) menu.Dispose();
                if (canvas != null)
                {
                    canvas.Dispose();
                    canvas = null;
                }
                if (decorationCanvas != null)
                {
                    decorationCanvas.Dispose();
                    decorationCanvas = null;
                }
                if (bubbleFont != null) bubbleFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
