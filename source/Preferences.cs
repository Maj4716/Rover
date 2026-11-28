using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace RoverPet
{
    internal sealed class Preferences
    {
        public const int MaxRetroScale = 3;
        private readonly string file;
        private bool legacyRetroScale;
        public int Zoom = 135;
        public int RetroScale = 1;
        public bool StayOnTop = true;
        public bool AutoPlay = true;
        public bool Roam;
        public bool Bubbles = true;
        public bool TrackEyes = true;
        public bool RetroPixels = true;
        public Point? Position;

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
            StayOnTop = ReadFlag(entries, "StayOnTop", StayOnTop);
            AutoPlay = ReadFlag(entries, "AutoPlay", AutoPlay);
            Roam = ReadFlag(entries, "Roam", Roam);
            Bubbles = ReadFlag(entries, "Bubbles", Bubbles);
            TrackEyes = ReadFlag(entries, "TrackEyes", TrackEyes);
            RetroPixels = ReadFlag(entries, "RetroPixels", RetroPixels);
        }

        public void MigrateRetroScale(int dpi)
        {
            if (!legacyRetroScale)
                return;
            int previousScale = (int)Math.Round(Zoom * dpi / 9600.0, MidpointRounding.AwayFromZero);
            RetroScale = Math.Min(MaxRetroScale, Math.Max(1, previousScale));
            legacyRetroScale = false;
        }

        private static bool ReadFlag(Dictionary<string, string> entries, string key, bool fallback)
        {
            string raw;
            bool result;
            return entries.TryGetValue(key, out raw) && bool.TryParse(raw, out result) ? result : fallback;
        }

        public void Save()
        {
            var lines = new List<string>
            {
                "Zoom=" + Zoom.ToString(CultureInfo.InvariantCulture), "StayOnTop=" + StayOnTop,
                "AutoPlay=" + AutoPlay, "Roam=" + Roam, "Bubbles=" + Bubbles, "TrackEyes=" + TrackEyes,
                "RetroPixels=" + RetroPixels, "RetroScale=" + RetroScale.ToString(CultureInfo.InvariantCulture)
            };
            if (Position.HasValue)
            {
                lines.Add("X=" + Position.Value.X.ToString(CultureInfo.InvariantCulture));
                lines.Add("Y=" + Position.Value.Y.ToString(CultureInfo.InvariantCulture));
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string pending = file + ".tmp";
                File.WriteAllLines(pending, lines);
                if (File.Exists(file))
                    File.Replace(pending, file, null);
                else
                    File.Move(pending, file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
