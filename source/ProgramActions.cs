using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RoverPet
{
    internal sealed class RoverAction
    {
        public readonly string Key;
        public readonly string Label;

        private RoverAction(string key, string label)
        {
            Key = key;
            Label = label;
        }

        public override string ToString() { return Label; }

        public static readonly RoverAction Greeting = new RoverAction("Paw", "打个招呼");
        public static readonly RoverAction Rest = new RoverAction("LieDown", "趴一会儿");
        public static readonly RoverAction Sleep = new RoverAction("Settle", "打个盹");
        public static readonly RoverAction[] Performances =
        {
            new RoverAction("Wag", "摇尾巴"),
            new RoverAction("Look", "东张西望"),
            new RoverAction("LookBehind", "回头看看"),
            new RoverAction("Sniff", "贴地嗅闻"),
            new RoverAction("HighSniff", "站着嗅闻"),
            new RoverAction("Scratch", "挠挠痒"),
            new RoverAction("Read", "翻翻书"),
            new RoverAction("Treat", "叼起骨头"),
            new RoverAction("Bark", "汪一声"),
            new RoverAction("Lick", "舔一下"),
            new RoverAction("PawPrints", "留下爪印"),
            new RoverAction("Stroll", "走几步")
        };
        public static readonly RoverAction[] Bindable = new[] { Greeting }.Concat(Performances).Concat(new[] { Rest, Sleep }).ToArray();
        private static readonly HashSet<string> BindableKeys = new HashSet<string>(Bindable.Select(action => action.Key), StringComparer.Ordinal);

        public static bool CanBind(string key) { return BindableKeys.Contains(key); }
    }

    internal sealed class ProgramEntry
    {
        public readonly string Path;
        public readonly string Name;

        public ProgramEntry(string path, string name)
        {
            Path = path;
            Name = String.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileNameWithoutExtension(path) : name.Trim();
        }

        public static string ExecutablePath(string value)
        {
            if (String.IsNullOrWhiteSpace(value))
                return null;
            string path = value.Trim().Trim('"');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path.Substring(4);
            bool drive = path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
            if (!drive && !path.StartsWith(@"\\", StringComparison.Ordinal))
                return null;
            try
            {
                path = System.IO.Path.GetFullPath(path);
                return String.Equals(System.IO.Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }
    }

    internal sealed class ProgramActionRule
    {
        internal const string SettingPrefix = "ProgramTrigger.";
        public readonly ProgramEntry Program;
        public readonly string[] Actions;

        public ProgramActionRule(ProgramEntry program, IEnumerable<string> actions)
        {
            Program = program;
            Actions = actions.Where(RoverAction.CanBind).Distinct(StringComparer.Ordinal).ToArray();
        }

        public string Encode()
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(Program.Path)) + "|"
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(Program.Name)) + "|" + String.Join(",", Actions);
        }

        public static ProgramActionRule Decode(string raw)
        {
            string[] fields = raw.Split('|');
            if (fields.Length != 3)
                return null;

            try
            {
                string path = ProgramEntry.ExecutablePath(Encoding.UTF8.GetString(Convert.FromBase64String(fields[0])));
                if (path == null)
                    return null;
                string name = Encoding.UTF8.GetString(Convert.FromBase64String(fields[1]));
                var rule = new ProgramActionRule(new ProgramEntry(path, name), fields[2].Split(','));
                return rule.Actions.Length == 0 ? null : rule;
            }
            catch (FormatException) { return null; }
        }
    }
}
