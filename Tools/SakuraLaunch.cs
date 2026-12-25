using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

// Start Unity as a normal child process, without Explorer's shortcut startup state.
internal static class SakuraLaunch
{
#if VTuber
    const string Product = "Sakura VTuber";
#else
    const string Product = "Sakura Companion";
#endif

    [STAThread]
    private static int Main()
    {
        try
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string player = Path.Combine(root, Product + ".exe");
            string data = Path.Combine(root, Product + "_Data");
            if (!File.Exists(player) || !File.Exists(Path.Combine(root, "UnityPlayer.dll")) ||
                !File.Exists(Path.Combine(data, "Managed", "Sakura.Runtime.dll")))
                throw new InvalidDataException("A required Sakura program file is missing.");
            string[] info = File.ReadAllLines(Path.Combine(data, "app.info"));
            string boot = File.ReadAllText(Path.Combine(data, "boot.config"));
            if (info.Length != 2 || info[0] != "Soul of Swords" || info[1] != Product ||
                !boot.Contains("build-guid=") || boot.IndexOf((char)0) >= 0)
                throw new InvalidDataException("The Unity startup files are damaged or belong to another edition.");
            using (Process child = Process.Start(new ProcessStartInfo(player) {
                WorkingDirectory = root, UseShellExecute = false
            }))
            {
                if (child.WaitForExit(2500) && child.ExitCode != 0)
                    throw new InvalidOperationException(Product + " closed during startup (code " + child.ExitCode + ").");
            }
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message + Environment.NewLine + "Run the latest " + Product +
                " installer again in this folder to repair the app.", Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
