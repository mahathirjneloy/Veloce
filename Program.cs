using System;
using System.Threading;
using System.Windows.Forms;

namespace Veloce
{
    internal static class Program
    {
        // Main entry point for Veloce Browser
        [STAThread]
        private static void Main()
        {
            try
            {
                // Catch unhandled UI thread exceptions so the browser never crashes
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += new ThreadExceptionEventHandler(OnThreadException);
                AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(OnUnhandledException);

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // Launch the main browser window
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Veloce encountered a startup error:\n\n" + ex.Message,
                    "Veloce Browser",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            try
            {
                if (Application.OpenForms.Count > 0)
                {
                    MainForm main = Application.OpenForms[0] as MainForm;
                    if (main != null && e.Exception != null)
                    {
                        main.ShowStatusMessage("Error: " + e.Exception.Message);
                    }
                }
            }
            catch
            {
                // Swallow secondary logging errors to prevent crashes
            }
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                Exception ex = e.ExceptionObject as Exception;
                if (ex != null && Application.OpenForms.Count > 0)
                {
                    MainForm main = Application.OpenForms[0] as MainForm;
                    if (main != null)
                    {
                        main.ShowStatusMessage("Error: " + ex.Message);
                    }
                }
            }
            catch
            {
                // Swallow secondary logging errors to prevent crashes
            }
        }
    }
}
