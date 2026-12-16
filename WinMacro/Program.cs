using System;
using System.Windows.Forms;

namespace WinMacro
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            // Physical pixel coordinates, so recorded positions match playback on scaled displays.
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
