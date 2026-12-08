using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace RoverPet
{
    internal static class WindowsPrograms
    {
        internal sealed class RunningProgram
        {
            public readonly int Id;
            public readonly string Path;
            public readonly bool HasWindow;

            public RunningProgram(int id, string path, bool hasWindow)
            {
                Id = id;
                Path = path;
                HasWindow = hasWindow;
            }
        }

        public static ProgramEntry[] Scan()
        {
            var programs = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
            ScanShortcuts(programs);
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    ScanAppPaths(programs, hive, view);
            foreach (RunningProgram program in ReadProcesses(null) ?? new List<RunningProgram>())
                AddLocal(programs, program.Path, null);
            return programs.Values.ToArray();
        }

        public static ProgramEntry FromFile(string value)
        {
            string path = ProgramEntry.ExecutablePath(value);
            return path != null && File.Exists(path) ? new ProgramEntry(path, FileDescription(path)) : null;
        }

        private static void ScanShortcuts(Dictionary<string, ProgramEntry> programs)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                return;

            object shell;
            try { shell = Activator.CreateInstance(shellType); }
            catch (COMException) { return; }
            catch (UnauthorizedAccessException) { return; }
            try
            {
                var folders = new Queue<string>();
                foreach (Environment.SpecialFolder root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
                {
                    string path = Environment.GetFolderPath(root);
                    if (!String.IsNullOrEmpty(path) && !path.StartsWith(@"\\", StringComparison.Ordinal))
                        folders.Enqueue(path);
                }
                while (folders.Count > 0)
                {
                    string folder = folders.Dequeue();
                    try
                    {
                        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        foreach (string shortcut in Directory.GetFiles(folder, "*.lnk"))
                            ReadShortcut(programs, shell, shortcut);
                        foreach (string nested in Directory.GetDirectories(folder))
                            folders.Enqueue(nested);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        private static void ReadShortcut(Dictionary<string, ProgramEntry> programs, object shell, string path)
        {
            object link = null;
            try
            {
                link = ((dynamic)shell).CreateShortcut(path);
                string target = ((dynamic)link).TargetPath;
                string arguments = ((dynamic)link).Arguments;
                if (String.Equals(Path.GetFileName(target), "explorer.exe", StringComparison.OrdinalIgnoreCase)
                    && !String.IsNullOrEmpty(arguments) && arguments.IndexOf("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) >= 0)
                    return;
                AddLocal(programs, target, Path.GetFileNameWithoutExtension(path));
            }
            catch (COMException) { }
            catch (RuntimeBinderException) { }
            catch (ArgumentException) { }
            finally { if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link); }
        }

        private static void ScanAppPaths(Dictionary<string, ProgramEntry> programs, RegistryHive hive, RegistryView view)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var paths = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths"))
                {
                    if (paths == null)
                        return;
                    foreach (string key in paths.GetSubKeyNames())
                    {
                        try
                        {
                            using (var entry = paths.OpenSubKey(key))
                                if (entry != null)
                                    AddLocal(programs, entry.GetValue("") as string, null);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (SecurityException) { }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        private static void AddLocal(Dictionary<string, ProgramEntry> programs, string value, string name)
        {
            if (String.IsNullOrWhiteSpace(value))
                return;
            string path = ProgramEntry.ExecutablePath(Environment.ExpandEnvironmentVariables(value));
            if (path == null || path.StartsWith(@"\\", StringComparison.Ordinal) || programs.ContainsKey(path) || !File.Exists(path))
                return;
            programs.Add(path, new ProgramEntry(path, name ?? FileDescription(path)));
        }

        private static string FileDescription(string path)
        {
            try { return FileVersionInfo.GetVersionInfo(path).FileDescription; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (Win32Exception) { return null; }
        }

        // With no filter, capture the programs with a visible window for discovery.
        // With a filter, also capture matching programs that run in the background.
        internal static List<RunningProgram> ReadProcesses(HashSet<string> names)
        {
            var windows = new HashSet<int>();
            bool enumerated = EnumWindows((window, unused) =>
            {
                if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && GetWindowTextLength(window) > 0)
                {
                    int processId;
                    GetWindowThreadProcessId(window, out processId);
                    if (processId > 0) windows.Add(processId);
                }
                return true;
            }, IntPtr.Zero);
            if (!enumerated)
                return null;

            int ownId, session;
            using (var current = Process.GetCurrentProcess())
            {
                ownId = current.Id;
                session = current.SessionId;
            }
            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch (InvalidOperationException) { return null; }
            catch (Win32Exception) { return null; }
            var running = new List<RunningProgram>();
            var buffer = new StringBuilder(32768);
            foreach (Process process in processes)
            {
                using (process)
                {
                    try
                    {
                        int id = process.Id;
                        bool visible = windows.Contains(id);
                        if (id == ownId || (names == null ? !visible : !names.Contains(process.ProcessName)) || process.SessionId != session)
                            continue;
                        string path = ImagePath(id, buffer);
                        if (path != null) running.Add(new RunningProgram(id, path, visible));
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
            return running;
        }

        private static string ImagePath(int processId, StringBuilder buffer)
        {
            const uint queryLimitedInformation = 0x1000;
            IntPtr process = OpenProcess(queryLimitedInformation, false, processId);
            if (process == IntPtr.Zero)
                return null;
            try
            {
                buffer.Clear();
                int length = buffer.Capacity;
                return QueryFullProcessImageName(process, 0, buffer, ref length) ? ProgramEntry.ExecutablePath(buffer.ToString()) : null;
            }
            finally { CloseHandle(process); }
        }

        internal static string ProgramAtWindow(IntPtr window)
        {
            int processId;
            GetWindowThreadProcessId(window, out processId);
            return processId <= 0 ? null : ImagePath(processId, new StringBuilder(32768));
        }

        private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    internal sealed class ProgramOpenWatcher
    {
        private sealed class Activity
        {
            public readonly HashSet<int> ProcessIds = new HashSet<int>();
            public bool HasWindow;
            public bool WaitingForFirstWindow;
        }

        private ProgramActionRule[] rules = new ProgramActionRule[0];
        private HashSet<string> names;
        private Dictionary<string, Activity> previous;

        public void Reset(ProgramActionRule[] rules)
        {
            this.rules = rules;
            names = new HashSet<string>(rules.Select(rule => Path.GetFileNameWithoutExtension(rule.Program.Path)), StringComparer.OrdinalIgnoreCase);
            previous = rules.Length == 0 ? null : Snapshot();
        }

        public ProgramActionRule[] Poll()
        {
            if (rules.Length == 0)
                return new ProgramActionRule[0];
            Dictionary<string, Activity> active = Snapshot();
            if (active == null)
                return new ProgramActionRule[0];
            var opened = new List<ProgramActionRule>();
            if (previous != null)
            {
                foreach (ProgramActionRule rule in rules)
                {
                    string path = rule.Program.Path;
                    Activity current, before;
                    if (!active.TryGetValue(path, out current))
                        continue;
                    if (!previous.TryGetValue(path, out before) || !current.ProcessIds.Overlaps(before.ProcessIds))
                    {
                        opened.Add(rule);
                        current.WaitingForFirstWindow = !current.HasWindow;
                    }
                    else if (current.HasWindow)
                    {
                        if (!before.HasWindow && !before.WaitingForFirstWindow)
                            opened.Add(rule);
                    }
                    else
                        current.WaitingForFirstWindow = before.WaitingForFirstWindow;
                }
            }
            previous = active;
            return opened.ToArray();
        }

        private Dictionary<string, Activity> Snapshot()
        {
            List<WindowsPrograms.RunningProgram> running = WindowsPrograms.ReadProcesses(names);
            if (running == null)
                return null;
            var result = new Dictionary<string, Activity>(StringComparer.OrdinalIgnoreCase);
            foreach (WindowsPrograms.RunningProgram process in running)
            {
                Activity activity;
                if (!result.TryGetValue(process.Path, out activity))
                    result.Add(process.Path, activity = new Activity());
                activity.ProcessIds.Add(process.Id);
                activity.HasWindow |= process.HasWindow;
            }
            return result;
        }
    }
}
