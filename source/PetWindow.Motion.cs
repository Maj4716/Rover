using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed partial class PetWindow
    {
        private sealed class PendingAction
        {
            public readonly string Name;
            public readonly string Line;

            public PendingAction(string name, string line)
            {
                Name = name;
                Line = line;
            }
        }

        private static readonly string[] IdleActions = { "Look", "LookBehind", "Sniff", "HighSniff", "Read", "Scratch", "Wag", "PawPrints" };
        private static readonly string[] ClassicActions = { "Lick", "Bark", "Treat" };
        private static readonly string[] SmallActions = { "Wink", "EarFlick", "Tilt", "TailIdle" };
        private const int NapAfter = 4 * 60 * 1000;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Random random = new Random();
        private Clip clip;
        private string motion;
        private long began;
        private bool reversed;
        private int frameDelay;
        private bool facingRight;
        private PendingAction menuRequest;
        private PendingAction clickRequest;
        private string bubble;
        private long bubbleEnds;
        private long nextBlink;
        private long nextSmall;
        private long nextIdle;
        private long lastActive;
        private int lastIdleAction = -1;
        private int lastSmallAction = -1;

        private long clickDeadline;
        private Point firstClick;
        private int strollOrigin;
        private long strollEnd;
        private bool strollDragged;

        private Point lastPointer;
        private long trackingUntil;
        private long nextGlance;
        private long gazeSampleTime = -1;
        private PointF gaze = Artwork.NeutralGaze;
        private PointF glance = Artwork.NeutralGaze;

        public bool IsNapping { get { return motion == "Settle" || motion == "Drowse" || motion == "Sleep"; } }
        public bool IsResting { get { return motion == "LieDown" || motion == "Rest" || motion == "RestBlink"; } }
        public bool IsLeaving { get { return motion == "Depart" || motion == "LeaveDuringArrival"; } }
        private bool IsEntering { get { return motion == "Arrive" || motion == "TurnBack"; } }
        private bool IsWalking { get { return motion == "Stand" || motion == "Walk" || motion == "SitDown"; } }
        private bool IsWaking { get { return motion == "Wake" || motion == "WakeRest" || motion == "WakeDrowse"; } }
        private bool CanReturnToIdle
        {
            get
            {
                return !IsWalking && !IsWaking && !IsNapping && !IsResting
                    && motion != "Idle" && motion != "TapBlink" && motion != "ReturnToIdle"
                    && !IsLeaving && !IsEntering;
            }
        }

        private void Begin(string state, long now)
        {
            string source = state;
            switch (state)
            {
                case "Wake": source = "Settle"; break;
                case "WakeRest": source = "LieDown"; break;
                case "WakeDrowse": source = "Drowse"; break;
                case "SitDown": source = "Stand"; break;
                case "TurnBack": source = "Depart"; break;
                case "LeaveDuringArrival": source = "Arrive"; break;
                case "TapBlink": source = "Blink"; break;
            }
            reversed = source != state && state != "TapBlink";
            clip = art.GetClip(source);
            frameDelay = state == "TapBlink" ? 33 : state == "TurnBack" ? 55 : clip.FrameDelay;
            motion = state;
            began = now;
            InvalidatePresentation();
            UpdateTimerInterval();
        }

        private void ContinueAtSameFrame(string state, long now)
        {
            int frame = ShownFrame(now);
            Begin(state, now);
            began -= (reversed ? clip.Count - 1 - frame : frame) * frameDelay;
        }

        private void ScheduleIdle(long now)
        {
            nextBlink = now + random.Next(3700, 7701);
            nextSmall = now + random.Next(11000, 23001);
            nextIdle = now + random.Next(40000, 90001);
        }

        private void Touch(long now)
        {
            lastActive = now;
            ScheduleIdle(now);
        }

        private void Say(string message, long now, int duration)
        {
            bubble = message;
            bubbleEnds = now + duration;
        }

        private void Tick()
        {
            long now = clock.ElapsedMilliseconds;
            if (held)
            {
                Point pointer = Cursor.Position;
                int primary = SystemInformation.MouseButtonsSwapped ? 2 : 1;
                if (Native.GetAsyncKeyState(primary) < 0)
                    MovePress(pointer);
                else
                    EndPress(pointer, now);
            }
            if (!held && clickDeadline != 0 && now >= clickDeadline)
                CommitSingleClick();

            AdvanceMotion(now);
            if (Visible)
                RenderFrame(now);
        }

        private void UpdateTimerInterval()
        {
            int interval = held || motion == "Walk" || motion == "ReturnToIdle" || motion == "TurnBack" ? 25 : 50;
            if (timer != null && timer.Interval != interval)
                timer.Interval = interval;
        }

        private void AdvanceMotion(long now)
        {
            if (motion == "Idle" || motion == "Rest")
            {
                if (!held && !menu.Visible && clickDeadline == 0 && !RunQueued(now))
                    StartIdleAction(now);
                return;
            }
            if (motion == "Sleep" || (held && IsWalking))
                return;

            long elapsed = now - began;
            if (motion == "Walk")
            {
                if (!strollDragged)
                {
                    int x = strollOrigin + WalkOffset(now);
                    MovePet(new Point(ClampLeft(x, CurrentWorkArea), Top));
                }
                if (elapsed >= strollEnd)
                {
                    Begin("SitDown", now);
                    SavePosition();
                }
            }
            else if (elapsed >= clip.Count * frameDelay)
                FinishMotion(now);
        }

        private void FinishMotion(long now)
        {
            switch (motion)
            {
                case "Stand":
                    if (menuRequest != null || clickRequest != null)
                        ContinueAtSameFrame("SitDown", now);
                    else
                    {
                        strollOrigin = Left;
                        Begin("Walk", now);
                    }
                    break;
                case "Settle":
                case "Drowse":
                    Begin("Sleep", now);
                    break;
                case "LieDown":
                case "RestBlink":
                    Begin("Rest", now);
                    RunQueued(now);
                    break;
                case "WakeDrowse":
                    Begin("WakeRest", now);
                    break;
                case "Depart":
                case "LeaveDuringArrival":
                    if (held || clickDeadline != 0)
                    {
                        TurnBack(now);
                        break;
                    }
                    clickRequest = null;
                    menuRequest = null;
                    timer.Stop();
                    Hide();
                    Begin("Idle", now);
                    break;
                default:
                    Begin("Idle", now);
                    RunQueued(now);
                    break;
            }
        }

        private void StartIdleAction(long now)
        {
            if (Options.AutoNap && now - lastActive >= NapAfter)
            {
                StartAction("Settle", null, now);
                return;
            }
            if (now >= nextBlink)
            {
                nextBlink = now + random.Next(4150, 8551);
                Begin(motion == "Rest" ? "RestBlink" : "Blink", now);
                return;
            }
            if (motion == "Rest")
                return;
            if (now >= nextIdle)
            {
                nextIdle = now + random.Next(40000, 90001);
                if (Options.Roam && (!Options.AutoPlay || random.Next(3) == 0) && StartWalk(now))
                    return;
                if (Options.AutoPlay)
                {
                    int count = IdleActions.Length + (Options.ClassicIdle ? ClassicActions.Length : 0);
                    int index = NextIdleIndex(count, ref lastIdleAction);
                    Begin(index < IdleActions.Length ? IdleActions[index] : ClassicActions[index - IdleActions.Length], now);
                    return;
                }
            }
            if (Options.AutoPlay && now >= nextSmall)
            {
                nextSmall = now + random.Next(11000, 23001);
                Begin(SmallActions[NextIdleIndex(SmallActions.Length, ref lastSmallAction)], now);
            }
        }

        private int NextIdleIndex(int count, ref int previous)
        {
            bool exclude = previous >= 0 && previous < count;
            int index = random.Next(exclude ? count - 1 : count);
            if (exclude && index >= previous)
                index++;
            previous = index;
            return index;
        }

        private int ClipFrame(long now)
        {
            if (held && IsWalking)
                now = Math.Min(now, pressedAt);
            int sample = (int)(Math.Max(0, now - began) / frameDelay);
            int frame = motion == "Walk" ? sample % clip.Count : Math.Min(sample, clip.Count - 1);
            return reversed ? clip.Count - 1 - frame : frame;
        }

        private int ShownFrame(long now)
        {
            int shown = previousFrame - clip.First;
            return shown >= 0 && shown < clip.Count ? shown : ClipFrame(now);
        }

        private PointF UpdateGaze(long now, Rectangle target, int frame, Point pointer)
        {
            if (pointer != lastPointer)
            {
                lastPointer = pointer;
                trackingUntil = now + 2200;
            }
            Point local = new Point(pointer.X - Left, pointer.Y - Top);
            Rectangle nearby = target;
            nearby.Inflate(target.Width, target.Height);
            PointF desired = Artwork.NeutralGaze;
            if (Options.TrackEyes && (now < trackingUntil || nearby.Contains(local)))
                desired = art.GazeAt(frame, local, target, facingRight);
            else if (Options.AutoPlay)
            {
                if (now >= nextGlance)
                {
                    nextGlance = now + random.Next(1750, 3601);
                    glance = Artwork.GazeAt(random.NextDouble() * 1.5 - .75, random.NextDouble() * 1.10 - .82);
                }
                desired = glance;
            }
            long elapsed = gazeSampleTime < 0 ? 50 : Math.Max(0, now - gazeSampleTime);
            gazeSampleTime = Math.Max(gazeSampleTime, now);
            gaze = ApproachGaze(gaze, desired, elapsed);
            return new PointF((float)Math.Round(gaze.X * 64) / 64, (float)Math.Round(gaze.Y * 64) / 64);
        }

        internal static PointF ApproachGaze(PointF current, PointF desired, long elapsed)
        {
            float weight = (float)(1 - Math.Pow(.31, elapsed / 50.0));
            return new PointF(current.X + (desired.X - current.X) * weight,
                              current.Y + (desired.Y - current.Y) * weight);
        }

        private void RenderFrame(long now)
        {
            int frame = ClipFrame(now);
            Rectangle target = sprite;
            byte opacity = 255;
            string line = Options.Bubbles && now < bubbleEnds ? bubble : null;
            if (IsLeaving || IsEntering)
            {
                double progress = (double)frame / (clip.Count - 1);
                if (motion == "Arrive" || motion == "LeaveDuringArrival")
                    progress = 1 - progress;
                double travel = Smooth((progress - .23) / .77);
                double scale = 1 - .73 * travel;
                int block = Options.RetroPixels ? sprite.Width / art.SpriteSize.Width : 1;
                var size = new Size((int)Math.Round(sprite.Width * scale / block) * block,
                                    (int)Math.Round(sprite.Height * scale / block) * block);
                int x = sprite.Left + (sprite.Width - size.Width) / 2 + (int)Math.Round((facingRight ? 1 : -1) * sprite.Width * .27 * travel);
                int y = groundOffset - (int)Math.Round(sprite.Height * .39 * travel + art.GroundY * size.Height / art.SpriteSize.Height);
                target = new Rectangle(new Point(x, y), size);
                opacity = (byte)Math.Round(255 * (1 - Smooth((progress - .76) / .24)));
                if (IsLeaving)
                    line = null;
            }
            int atlasFrame = clip.First + frame;
            if (docked && !IsLeaving && !IsEntering)
                target.Offset(0, -Math.Max(0, art.VisibleBottom(atlasFrame, target) - groundOffset));
            int dreams = motion == "Sleep" ? (int)((now - began) / 100 % 30) : -1;
            PointF eyes = UpdateGaze(now, target, atlasFrame, Cursor.Position);
            PresentFrame(atlasFrame, target, opacity, line, dreams, art.HasLiveEyes(atlasFrame) ? eyes : PointF.Empty);
        }

        private static double Smooth(double amount)
        {
            double value = Math.Max(0, Math.Min(1, amount));
            return value * value * (3 - 2 * value);
        }

        private void RegisterClick(Point point, long now)
        {
            TurnBack(now);
            Size tolerance = SystemInformation.DoubleClickSize;
            bool second = clickDeadline != 0 && pressedAt <= clickDeadline
                && Math.Abs(point.X - firstClick.X) <= Math.Max(2, tolerance.Width / 2)
                && Math.Abs(point.Y - firstClick.Y) <= Math.Max(2, tolerance.Height / 2);
            if (second)
            {
                clickDeadline = 0;
                RequestAction("Wag", "汪！", true);
                return;
            }
            if (clickDeadline != 0)
                CommitSingleClick();
            firstClick = point;
            clickDeadline = now + SystemInformation.DoubleClickTime;
            if (motion == "Idle")
            {
                Begin("TapBlink", now);
                began -= 2 * frameDelay;
                RenderFrame(now);
            }
            else if (!IsNapping && !IsResting)
            {
                Say("嗯？", now, 800);
                if (CanReturnToIdle)
                    ReturnToIdle(now);
                else if (motion == "Walk")
                    FinishWalkCycle(now);
                else if (motion == "Stand")
                    ContinueAtSameFrame("SitDown", now);
                RenderFrame(now);
            }
        }

        private void CommitSingleClick()
        {
            clickDeadline = 0;
            if (IsNapping || IsResting)
            {
                WakeOnly(clock.ElapsedMilliseconds);
                return;
            }
            if (!IsWaking)
                RequestAction("Paw", "嗨，你好！", true);
        }

        public void TakeWalk()
        {
            Act("Stroll", null);
        }

        private bool StartWalk(long now)
        {
            Rectangle work = CurrentWorkArea;
            int leftRoom = Math.Max(0, Left - (work.Left - sprite.Left));
            int rightRoom = Math.Max(0, work.Right - sprite.Right - Left);
            double distance = WalkDistance;
            int leftCycles = (int)Math.Floor(leftRoom / distance);
            int rightCycles = (int)Math.Floor(rightRoom / distance);
            if (leftCycles == 0 && rightCycles == 0)
                return false;
            facingRight = leftCycles == 0 || (rightCycles > 0 && random.Next(2) == 1);
            int cycles = Math.Min(random.Next(2, 5), facingRight ? rightCycles : leftCycles);
            strollEnd = cycles * art.GetClip("Walk").Duration;
            strollDragged = false;
            Begin("Stand", now);
            return true;
        }

        private double WalkDistance
        {
            get { return art.WalkTravel * (double)sprite.Width / art.SpriteSize.Width; }
        }

        private int WalkOffset(long now)
        {
            long elapsed = Math.Min(strollEnd, Math.Max(0, (held ? Math.Min(now, pressedAt) : now) - began));
            long frame = elapsed / clip.FrameDelay;
            return (facingRight ? 1 : -1) * (int)Math.Round(frame * WalkDistance / clip.Count);
        }

        public void Act(string action, string line)
        {
            RequestAction(action, line, false);
        }

        private void RequestAction(string action, string line, bool direct)
        {
            ShowPet();
            long now = clock.ElapsedMilliseconds;
            clickDeadline = 0;
            Touch(now);
            var request = new PendingAction(action, line);
            if (direct) clickRequest = request;
            else menuRequest = request;
            bool wait = IsWaking || IsEntering || (IsResting && motion != "Rest" && action == "Settle");
            if (!wait)
            {
                if (IsNapping || (IsResting && action != "Settle"))
                    StartWake(now);
                else if (motion == "Idle" || motion == "Rest" || motion == "TapBlink")
                    RunQueued(now);
                else if (motion == "Walk")
                    FinishWalkCycle(now);
                else if (direct && motion == "Stand")
                    ContinueAtSameFrame("SitDown", now);
                else if (direct && CanReturnToIdle)
                    ReturnToIdle(now);
            }
            RenderFrame(now);
        }

        private void ReturnToIdle(long now)
        {
            int frame = ShownFrame(now);
            int fast = Math.Max(1, clip.FrameDelay * 2 / 5);
            reversed = frame * fast < (clip.Count - frame - 1) * clip.FrameDelay;
            frameDelay = reversed ? fast : clip.FrameDelay;
            if (motion == "Read" && frame >= art.ReadOpen)
            {
                reversed = false;
                frameDelay = clip.FrameDelay;
                if (frame < art.ReadTurn)
                    frame = art.ReadClose;
                else if (frame < art.ReadClose)
                    frameDelay = clip.FrameDelay * 7 / 10;
            }
            motion = "ReturnToIdle";
            began = now - (reversed ? clip.Count - 1 - frame : frame) * frameDelay;
            InvalidatePresentation();
            UpdateTimerInterval();
        }

        private void StartAction(string action, string line, long now)
        {
            if (action == "Stroll")
            {
                if (StartWalk(now))
                {
                    Say(null, now, 0);
                    return;
                }
                action = "Look";
                line = "这里有点挤。";
            }
            if (action == "Depart")
                SavePosition();
            if (action == "Settle" && IsResting)
                action = "Drowse";
            Begin(action, now);
            Say(line, now, line == null ? 0 : 2150);
        }

        private void FinishWalkCycle(long now)
        {
            long cycle = clip.Duration;
            long elapsed = Math.Max(0, (held ? pressedAt : now) - began);
            strollEnd = Math.Min(strollEnd, (elapsed / cycle + 1) * cycle);
        }

        private bool RunQueued(long now)
        {
            PendingAction next = clickRequest ?? menuRequest;
            if (next == null || clickDeadline != 0)
                return false;
            if (clickRequest != null) clickRequest = null;
            else menuRequest = null;
            StartAction(next.Name, next.Line, now);
            return true;
        }

        private void StartWake(long now)
        {
            Say(null, now, 0);
            switch (motion)
            {
                case "Settle": ContinueAtSameFrame("Wake", now); break;
                case "Drowse": ContinueAtSameFrame("WakeDrowse", now); break;
                case "Sleep": Begin("Wake", now); break;
                case "LieDown": ContinueAtSameFrame("WakeRest", now); break;
                default: Begin("WakeRest", now); break;
            }
        }

        private void WakeOnly(long now)
        {
            clickDeadline = 0;
            Touch(now);
            StartWake(now);
            Say("我醒啦。", now, 1450);
            RenderFrame(now);
        }

        public void ToggleSleep()
        {
            if (IsNapping)
                WakeOnly(clock.ElapsedMilliseconds);
            else
                Act("Settle", null);
        }

        public void ToggleRest()
        {
            if (IsResting)
                WakeOnly(clock.ElapsedMilliseconds);
            else
                Act("LieDown", null);
        }

        public void ToggleVisible()
        {
            if (!Visible || IsLeaving)
                ShowPet();
            else if (IsEntering)
            {
                clickRequest = null;
                menuRequest = null;
                clickDeadline = 0;
                SavePosition();
                ContinueAtSameFrame(motion == "Arrive" ? "LeaveDuringArrival" : "Depart", clock.ElapsedMilliseconds);
                RenderFrame(clock.ElapsedMilliseconds);
            }
            else
                Act("Depart", null);
        }

        private void ShowPet()
        {
            if (!Visible)
            {
                long now = clock.ElapsedMilliseconds;
                clickDeadline = 0;
                Touch(now);
                Begin("Arrive", now);
                RenderFrame(now);
                Show();
                timer.Start();
            }
            else if (IsLeaving)
            {
                long now = clock.ElapsedMilliseconds;
                TurnBack(now);
                RenderFrame(now);
            }
            BringToFront();
        }

        private void TurnBack(long now)
        {
            if (!IsLeaving)
                return;
            ContinueAtSameFrame(motion == "Depart" ? "TurnBack" : "Arrive", now);
            timer.Start();
        }
    }
}
