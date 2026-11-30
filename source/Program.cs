using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Rover Desktop Pet")]
[assembly: AssemblyDescription("XP-inspired golden puppy for the Windows desktop")]
[assembly: AssemblyProduct("Rover 桌宠")]
[assembly: AssemblyVersion("1.10.0.0")]
[assembly: AssemblyFileVersion("1.10.0.0")]

namespace RoverPet
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\RoverDesktopPet.50BCE58E", out first))
            {
                if (!first)
                {
                    var previous = Native.FindWindow(null, PetWindow.WindowTitle);
                    if (previous != IntPtr.Zero)
                        Native.PostMessage(previous, Native.ShowPetMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                var options = new Preferences();
                using (var art = new Artwork(options.RetroPixels))
                using (var pet = new PetWindow(art, options))
                {
                    ThreadExceptionEventHandler recover = delegate(object sender, ThreadExceptionEventArgs error)
                    {
                        Trace.TraceError("Rover UI: {0}", error.Exception);
                        pet.InvalidatePresentation();
                    };
                    Application.ThreadException += recover;
                    try { Application.Run(pet); }
                    finally { Application.ThreadException -= recover; }
                }
            }
        }
    }
}
