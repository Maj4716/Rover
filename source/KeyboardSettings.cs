using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoverPet
{
    [Flags]
    internal enum KeyboardFeatures
    {
        Enabled = 1, Typing = 2, Enter = 4, Backspace = 8, Copy = 16, Paste = 32,
        Game = 64, Wasd = 128, Arrows = 256, GameHold = 512, GameBurst = 1024
    }

    internal sealed class KeyboardLimit
    {
        public readonly string Key;
        public readonly string Label;
        public readonly string Unit;
        public readonly int Default;
        public readonly int Minimum;
        public readonly int Maximum;
        public readonly int Step;

        public KeyboardLimit(string key, string label, string unit, int value, int minimum, int maximum, int step)
        {
            Key = key;
            Label = label;
            Unit = unit;
            Default = value;
            Minimum = minimum;
            Maximum = maximum;
            Step = step;
        }
    }

    internal sealed class KeyboardSettings
    {
        private const string Prefix = "Keyboard.";
        private const string GamePrefix = Prefix + "GameProgram.";
        private const KeyboardFeatures Defaults = KeyboardFeatures.Typing | KeyboardFeatures.Enter | KeyboardFeatures.Backspace
            | KeyboardFeatures.Copy | KeyboardFeatures.Paste | KeyboardFeatures.Game | KeyboardFeatures.Wasd
            | KeyboardFeatures.Arrows | KeyboardFeatures.GameHold | KeyboardFeatures.GameBurst;

        public static readonly KeyboardLimit TypingWindow = new KeyboardLimit("TypingWindow", "打字统计窗口", "毫秒", 1200, 200, 6000, 100);
        public static readonly KeyboardLimit TypingCount = new KeyboardLimit("TypingCount", "展开键盘所需敲击", "次", 5, 1, 40, 1);
        public static readonly KeyboardLimit TypingIdle = new KeyboardLimit("TypingIdle", "停打后收起键盘", "毫秒", 1400, 150, 10000, 100);
        public static readonly KeyboardLimit QuietWindow = new KeyboardLimit("QuietWindow", "回看普通敲击", "毫秒", 800, 0, 5000, 100);
        public static readonly KeyboardLimit QuietCount = new KeyboardLimit("QuietCount", "期间最多普通敲击", "次", 1, 0, 20, 1);
        public static readonly KeyboardLimit ShortcutGap = new KeyboardLimit("ShortcutGap", "同一种小动作的最短间隔", "毫秒", 350, 0, 3000, 50);
        public static readonly KeyboardLimit GameHold = new KeyboardLimit("GameHold", "方向键持续按住", "毫秒", 600, 100, 5000, 100);
        public static readonly KeyboardLimit GameWindow = new KeyboardLimit("GameWindow", "方向键连按统计窗口", "毫秒", 1200, 200, 6000, 100);
        public static readonly KeyboardLimit GameCount = new KeyboardLimit("GameCount", "连按次数", "次", 4, 1, 40, 1);
        public static readonly KeyboardLimit GameDirections = new KeyboardLimit("GameDirections", "至少涉及的方向", "个", 2, 1, 4, 1);
        public static readonly KeyboardLimit GameIdle = new KeyboardLimit("GameIdle", "松键后收起手柄", "毫秒", 1600, 150, 10000, 100);

        private static readonly KeyboardLimit[] Limits =
        {
            TypingWindow, TypingCount, TypingIdle, QuietWindow, QuietCount, ShortcutGap,
            GameHold, GameWindow, GameCount, GameDirections, GameIdle
        };

        private readonly Dictionary<KeyboardLimit, int> values = new Dictionary<KeyboardLimit, int>();
        public KeyboardFeatures Features = Defaults;
        public ProgramEntry[] GamePrograms = new ProgramEntry[0];

        public bool Has(KeyboardFeatures feature) { return (Features & feature) == feature; }

        public int this[KeyboardLimit limit]
        {
            get
            {
                int value;
                return values.TryGetValue(limit, out value) ? value : limit.Default;
            }
            set { values[limit] = Math.Max(limit.Minimum, Math.Min(limit.Maximum, value)); }
        }

        public KeyboardSettings Copy()
        {
            var copy = new KeyboardSettings { Features = Features, GamePrograms = (ProgramEntry[])GamePrograms.Clone() };
            foreach (var entry in values)
                copy.values.Add(entry.Key, entry.Value);
            return copy;
        }

        public static KeyboardSettings Read(Dictionary<string, string> entries)
        {
            var settings = new KeyboardSettings();
            string raw;
            KeyboardFeatures features;
            if (entries.TryGetValue(Prefix + "Features", out raw) && Enum.TryParse(raw, out features)
                && (features & ~(Defaults | KeyboardFeatures.Enabled)) == 0)
                settings.Features = features;
            foreach (KeyboardLimit limit in Limits)
            {
                int value;
                if (entries.TryGetValue(Prefix + limit.Key, out raw)
                    && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                    && value >= limit.Minimum && value <= limit.Maximum)
                    settings[limit] = value;
            }
            if (settings[GameCount] < settings[GameDirections])
                settings[GameCount] = settings[GameDirections];

            var programs = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (!entry.Key.StartsWith(GamePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                string[] fields = entry.Value.Split('|');
                if (fields.Length != 2)
                    continue;
                try
                {
                    string path = ProgramEntry.ExecutablePath(Decode(fields[0]));
                    if (path != null) programs[path] = new ProgramEntry(path, Decode(fields[1]));
                }
                catch (FormatException) { }
            }
            settings.GamePrograms = new ProgramEntry[programs.Count];
            programs.Values.CopyTo(settings.GamePrograms, 0);
            return settings;
        }

        public void Write(List<string> lines)
        {
            lines.Add(Prefix + "Features=" + Features);
            foreach (KeyboardLimit limit in Limits)
                lines.Add(Prefix + limit.Key + "=" + this[limit].ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < GamePrograms.Length; i++)
            {
                ProgramEntry app = GamePrograms[i];
                lines.Add(GamePrefix + i.ToString(CultureInfo.InvariantCulture) + "=" + Encode(app.Path) + "|" + Encode(app.Name));
            }
        }

        private static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        private static string Decode(string value) { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
    }
}
