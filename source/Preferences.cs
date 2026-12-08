using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace RoverPet
{
    internal sealed class SavedPlacement
    {
        public readonly string Display;
        public readonly double X;
        public readonly double Y;
        public readonly bool Docked;

        public SavedPlacement(string display, double x, double y, bool docked)
        {
            Display = display;
            X = x;
            Y = y;
            Docked = docked;
        }

        public static SavedPlacement Capture(string display, Rectangle work, Point feet, bool docked)
        {
            return new SavedPlacement(display, Fraction(feet.X - work.Left, work.Width),
                Fraction(feet.Y - work.Top, work.Height), docked || feet.Y == work.Bottom);
        }

        public Point Restore(Rectangle work)
        {
            int y = Docked ? work.Bottom : work.Top + (int)Math.Round(Y * work.Height);
            return new Point(work.Left + (int)Math.Round(X * work.Width), y);
        }

        private static double Fraction(int position, int size)
        {
            return Math.Max(0, Math.Min(1, position / (double)Math.Max(1, size)));
        }

        public static int FindDisplay(string display, string[] names, int primary)
        {
            int match = Array.FindIndex(names, name => String.Equals(name, display, StringComparison.OrdinalIgnoreCase));
            return match >= 0 ? match : primary;
        }

        public static int FindLegacyDisplay(Point origin, Rectangle[] screens, Point[] feetOffsets, int fallback)
        {
            for (int index = 0; index < screens.Length; index++)
            {
                Point offset = feetOffsets[index];
                if (screens[index].Contains(origin.X + offset.X, origin.Y + offset.Y - 1))
                    return index;
            }
            return fallback;
        }
    }

    internal sealed class Preferences
    {
        public const int MaxRetroScale = 3;
        public const int DefaultAutomaticActionMinutes = 15;
        public const int DefaultIdleNapMinutes = 4;
        public const int MaxTimingMinutes = 24 * 60;
        private readonly string file;
        private bool legacyRetroScale;
        public int Zoom = 135;
        public int RetroScale = 1;
        public bool StayOnTop = true;
        public bool AutoPlay = true;
        public bool Roam;
        public int AutomaticActionMinutes = DefaultAutomaticActionMinutes;
        public int IdleNapMinutes = DefaultIdleNapMinutes;
        public bool Bubbles = true;
        public bool TrackEyes = true;
        public bool RetroPixels = true;
        public ProgramActionRule[] ProgramActionRules = new ProgramActionRule[0];
        public KeyboardSettings Keyboard = new KeyboardSettings();
        public Point? Position;
        public SavedPlacement Placement;

        public Preferences()
        {
            string directory = Environment.GetEnvironmentVariable("ROVER_SETTINGS_DIRECTORY");
            if (String.IsNullOrWhiteSpace(directory))
                directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoverDesktopPet");
            file = Path.Combine(directory, "settings.ini");
            Read();
        }

        private void Read()
        {
            var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string line in File.ReadLines(file))
                {
                    int split = line.IndexOf('=');
                    if (split > 0)
                        entries[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
                }
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            int value, x, y;
            string rawX, rawY;
            string rawZoom, rawScale;
            if (entries.TryGetValue("Zoom", out rawZoom) && int.TryParse(rawZoom, out value) && (value == 100 || value == 135 || value == 180))
            {
                Zoom = value;
                legacyRetroScale = true;
            }
            if (entries.TryGetValue("RetroScale", out rawScale) && int.TryParse(rawScale, out value) && value >= 1 && value <= MaxRetroScale)
            {
                RetroScale = value;
                legacyRetroScale = false;
            }
            if (entries.TryGetValue("X", out rawX) && entries.TryGetValue("Y", out rawY)
                && int.TryParse(rawX, out x) && int.TryParse(rawY, out y)
                && Math.Abs((long)x) < 100000 && Math.Abs((long)y) < 100000)
                Position = new Point(x, y);
            string display;
            double anchorX, anchorY;
            if (entries.TryGetValue("Display", out display) && !String.IsNullOrWhiteSpace(display)
                && ReadFraction(entries, "AnchorX", out anchorX) && ReadFraction(entries, "AnchorY", out anchorY))
                Placement = new SavedPlacement(display, anchorX, anchorY, ReadFlag(entries, "Docked", anchorY == 1));
            StayOnTop = ReadFlag(entries, "StayOnTop", StayOnTop);
            AutoPlay = ReadFlag(entries, "AutoPlay", AutoPlay);
            Roam = ReadFlag(entries, "Roam", Roam);
            AutomaticActionMinutes = ReadMinutes(entries, "AutomaticActionMinutes", 1, AutomaticActionMinutes);
            IdleNapMinutes = ReadMinutes(entries, "IdleNapMinutes", 0, IdleNapMinutes);
            Bubbles = ReadFlag(entries, "Bubbles", Bubbles);
            TrackEyes = ReadFlag(entries, "TrackEyes", TrackEyes);
            RetroPixels = ReadFlag(entries, "RetroPixels", RetroPixels);
            Keyboard = KeyboardSettings.Read(entries);
            var rules = new Dictionary<string, ProgramActionRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (!entry.Key.StartsWith(ProgramActionRule.SettingPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                ProgramActionRule rule = ProgramActionRule.Decode(entry.Value);
                if (rule != null) rules[rule.Program.Path] = rule;
            }
            ProgramActionRules = new ProgramActionRule[rules.Count];
            rules.Values.CopyTo(ProgramActionRules, 0);
        }

        public int RetroScaleAt(int dpi)
        {
            if (!legacyRetroScale)
                return RetroScale;
            int previousScale = (int)Math.Round(Zoom * dpi / 9600.0, MidpointRounding.AwayFromZero);
            return Math.Min(MaxRetroScale, Math.Max(1, previousScale));
        }

        public void MigrateRetroScale(int dpi)
        {
            RetroScale = RetroScaleAt(dpi);
            legacyRetroScale = false;
        }

        private static bool ReadFraction(Dictionary<string, string> entries, string key, out double value)
        {
            string raw;
            value = 0;
            return entries.TryGetValue(key, out raw)
                && Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && value >= 0 && value <= 1;
        }

        private static bool ReadFlag(Dictionary<string, string> entries, string key, bool fallback)
        {
            string raw;
            bool result;
            return entries.TryGetValue(key, out raw) && bool.TryParse(raw, out result) ? result : fallback;
        }

        private static int ReadMinutes(Dictionary<string, string> entries, string key, int minimum, int fallback)
        {
            string raw;
            int result;
            return entries.TryGetValue(key, out raw)
                && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out result)
                && result >= minimum && result <= MaxTimingMinutes ? result : fallback;
        }

        public bool Save()
        {
            var lines = new List<string>
            {
                "Zoom=" + Zoom.ToString(CultureInfo.InvariantCulture), "StayOnTop=" + StayOnTop,
                "AutoPlay=" + AutoPlay, "Roam=" + Roam,
                "AutomaticActionMinutes=" + AutomaticActionMinutes.ToString(CultureInfo.InvariantCulture),
                "IdleNapMinutes=" + IdleNapMinutes.ToString(CultureInfo.InvariantCulture),
                "Bubbles=" + Bubbles, "TrackEyes=" + TrackEyes,
                "RetroPixels=" + RetroPixels, "RetroScale=" + RetroScale.ToString(CultureInfo.InvariantCulture)
            };
            if (Position.HasValue)
            {
                lines.Add("X=" + Position.Value.X.ToString(CultureInfo.InvariantCulture));
                lines.Add("Y=" + Position.Value.Y.ToString(CultureInfo.InvariantCulture));
            }
            if (Placement != null)
            {
                lines.Add("Display=" + Placement.Display);
                lines.Add("AnchorX=" + Placement.X.ToString("R", CultureInfo.InvariantCulture));
                lines.Add("AnchorY=" + Placement.Y.ToString("R", CultureInfo.InvariantCulture));
                lines.Add("Docked=" + Placement.Docked);
            }
            for (int i = 0; i < ProgramActionRules.Length; i++)
                lines.Add(ProgramActionRule.SettingPrefix + i.ToString(CultureInfo.InvariantCulture) + "=" + ProgramActionRules[i].Encode());
            Keyboard.Write(lines);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string pending = file + ".tmp";
                File.WriteAllLines(pending, lines);
                if (File.Exists(file))
                    File.Replace(pending, file, null);
                else
                    File.Move(pending, file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
