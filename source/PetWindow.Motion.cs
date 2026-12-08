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

        private static readonly string[] IdleActions =
        {
            "Look", "LookBehind", "Sniff", "HighSniff", "Read", "Scratch", "Wag", "PawPrints", "Wink", "EarFlick", "Tilt"
        };
        private static readonly string[] RareIdleActions = { "Treat", "Lick" };
        private const long MillisecondsPerMinute = 60 * 1000;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Random random = new Random();
        private Clip clip;
        private string motion;
        private long began;
        private bool reversed;
        private bool skipHold;
        private int frameDelay;
        private bool facingRight;
        private bool exitRequested;
        private PendingAction menuRequest;
        private PendingAction clickRequest;
        private string bubble;
        private long bubbleEnds;
        private long nextBlink;
        private bool secondBlink;
        private string lastIdleAction;
        private long nextAutomaticAction;
        private long lastActive;

        private long clickDeadline;
        private Point firstClick;
        private int strollOrigin;
        private long strollEnd;
        private bool strollDragged;

        private Point lastPointer;
        private long trackingUntil;
        private long nextGlance;
        private long gazeSampleTime = -1;
        private PointF gaze;
        private PointF glance;

        public bool IsNapping { get { return motion == "Settle" || motion == "Drowse" || motion == "Sleep"; } }
        public bool IsResting { get { return motion == "LieDown" || motion == "Rest" || motion == "RestBlink"; } }
        public bool IsLeaving { get { return motion == "Depart" || motion == "LeaveDuringArrival"; } }
        internal bool IsExiting { get { return exitRequested; } }
        private bool IsEntering { get { return motion == "Arrive" || motion == "TurnBack"; } }
        private bool IsWalking { get { return motion == "Stand" || motion == "Walk" || motion == "SitDown"; } }
        private bool IsWaking { get { return motion == "Wake" || motion == "WakeRest" || motion == "WakeDrowse"; } }
        private int PlaybackFrames { get { return skipHold ? clip.Count : clip.PlaybackCount; } }
        private bool CanReturnToIdle
        {
            get
            {
                return !IsWalking && !IsWaking && !IsNapping && !IsResting
                    && motion != "Idle" && motion != "TapBlink" && motion != "ReturnToIdle"
                    && !IsLeaving && !IsEntering && !IsKeyboardProp;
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
                case "Arrive": if (!art.HasClip("Arrive")) source = "Depart"; break;
                case "TapBlink": source = "Blink"; break;
                case "KeysOut": source = "KeysIn"; break;
                case "PadOut": source = "PadIn"; break;
            }
            reversed = source != state && state != "TapBlink";
            skipHold = false;
            clip = art.GetClip(source);
            frameDelay = state == "TapBlink" ? 33 : clip.FrameDelay;
            motion = state;
            began = now;
            InvalidatePresentation();
            UpdateTimerInterval();
        }

        private void ContinueAtSameFrame(string state, long now, int? delay = null)
        {
            BeginAtFrame(state, now, ShownFrame(now), delay);
        }

        private void BeginAtFrame(string state, long now, int frame, int? delay)
        {
            Begin(state, now);
            skipHold = true;
            if (delay.HasValue)
                frameDelay = delay.Value;
            began -= (reversed ? clip.Count - 1 - frame : frame) * frameDelay;
            UpdateTimerInterval();
        }

        private void Touch(long now)
        {
            lastActive = now;
            secondBlink = false;
            nextBlink = now + random.Next(3700, 7701);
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
            if (!IsDisposed && Visible)
                RenderFrame(now);
        }

        private void UpdateTimerInterval()
        {
            int interval = held || frameDelay < 100 ? 25 : 50;
            if (timer != null && timer.Interval != interval)
                timer.Interval = interval;
        }

        private void AdvanceMotion(long now)
        {
            UpdateKeyboardForeground();
            KeyboardMode keyboardMode = keyboard.Update(now);
            if (AdvanceKeyboardProp(keyboardMode, now))
                return;
            if (motion == "Idle" || motion == "Rest" || motion == "Sleep")
            {
                if (held || menu.Visible || IsSettingsOpen || clickDeadline != 0)
                {
                    keyboard.ClearGesture();
                    return;
                }
                if ((motion != "Sleep" || programRequests.Count > 0) && RunQueued(now))
                    return;
                if (StartKeyboardAction(keyboardMode, now))
                    return;
                if (!StartAutomaticAction(now) && motion != "Sleep")
                    StartIdleAction(now);
                return;
            }
            if (held && IsWalking)
                return;

            long elapsed = now - began;
            if (motion == "Walk")
            {
                if (!strollDragged)
                    MovePet(new Point(ClampLeft(strollOrigin + WalkOffset(now), CurrentWorkArea), Top));
                if (elapsed >= strollEnd)
                {
                    Begin("SitDown", now);
                    SavePosition();
                }
            }
            else if (elapsed >= PlaybackFrames * frameDelay)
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
                        ReturnFromDeparture(now);
                        break;
                    }
                    clickDeadline = 0;
                    clickRequest = null;
                    menuRequest = null;
                    timer.Stop();
                    Hide();
                    if (exitRequested)
                    {
                        Close();
                        break;
                    }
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
            if (Options.AutoPlay && Options.IdleNapMinutes > 0
                && now - lastActive >= Options.IdleNapMinutes * MillisecondsPerMinute)
            {
                StartAction("Settle", null, now);
                return;
            }
            if (now >= nextBlink)
            {
                Begin(motion == "Rest" ? "RestBlink" : "Blink", now);
                secondBlink = !secondBlink && random.Next(10) < 3;
                nextBlink = now + (secondBlink ? clip.Duration + 300 : random.Next(4150, 8551));
            }
        }

        private bool StartAutomaticAction(long now)
        {
            if (exitRequested || !Visible || now < nextAutomaticAction || (!Options.AutoPlay && !Options.Roam))
                return false;
            ScheduleAutomaticAction(now);
            if (Options.Roam && motion == "Idle" && (!Options.AutoPlay || random.Next(3) == 0) && StartWalk(now))
            {
                Touch(now);
                Say(null, now, 0);
                return true;
            }
            if (!Options.AutoPlay)
                return false;
            lastIdleAction = NextIdleAction();
            QueueAction(lastIdleAction, null, false, now);
            return true;
        }

        private void ScheduleAutomaticAction(long now)
        {
            nextAutomaticAction = now + Options.AutomaticActionMinutes * MillisecondsPerMinute;
        }

        private string NextIdleAction()
        {
            string[] pool = random.Next(9) == 0 ? RareIdleActions : IdleActions;
            int previous = Array.IndexOf(pool, lastIdleAction);
            int choice = random.Next(pool.Length - (previous < 0 ? 0 : 1));
            return pool[previous >= 0 && choice >= previous ? choice + 1 : choice];
        }

        private int ClipFrame(long now)
        {
            if (motion == "KeysHold") return keyboard.TypingFrame(now);
            if (motion == "PadHold") return keyboard.GameFrame();
            if (held && IsWalking)
                now = Math.Min(now, pressedAt);
            int sample = (int)(Math.Max(0, now - began) / frameDelay);
            int length = PlaybackFrames;
            int index = motion == "Walk" ? sample % length : Math.Min(sample, length - 1);
            if (reversed)
                index = length - 1 - index;
            return skipHold ? index : clip.FrameAt(index);
        }

        private int ShownFrame(long now)
        {
            int frame = previousFrame - clip.First;
            return frame >= 0 && frame < clip.Count ? frame : ClipFrame(now);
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
            PointF desired = art.NeutralGaze;
            if (Options.TrackEyes && (now < trackingUntil || nearby.Contains(local)))
                desired = art.GazeAt(frame, local, target, facingRight);
            else if (Options.AutoPlay)
            {
                if (now >= nextGlance)
                {
                    nextGlance = now + random.Next(1750, 3601);
                    glance = art.GazeAt(random.NextDouble() * 1.5 - .75, random.NextDouble() * 1.10 - .82);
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
            int atlasFrame = clip.First + frame;
            Rectangle target = sprite;
            byte opacity = 255;
            string line = Options.Bubbles && now < bubbleEnds ? bubble : null;
            if (IsLeaving || IsEntering)
            {
                DepthFrame depth = art.DepthAt(atlasFrame) ?? LegacyDepth(frame);
                int block = Options.RetroPixels ? sprite.Width / art.SpriteSize.Width : 1;
                var size = new Size((int)Math.Round(sprite.Width * depth.Scale / block) * block,
                                    (int)Math.Round(sprite.Height * depth.Scale / block) * block);
                int x = sprite.Left + (sprite.Width - size.Width) / 2 + (int)Math.Round((facingRight ? -1 : 1) * sprite.Width * depth.X);
                int y = sprite.Top + (int)Math.Round((sprite.Height - size.Height) * art.DepthGround / art.SpriteSize.Height + sprite.Height * depth.Y);
                target = new Rectangle(new Point(x, y), size);
                opacity = depth.Opacity;
                if (IsLeaving)
                    line = null;
            }
            if (docked && !IsLeaving && !IsEntering)
                target.Offset(0, -Math.Max(0, art.VisibleBottom(atlasFrame, target) - groundOffset));
            int dreams = motion == "Sleep" ? (int)((now - began) / 100 % 30) : -1;
            PointF eyes = PointF.Empty;
            if (art.HasLiveEyes(atlasFrame))
            {
                if (presentedLiveEyes)
                    eyes = UpdateGaze(now, target, atlasFrame, Cursor.Position);
                else
                {
                    eyes = gaze = art.NeutralGaze;
                    gazeSampleTime = now;
                }
            }
            PresentFrame(atlasFrame, target, opacity, line, dreams, eyes);
        }

        private DepthFrame LegacyDepth(int frame)
        {
            double progress = (double)frame / Math.Max(1, clip.Count - 1);
            double travel = Smooth((progress - .23) / .77);
            return new DepthFrame(1 - .73 * travel, -.27 * travel, -.39 * travel,
                (byte)Math.Round(255 * (1 - Smooth((progress - .76) / .24))));
        }

        private static double Smooth(double amount)
        {
            double value = Math.Max(0, Math.Min(1, amount));
            return value * value * (3 - 2 * value);
        }

        private void RegisterClick(Point point, long now)
        {
            ReturnFromDeparture(now);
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
            long sample = elapsed / clip.FrameDelay;
            return (facingRight ? 1 : -1) * (int)Math.Round(sample * WalkDistance / clip.Count);
        }

        public void Act(string action, string line)
        {
            RequestAction(action, line, false);
        }

        private void RequestAction(string action, string line, bool direct)
        {
            if (exitRequested)
                return;
            ShowPet();
            QueueAction(action, line, direct, clock.ElapsedMilliseconds);
        }

        private void QueueAction(string action, string line, bool direct, long now)
        {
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
            motion = "ReturnToIdle";
            skipHold = true;
            reversed = frame < clip.Count - 1 - frame;
            frameDelay = Math.Max(1, clip.FrameDelay * 2 / 5);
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
            if (clickDeadline != 0)
                return false;
            PendingAction next = clickRequest ?? menuRequest;
            if (next == null)
                return RunProgramAction(now);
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
            if (exitRequested)
                return;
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
            if (exitRequested)
                return;
            if (Visible && !IsLeaving)
                programRequests.Clear();
            if (!Visible || IsLeaving)
                ShowPet();
            else if (IsEntering)
            {
                clickRequest = null;
                menuRequest = null;
                clickDeadline = 0;
                SavePosition();
                string leaving = motion == "Arrive" && art.HasClip("Arrive") ? "LeaveDuringArrival" : "Depart";
                long now = clock.ElapsedMilliseconds;
                DepthFrame? position = art.DepthAt(clip.First + ShownFrame(now));
                int matched = leaving == "LeaveDuringArrival" && position.HasValue && position.Value.Scale < .94
                    ? MatchingDepthFrame("Depart", position.Value)
                    : -1;
                if (matched >= 0)
                    BeginAtFrame("Depart", now, matched, null);
                else
                    ContinueAtSameFrame(leaving, now);
                RenderFrame(now);
            }
            else
                Act("Depart", null);
        }

        private void ShowPet()
        {
            if (exitRequested)
                return;
            if (!Visible)
            {
                long now = clock.ElapsedMilliseconds;
                Touch(now);
                BeginArrival(now);
                RenderFrame(now);
                Show();
                timer.Start();
            }
            else if (IsLeaving)
            {
                long now = clock.ElapsedMilliseconds;
                ReturnFromDeparture(now);
                RenderFrame(now);
            }
            BringToFront();
        }

        private void BeginArrival(long now)
        {
            if (art.HasClip("Arrive"))
                facingRight = false;
            Begin("Arrive", now);
        }

        private void BeginExit(long now)
        {
            exitRequested = true;
            StopKeyboardInput();
            programTimer.Stop();
            programRequests.Clear();
            if (held && IsWalking)
                began += Math.Max(0, now - pressedAt);
            held = false;
            dragging = false;
            Capture = false;
            clickDeadline = 0;
            clickRequest = null;
            menuRequest = null;
            menu.Close();
            Say(null, now, 0);
            if (!IsLeaving)
                QueueAction("Depart", null, true, now);
            timer.Start();
        }

        private void ReturnFromDeparture(long now)
        {
            if (!IsLeaving)
                return;
            int frame = ShownFrame(now);
            int delay = Math.Max(1, clip.FrameDelay * 3 / 5);
            DepthFrame? position = art.DepthAt(clip.First + frame);
            int matched = motion == "Depart" && frame > .39 * (clip.Count - 1) && position.HasValue && art.HasClip("Arrive")
                ? MatchingDepthFrame("Arrive", position.Value)
                : -1;
            if (matched >= 0)
                BeginAtFrame("Arrive", now, matched, delay);
            else
                ContinueAtSameFrame(motion == "Depart" ? "TurnBack" : "Arrive", now, delay);
        }

        private int MatchingDepthFrame(string name, DepthFrame current)
        {
            Clip target = art.GetClip(name);
            int match = -1;
            double best = Double.MaxValue;
            for (int frame = 0; frame < target.Count; frame++)
            {
                DepthFrame? candidate = art.DepthAt(target.First + frame);
                if (!candidate.HasValue)
                    continue;
                double difference = Math.Abs(candidate.Value.Scale - current.Scale);
                if (difference < best)
                {
                    best = difference;
                    match = frame;
                }
            }
            return match;
        }
    }
}
