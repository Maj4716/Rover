using System;
using System.Diagnostics;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed partial class PetWindow
    {
        private KeyboardActivity keyboard;
        private bool rawKeyboardRegistered;
        private IntPtr keyboardForeground;

        private bool IsKeyboardProp
        {
            get
            {
                return motion == "KeysIn" || motion == "KeysHold" || motion == "KeysOut"
                    || motion == "PadIn" || motion == "PadHold" || motion == "PadOut";
            }
        }

        private bool IsKeyGesture
        {
            get { return motion == "KeyEnter" || motion == "KeyBackspace" || motion == "KeyCopy" || motion == "KeyPaste"; }
        }

        private bool KeyboardBlocked
        {
            get
            {
                return exitRequested || held || IsSettingsOpen || menu.Visible || clickDeadline != 0
                    || clickRequest != null || menuRequest != null || programRequests.Count > 0;
            }
        }

        private void RefreshKeyboardRegistration()
        {
            if (keyboard == null) return;
            bool wanted = Options.Keyboard.Has(KeyboardFeatures.Enabled) && Visible && IsHandleCreated && !IsExiting && !IsSettingsOpen;
            if (wanted == rawKeyboardRegistered) return;
            if (!wanted)
            {
                StopKeyboardInput();
                return;
            }
            rawKeyboardRegistered = RawKeyboard.Register(Handle);
            if (!rawKeyboardRegistered) Trace.TraceWarning("Rover could not register keyboard input.");
        }

        private void StopKeyboardInput()
        {
            if (rawKeyboardRegistered)
                RawKeyboard.Register(IntPtr.Zero);
            rawKeyboardRegistered = false;
            keyboardForeground = IntPtr.Zero;
            if (keyboard != null) keyboard.Reset();
        }

        private void UpdateKeyboardForeground()
        {
            if (!rawKeyboardRegistered) return;
            IntPtr window = RawKeyboard.GetForegroundWindow();
            if (window == keyboardForeground) return;
            keyboardForeground = window;
            bool gameProgram = false;
            if (window != IntPtr.Zero && Options.Keyboard.Has(KeyboardFeatures.Game) && Options.Keyboard.GamePrograms.Length != 0)
            {
                string path = WindowsPrograms.ProgramAtWindow(window);
                foreach (ProgramEntry app in Options.Keyboard.GamePrograms)
                    if (String.Equals(app.Path, path, StringComparison.OrdinalIgnoreCase)) { gameProgram = true; break; }
            }
            keyboard.SetForeground(gameProgram);
        }

        private void ReadKeyboardInput(IntPtr input)
        {
            if (!rawKeyboardRegistered || IsExiting)
                return;
            UpdateKeyboardForeground();
            if (keyboardForeground == IntPtr.Zero)
                return;
            PhysicalKey physical;
            Keys key;
            bool down;
            if (RawKeyboard.Read(input, out physical, out key, out down))
                keyboard.Key(physical, key, down, clock.ElapsedMilliseconds,
                    !KeyboardBlocked && (motion == "Idle" || motion == "Blink" || IsKeyGesture));
        }

        private bool StartKeyboardAction(KeyboardMode mode, long now)
        {
            if (!rawKeyboardRegistered || KeyboardBlocked)
                return false;
            if (mode != KeyboardMode.Idle)
            {
                Touch(now);
                if (motion == "Idle")
                    Begin(mode == KeyboardMode.Typing ? "KeysIn" : "PadIn", now);
                else
                    StartWake(now);
                return true;
            }
            if (motion != "Idle")
                return false;
            string clipName;
            switch (keyboard.TakeGesture(now))
            {
                case KeyGesture.Enter: clipName = "KeyEnter"; break;
                case KeyGesture.Backspace: clipName = "KeyBackspace"; break;
                case KeyGesture.Copy: clipName = "KeyCopy"; break;
                case KeyGesture.Paste: clipName = "KeyPaste"; break;
                default: return false;
            }
            Touch(now);
            StartAction(clipName, null, now);
            return true;
        }

        private bool AdvanceKeyboardProp(KeyboardMode mode, long now)
        {
            if (motion == "KeysOut" || motion == "PadOut")
                return false;
            if (!IsKeyboardProp)
            {
                if (IsKeyGesture && KeyboardBlocked)
                {
                    keyboard.ClearGesture();
                    ReturnToIdle(now);
                    return true;
                }
                return false;
            }
            bool keys = motion == "KeysIn" || motion == "KeysHold";
            bool entering = motion == "KeysIn" || motion == "PadIn";
            bool needsExit = KeyboardBlocked || !rawKeyboardRegistered || mode != (keys ? KeyboardMode.Typing : KeyboardMode.Game);
            if (needsExit)
            {
                string exit = keys ? "KeysOut" : "PadOut";
                int? delay = KeyboardBlocked ? (int?)40 : null;
                if (entering)
                    ContinueAtSameFrame(exit, now, delay);
                else
                    BeginAtFrame(exit, now, art.GetClip(keys ? "KeysIn" : "PadIn").Count - 1, delay);
            }
            else
            {
                lastActive = now;
                if (entering && now - began >= PlaybackFrames * frameDelay)
                    Begin(keys ? "KeysHold" : "PadHold", now);
            }
            return true;
        }
    }
}
