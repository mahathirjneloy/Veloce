using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Veloce
{
    internal static class Program
    {
        // Main entry point (supports command-line file paths or URLs)
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += new ThreadExceptionEventHandler(OnThreadException);
                AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(OnUnhandledException);

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // Must happen before anything touches WebView2
                PortableFiles.Prepare();

                string startupArg = null;
                if (args != null && args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
                {
                    startupArg = args[0].Trim();
                }

                RunBrowser(startupArg);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Veloce encountered a startup error:\n\n" + ex.Message +
                    "\n\nIf you just updated, close all Veloce windows and try again.",
                    "Veloce Browser",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        // Kept separate so the WebView2 DLLs are only loaded after they have been unpacked
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunBrowser(string startupArg)
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(PortableFiles.Folder);
            Application.Run(new MainForm(false, startupArg, null));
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
            }
        }
    }
}
