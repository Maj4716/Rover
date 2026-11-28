using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class NativeRegression
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static Form pet;
    private static object art;
    private static object prefs;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "--worker")
            return RunWorker(args[1], args[2]);

        string name = "RoverQA-" + Guid.NewGuid();
        IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x000F01FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
        {
            Console.Error.WriteLine("Creating the test desktop failed: " + Marshal.GetLastWin32Error());
            return 1;
        }
        try
        {
            string probe = Assembly.GetExecutingAssembly().Location;
            var arguments = new StringBuilder("\"" + probe + "\" --worker \"" + args[0] + "\" \"" + args[1] + "\"");
            var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Desktop = name };
            ProcessInfo worker;
            if (!CreateProcess(probe, arguments, IntPtr.Zero, IntPtr.Zero, false, 0x08000000,
                IntPtr.Zero, null, ref startup, out worker))
                throw new InvalidOperationException("Launching the test desktop worker failed: " + Marshal.GetLastWin32Error());
            try
            {
                if (WaitForSingleObject(worker.Process, 30000) != 0)
                {
                    TerminateProcess(worker.Process, 1);
                    throw new InvalidOperationException("Native test worker timed out.");
                }
                uint status;
                GetExitCodeProcess(worker.Process, out status);
                string result = Path.Combine(args[1], "native-results.txt");
                if (File.Exists(result)) Console.Write(File.ReadAllText(result));
                return (int)status;
            }
            finally
            {
                CloseHandle(worker.Thread);
                CloseHandle(worker.Process);
            }
        }
        finally { CloseDesktop(desktop); }
    }

    private static int RunWorker(string executable, string work)
    {
        using (var log = new StreamWriter(Path.Combine(work, "native-results.txt")))
        {
            Console.SetOut(log);
            try
            {
                Run(executable, work);
                return 0;
            }
            catch (Exception failure)
            {
                for (Exception error = failure; error != null; error = error.InnerException)
                    log.WriteLine(error.GetType().Name + ": " + error.Message + Environment.NewLine + error.StackTrace);
                return 1;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string executablePath, string work)
    {
        Environment.SetEnvironmentVariable("ROVER_SETTINGS_DIRECTORY", work);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Assembly executable = Assembly.LoadFrom(executablePath);
        CheckPlacement(executable.GetType("RoverPet.SavedPlacement", true));

        string settings = Path.Combine(work, "settings.ini");
        File.WriteAllText(settings, "X=400\nY=245\nAutoPlay=False\nTrackEyes=False\n");
        Type preferenceType = executable.GetType("RoverPet.Preferences", true);
        prefs = Activator.CreateInstance(preferenceType);
        Check(!Field<bool>(prefs, "AutoNap"), "A legacy disabled idle option preserves quiet use.");
        art = Activator.CreateInstance(executable.GetType("RoverPet.Artwork", true), new object[] { true });
        Type windowType = executable.GetType("RoverPet.PetWindow", true);
        using ((IDisposable)art)
        {
            Point savedFeet;
            using (pet = (Form)Activator.CreateInstance(windowType, art, prefs))
            {
                pet.Show();
                Application.DoEvents();
                Check(!Field<bool>(pet, "presentFailed"), "Both layered windows present successfully.");
                Check(File.ReadAllText(settings).Contains("AnchorX="), "The legacy position migrates at startup.");
                Check(Field<object>(prefs, "Placement") != null, "The active position has a screen anchor.");
                CheckDrawing();
                CheckQuietIdle();
                CheckWalk(false);
                CheckWalk(true);
                CheckRead();
                CheckDeparture();
                CheckDpiAndNap();
                savedFeet = Feet(pet);
                pet.Close();
            }
            prefs = Activator.CreateInstance(preferenceType);
            using (var restored = (Form)Activator.CreateInstance(windowType, art, prefs))
            {
                Point restoredFeet = Feet(restored);
                Check(restoredFeet == savedFeet, "The saved feet survive reloading. Saved " + savedFeet + ", restored " + restoredFeet + ".");
                restored.Show();
                Application.DoEvents();
                restored.Close();
            }
        }
        CheckStandalone(executablePath, work);
        Console.WriteLine("Native regressions passed. Active monitor(s): " + Screen.AllScreens.Length);
    }

    private static void CheckStandalone(string executable, string work)
    {
        System.Threading.Mutex existing;
        if (System.Threading.Mutex.TryOpenExisting(@"Local\RoverDesktopPet.50BCE58E", out existing))
        {
            existing.Dispose();
            Console.WriteLine("The standalone launch check requires the other Rover instance to close.");
            return;
        }
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work };
        using (var process = Process.Start(start))
        {
            try
            {
                var wait = Stopwatch.StartNew();
                IntPtr window = IntPtr.Zero;
                while (wait.ElapsedMilliseconds < 5000 && !process.HasExited)
                {
                    window = FindWindow(null, "Rover 桌宠");
                    if (window != IntPtr.Zero) break;
                    System.Threading.Thread.Sleep(40);
                }
                Check(window != IntPtr.Zero, "The standalone EXE opens a native window.");
                Check(PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero) && process.WaitForExit(5000) && process.ExitCode == 0,
                    "The standalone EXE closes cleanly.");
                Console.WriteLine("Standalone EXE launched and closed on the test desktop.");
            }
            finally
            {
                if (!process.HasExited) process.Kill();
            }
        }
    }

    private static void CheckPlacement(Type placement)
    {
        var primary = new Rectangle(0, 0, 1920, 1080);
        var right = new Rectangle(1920, 0, 1920, 1080);
        var left = new Rectangle(-1280, -64, 1280, 1024);
        var offsets = new[] { new Point(75, 147), new Point(112, 176) };
        var legacy = placement.GetMethod("FindLegacyDisplay");
        Check((int)legacy.Invoke(null, new object[] { new Point(1901, 870), new[] { primary, right }, offsets, 0 }) == 1,
            "An old host beginning just left of the seam belongs to its right-hand sprite.");
        Check((int)legacy.Invoke(null, new object[] { new Point(-1311, 740), new[] { primary, left }, offsets, 0 }) == 1,
            "Legacy coordinates migrate to a negative-origin monitor.");
        var dock = placement.GetMethod("Capture").Invoke(null, new object[] { "secondary", left, new Point(-640, left.Bottom) });
        var resized = new Rectangle(-1920, 0, 1920, 1040);
        Check((Point)Call(dock, "Restore", resized) == new Point(-960, 1040), "Relative feet stay docked across work areas.");
        var locate = placement.GetMethod("FindDisplay");
        Check((int)locate.Invoke(null, new object[] { "secondary", new[] { "secondary", "primary" }, 1 }) == 0 &&
              (int)locate.Invoke(null, new object[] { "unplugged", new[] { "secondary", "primary" }, 1 }) == 1,
            "Matching display IDs win, and a missing display resolves to primary.");
    }

    private static void CheckDrawing()
    {
        int count = Field<Array>(art, "frames").Length;
        foreach (bool retro in new[] { true, false })
        {
            Call(art, "SetPixelMode", retro);
            using (var bitmap = new Bitmap(224, 192))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                foreach (bool mirror in new[] { false, true })
                {
                    for (int frame = 0; frame < count; frame++)
                    {
                        graphics.Clear(Color.Transparent);
                        Call(art, "Draw", graphics, frame, new Rectangle(0, 0, 224, 192), mirror, new PointF(.04f, .022f));
                    }
                }
            }
        }
        Call(art, "SetPixelMode", true);
        Console.WriteLine(count * 4 + " embedded frames drew in both modes and directions.");
    }

    private static void CheckQuietIdle()
    {
        Set(prefs, "AutoPlay", true);
        long start = ShowFrame("Idle", 0);
        Call(pet, "Touch", start);
        Point feet = Feet(pet);
        string[] quiet = { "Idle", "Blink", "Wink", "EarFlick", "Tilt", "TailIdle" };
        for (long now = start; now <= start + 30000; now += 50)
        {
            Call(pet, "AdvanceMotion", now);
            Call(pet, "RenderFrame", now);
            Check(Array.IndexOf(quiet, Motion) >= 0 && Feet(pet) == feet, "Quiet idle stays in place for thirty seconds.");
        }
        Set(prefs, "AutoPlay", false);
    }

    private static void CheckWalk(bool right)
    {
        Rectangle work = Screen.FromControl(pet).WorkingArea;
        pet.Location = new Point(work.Left + (work.Width - pet.Width) / 2, pet.Top);
        long start = Now();
        Check((bool)Call(pet, "StartWalk", start), "A walk starts when a full stride fits.");
        Set(pet, "facingRight", right);
        int left = pet.Left;
        Call(pet, "FinishMotion", start);
        Check(Motion == "Walk", "Standing completes before taking a step.");
        object clip = Field<object>(pet, "clip");
        int length = Field<int>(clip, "Count"), delay = Field<int>(clip, "FrameDelay");
        int travel = Field<int>(art, "WalkTravel");
        Set(pet, "strollEnd", (long)(2 * length * delay));
        for (int index = 0; index <= 2 * length; index++)
        {
            long time = start + index * delay;
            Call(pet, "AdvanceMotion", time);
            Call(pet, "RenderFrame", time);
            Check(pet.Left == left + (right ? 1 : -1) * (int)Math.Round(index * travel / (double)length),
                "Window position follows each displayed walk sample.");
        }
        Check(Motion == "SitDown", "The exact second stride leads into sitting.");
    }

    private static void CheckRead()
    {
        int open = Field<int>(art, "ReadOpen"), turn = Field<int>(art, "ReadTurn"), close = Field<int>(art, "ReadClose");
        foreach (int index in new[] { 4, open + 8, turn + 4, close + 8 })
        {
            long now = ShowFrame("Read", index);
            Call(pet, "Act", "Scratch", null);
            Set(pet, "pressedAt", now);
            Call(pet, "RegisterClick", new Point(pet.Left + 30, pet.Top + 80), now);
            Check(Motion == "ReturnToIdle", "Read responds to a valid click on the same tick.");
            int expected = index >= open && index < turn ? close : index;
            Check((int)Call(pet, "ClipFrame", now) == expected, "Read switches to its matching transition frame.");
            Check(Field<bool>(pet, "reversed") == (index < open), "Only the pickup reverses.");
            long finish = FinishAt;
            if (index > close)
                Check(finish - now <= 300, "A closing book can finish in at most three frames.");
            Call(pet, "CommitSingleClick");
            Call(pet, "AdvanceMotion", finish);
            Check(Motion == "Paw", "A confirmed single click acknowledges the user.");
            Call(pet, "AdvanceMotion", FinishAt);
            Check(Motion == "Scratch", "The queued menu request continues after acknowledgement.");
        }
    }

    private static void CheckDeparture()
    {
        foreach (int elapsed in new[] { 2600, 2650, 2690 })
        {
            long now = ShowFrame("Depart", 26);
            Set(pet, "began", now - elapsed);
            var canvas = Field<object>(pet, "canvas");
            var bitmap = Field<Bitmap>(canvas, "bitmap");
            Point point = SolidPoint(bitmap) + new Size(pet.Location);
            int before = Field<int>(pet, "previousFrame");
            Call(pet, "BeginPress", point);
            Check(Motion == "TurnBack" && Field<int>(pet, "previousFrame") == before,
                "A press reverses from the last visible departure frame.");
            now = Now();
            Call(pet, "EndPress", point, now);
            Check(Field<long>(pet, "clickDeadline") > now, "The timer holds the system double-click deadline.");
            Call(pet, "AdvanceMotion", now + (3000 - elapsed) + 5);
            Check(pet.Visible && Field<Timer>(pet, "timer").Enabled, "The old hiding deadline cannot stop input.");
            if (elapsed == 2650)
            {
                Set(pet, "pressedAt", now + 100);
                Call(pet, "RegisterClick", point, now + 120);
            }
            else
                Call(pet, "CommitSingleClick");
            Call(pet, "AdvanceMotion", FinishAt);
            Check(Motion == (elapsed == 2650 ? "Wag" : "Paw"), "Late clicks dispatch the intended response.");
        }
        ShowFrame("Depart", 29);
        Call(pet, "AdvanceMotion", FinishAt);
        Check(!pet.Visible && !Field<Timer>(pet, "timer").Enabled && Field<long>(pet, "clickDeadline") == 0,
            "Completing departure hides and clears pending clicks.");
        Call(pet, "ShowPet");
        Check(pet.Visible && Motion == "Arrive" && Field<Timer>(pet, "timer").Enabled,
            "Recall starts the independent arrival clip and restarts the timer.");
        Call(pet, "AdvanceMotion", FinishAt);
        Check(Motion == "Idle", "Recall finishes without replaying earlier clicks.");
        Console.WriteLine("Late single/double clicks, timed book exits and recall passed.");
    }

    private static void CheckDpiAndNap()
    {
        Call(pet, "ApplyDpi", 144, pet.Bounds);
        Check(Field<Rectangle>(pet, "sprite").Width == 112, "Retro scale stays integral at 144 dpi.");
        Call(pet, "TogglePixelMode");
        Check(Field<Rectangle>(pet, "sprite").Width == 227, "Smooth mode uses 135% and 144 dpi.");
        Call(pet, "TogglePixelMode");
        Call(pet, "ApplyDpi", 96, pet.Bounds);
        Call(pet, "ToggleClassicIdle");
        Call(pet, "ToggleAutoNap");
        Check(Field<bool>(prefs, "ClassicIdle") && Field<bool>(prefs, "AutoNap") && !Field<bool>(prefs, "AutoPlay"),
            "Classic idle and automatic napping are separate preferences.");
        long now = ShowFrame("Idle", 0);
        Set(pet, "lastActive", now - 241000);
        Call(pet, "StartIdleAction", now);
        Check(Motion == "Settle", "Automatic napping works with idle performances disabled.");
    }

    private static Point SolidPoint(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).A >= 104)
                    return new Point(x, y);
        throw new InvalidOperationException("The late departure has no input pixels.");
    }

    private static Point Feet(Form window)
    {
        Rectangle sprite = Field<Rectangle>(window, "sprite");
        return new Point(window.Left + sprite.Left + sprite.Width / 2, window.Top + Field<int>(window, "groundOffset"));
    }

    private static long ShowFrame(string name, int index)
    {
        Set(pet, "clickDeadline", 0L);
        Set(pet, "clickRequest", null);
        Set(pet, "menuRequest", null);
        long now = Now();
        object clip = Call(art, "GetClip", name);
        Call(pet, "Begin", name, now - index * Field<int>(clip, "FrameDelay"));
        Call(pet, "RenderFrame", now);
        return now;
    }

    private static long Now() { return Field<Stopwatch>(pet, "clock").ElapsedMilliseconds; }
    private static string Motion { get { return Field<string>(pet, "motion"); } }
    private static long FinishAt
    {
        get { return Field<long>(pet, "began") + Field<int>(Field<object>(pet, "clip"), "Count") * Field<int>(pet, "frameDelay"); }
    }

    private static object Call(object target, string method, params object[] args)
    {
        return target.GetType().GetMethod(method, Members).Invoke(target, args);
    }

    private static T Field<T>(object target, string name) { return (T)target.GetType().GetField(name, Members).GetValue(target); }
    private static void Set(object target, string name, object value) { target.GetType().GetField(name, Members).SetValue(target, value); }
    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, uint flags, uint access, IntPtr security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string windowClass, string title);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedPointer, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string file, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint status);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint status);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
