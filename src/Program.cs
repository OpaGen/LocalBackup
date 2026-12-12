using System;
using System.IO;
using System.Runtime.Versioning;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace LocalBackup
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            EnableLongPaths();
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalBackup");
            var profiles = new ProfileStore(data);
            if (args.Length != 0)
            {
                try { return profiles.RunScheduled(args); }
                catch { return 3; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(profiles));
            return 0;
        }

        internal static void EnableLongPaths()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        }
    }
}
