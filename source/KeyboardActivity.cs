using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RoverPet
{
    internal enum KeyboardMode { Idle, Typing, Game }
    internal enum KeyGesture { None, Enter, Backspace, Copy, Paste }

    internal struct PhysicalKey : IEquatable<PhysicalKey>
    {
        public readonly IntPtr Device;
        private readonly int scan;

        public PhysicalKey(IntPtr device, int scan)
        {
            Device = device;
            this.scan = scan;
        }

        public bool Equals(PhysicalKey other) { return Device == other.Device && scan == other.scan; }
        public override bool Equals(object other) { return other is PhysicalKey && Equals((PhysicalKey)other); }
        public override int GetHashCode() { return Device.GetHashCode() * 397 ^ scan; }
    }

    internal sealed class KeyboardActivity
    {
        private sealed class Press
        {
            public Keys Key;
            public long At;
            public bool Current = true;
        }

        private struct DirectionTap
        {
            public int Direction;
            public long At;
        }

        private readonly Dictionary<PhysicalKey, Press> keys = new Dictionary<PhysicalKey, Press>();
        private readonly Queue<long> typingTaps = new Queue<long>();
        private readonly Queue<DirectionTap> directionTaps = new Queue<DirectionTap>();
        private readonly long[] lastGesture = new long[5];
        private KeyboardSettings settings;
        private bool gameContext;
        private bool typing;
        private bool game;
        private bool rightPaw;
        private int typingFrame;
        private long lastTyping, lastGame, pulseAt, gestureAt;
        private KeyGesture gesture;

        public KeyboardActivity(KeyboardSettings settings) { Configure(settings); }

        public void Configure(KeyboardSettings value)
        {
            settings = value;
            Reset();
        }

        public void Reset()
        {
            keys.Clear();
            SetForeground(false);
        }

        public void SetForeground(bool gameProgram)
        {
            foreach (Press press in keys.Values)
                press.Current = false;
            gameContext = gameProgram;
            typingTaps.Clear();
            directionTaps.Clear();
            typing = game = rightPaw = false;
            typingFrame = 0;
            lastTyping = lastGame = pulseAt = -20000;
            gesture = KeyGesture.None;
            for (int i = 0; i < lastGesture.Length; i++) lastGesture[i] = -20000;
        }

        public void ClearGesture() { gesture = KeyGesture.None; }

        public void Key(PhysicalKey physical, Keys key, bool down, long now, bool allowGesture)
        {
            if (!settings.Has(KeyboardFeatures.Enabled))
                return;
            Update(now);
            Press press;
            bool found = keys.TryGetValue(physical, out press);
            bool gameKey = gameContext && (Direction(key) != 0 || GameButton(key));
            if (!down)
            {
                if (found)
                {
                    keys.Remove(physical);
                    if (press.Current && gameKey) lastGame = now;
                }
                return;
            }
            if (found)
                return;

            keys.Add(physical, new Press { Key = key, At = now });
            if (gameKey)
            {
                lastGame = now;
                int direction = Direction(key);
                if (direction != 0) directionTaps.Enqueue(new DirectionTap { Direction = direction, At = now });
            }
            Update(now);
            if (game)
                return;

            bool ctrl = AnyHeld(Keys.ControlKey, Keys.LControlKey, Keys.RControlKey);
            bool alt = AnyHeld(Keys.Menu, Keys.LMenu, Keys.RMenu);
            bool win = AnyHeld(Keys.LWin, Keys.RWin, Keys.None);
            bool shift = AnyHeld(Keys.ShiftKey, Keys.LShiftKey, Keys.RShiftKey);
            bool textKey = !ctrl && !alt && !win && IsTextKey(key);
            if (textKey)
            {
                typingTaps.Enqueue(now);
                if (settings.Has(KeyboardFeatures.Typing) && CountTyping(now - settings[KeyboardSettings.TypingWindow]) >= settings[KeyboardSettings.TypingCount])
                    typing = true;
            }

            KeyGesture current = alt || win || shift ? KeyGesture.None
                : ctrl ? key == Keys.C ? KeyGesture.Copy : key == Keys.V ? KeyGesture.Paste : KeyGesture.None
                : key == Keys.Enter ? KeyGesture.Enter : key == Keys.Back ? KeyGesture.Backspace : KeyGesture.None;
            if (typing)
            {
                if (textKey || current != KeyGesture.None)
                {
                    lastTyping = now;
                    if (now - pulseAt >= 100)
                    {
                        rightPaw = !rightPaw;
                        typingFrame = current == KeyGesture.Enter ? 3 : current == KeyGesture.Backspace ? 4 : rightPaw ? 2 : 1;
                        pulseAt = now;
                    }
                }
                gesture = KeyGesture.None;
            }
            else if (allowGesture && GestureEnabled(current) &&
                CountTyping(now - settings[KeyboardSettings.QuietWindow]) <= settings[KeyboardSettings.QuietCount] &&
                now - lastGesture[(int)current] >= settings[KeyboardSettings.ShortcutGap])
            {
                gesture = current;
                gestureAt = lastGesture[(int)current] = now;
            }
        }

        public KeyboardMode Update(long now)
        {
            long oldest = now - Math.Max(settings[KeyboardSettings.TypingWindow], settings[KeyboardSettings.QuietWindow]);
            while (typingTaps.Count != 0 && typingTaps.Peek() < oldest) typingTaps.Dequeue();
            while (directionTaps.Count != 0 && directionTaps.Peek().At < now - settings[KeyboardSettings.GameWindow])
                directionTaps.Dequeue();
            if (typing && now - lastTyping >= settings[KeyboardSettings.TypingIdle]) typing = false;

            if (gameContext && settings.Has(KeyboardFeatures.Game))
            {
                bool held = false, heldDirection = false;
                foreach (Press press in keys.Values)
                {
                    if (!press.Current) continue;
                    bool direction = Direction(press.Key) != 0;
                    held |= direction || GameButton(press.Key);
                    heldDirection |= direction && now - press.At >= settings[KeyboardSettings.GameHold];
                }
                if (game)
                {
                    if (!held && now - lastGame >= settings[KeyboardSettings.GameIdle])
                    {
                        game = false;
                        directionTaps.Clear();
                    }
                }
                else if ((heldDirection && settings.Has(KeyboardFeatures.GameHold)) || HasDirectionBurst())
                {
                    game = true;
                    typing = false;
                    typingTaps.Clear();
                    gesture = KeyGesture.None;
                }
            }
            return game ? KeyboardMode.Game : typing ? KeyboardMode.Typing : KeyboardMode.Idle;
        }

        public int TypingFrame(long now) { return now - pulseAt < 150 ? typingFrame : 0; }

        public int GameFrame()
        {
            int frame = 0;
            long mostRecent = -1;
            foreach (Press press in keys.Values)
            {
                if (!press.Current || press.At < mostRecent) continue;
                int direction = Direction(press.Key);
                if (direction == 0 && !GameButton(press.Key)) continue;
                frame = direction == 0 ? 5 : direction;
                mostRecent = press.At;
            }
            return frame;
        }

        public KeyGesture TakeGesture(long now)
        {
            KeyGesture next = now - gestureAt <= 600 ? gesture : KeyGesture.None;
            gesture = KeyGesture.None;
            return next;
        }

        private bool HasDirectionBurst()
        {
            if (!settings.Has(KeyboardFeatures.GameBurst) || directionTaps.Count < settings[KeyboardSettings.GameCount])
                return false;
            var directions = new int[4];
            foreach (DirectionTap tap in directionTaps) directions[tap.Direction - 1] = 1;
            return directions[0] + directions[1] + directions[2] + directions[3] >= settings[KeyboardSettings.GameDirections];
        }

        private int CountTyping(long since)
        {
            int count = 0;
            foreach (long tap in typingTaps)
                if (tap >= since) count++;
            return count;
        }

        private bool AnyHeld(Keys a, Keys b, Keys c)
        {
            foreach (Press press in keys.Values)
                if (press.Key == a || press.Key == b || press.Key == c) return true;
            return false;
        }

        private bool GestureEnabled(KeyGesture current)
        {
            switch (current)
            {
                case KeyGesture.Enter: return settings.Has(KeyboardFeatures.Enter);
                case KeyGesture.Backspace: return settings.Has(KeyboardFeatures.Backspace);
                case KeyGesture.Copy: return settings.Has(KeyboardFeatures.Copy);
                case KeyGesture.Paste: return settings.Has(KeyboardFeatures.Paste);
                default: return false;
            }
        }

        private int Direction(Keys key)
        {
            if (settings.Has(KeyboardFeatures.Wasd))
            {
                if (key == Keys.A) return 1;
                if (key == Keys.D) return 2;
                if (key == Keys.W) return 3;
                if (key == Keys.S) return 4;
            }
            if (settings.Has(KeyboardFeatures.Arrows))
            {
                if (key == Keys.Left) return 1;
                if (key == Keys.Right) return 2;
                if (key == Keys.Up) return 3;
                if (key == Keys.Down) return 4;
            }
            return 0;
        }

        private static bool GameButton(Keys key)
        {
            return key == Keys.Space || key == Keys.J || key == Keys.K || key == Keys.ShiftKey
                || key == Keys.LShiftKey || key == Keys.RShiftKey || key == Keys.ControlKey
                || key == Keys.LControlKey || key == Keys.RControlKey;
        }

        private static bool IsTextKey(Keys key)
        {
            int value = (int)key;
            return key == Keys.Space || value >= (int)Keys.D0 && value <= (int)Keys.D9 || value >= (int)Keys.A && value <= (int)Keys.Z
                || value >= (int)Keys.NumPad0 && value <= (int)Keys.Divide || value >= (int)Keys.OemSemicolon && value <= (int)Keys.Oemtilde
                || value >= (int)Keys.OemOpenBrackets && value <= (int)Keys.OemQuotes || key == Keys.OemBackslash;
        }
    }
}
