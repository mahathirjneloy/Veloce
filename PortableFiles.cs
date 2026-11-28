using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace Veloce
{
    // Unpacks the files stored inside Veloce.exe into Data\app next to the exe.
    // This class must not use any WebView2 types, because it runs before those DLLs are available.
    internal static class PortableFiles
    {
        public static readonly string Folder =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "app");

        public static void Prepare()
        {
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;

            Assembly exe = Assembly.GetExecutingAssembly();
            string buildId = exe.ManifestModule.ModuleVersionId.ToString();
            string stampFile = Path.Combine(Folder, "build.txt");

            // Already unpacked by this exact build
            if (File.Exists(stampFile) && File.ReadAllText(stampFile) == buildId)
            {
                return;
            }

            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, true);
            }
            Directory.CreateDirectory(Folder);

            Extract(exe, "Microsoft.Web.WebView2.Core.dll");
            Extract(exe, "Microsoft.Web.WebView2.WinForms.dll");
            Extract(exe, "WebView2Loader.dll");
            Extract(exe, "payload.zip");

            string zip = Path.Combine(Folder, "payload.zip");
            ZipFile.ExtractToDirectory(zip, Folder);
            File.Delete(zip);

            // Written last, so an interrupted unpack is repeated next time
            File.WriteAllText(stampFile, buildId);
        }

        private static void Extract(Assembly exe, string name)
        {
            using (Stream source = exe.GetManifestResourceStream(name))
            {
                if (source == null)
                {
                    throw new FileNotFoundException("Missing from Veloce.exe: " + name);
                }
                using (FileStream target = File.Create(Path.Combine(Folder, name)))
                {
                    source.CopyTo(target);
                }
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string path = Path.Combine(Folder, new AssemblyName(args.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}
