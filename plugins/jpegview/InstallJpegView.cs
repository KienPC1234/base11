using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using Base11.PluginSdk;

namespace Base11.Plugin.JpegView
{
    internal sealed class InstallJpegViewPlugin : Base11Plugin
    {
        private const string ProgId = "Base11.JPEGView";
        private static readonly string[] Extensions =
        {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".dib",
            ".gif", ".webp", ".tif", ".tiff", ".ico", ".tga", ".qoi",
            ".avif", ".heic", ".heif", ".jxl", ".psd", ".wdp", ".jxr"
        };

        public override int OnSpecialize(PluginContext ctx)
        {
            string msiPath = ctx.PluginFile("JPEGView64.msi");
            if (!File.Exists(msiPath))
            {
                ctx.Log.Error("JPEGView MSI missing: " + msiPath);
                return 1;
            }

            PluginProcResult msiRes = ctx.Run("msiexec.exe", string.Format("/i \"{0}\" /qn /norestart ALLUSERS=1", msiPath));
            if (msiRes.ExitCode != 0 && msiRes.ExitCode != 3010)
            {
                ctx.Log.Error("JPEGView MSI install failed (exit " + msiRes.ExitCode + ").");
                return msiRes.ExitCode;
            }
            ctx.Log.Ok("Installed JPEGView x64 (exit " + msiRes.ExitCode + ").");

            string exePath = FindInstalledExe();
            if (string.IsNullOrEmpty(exePath))
            {
                ctx.Log.Error("JPEGView.exe not found after MSI installation.");
                return 1;
            }

            RegisterFileAssociations(ctx, exePath);
            ImportDefaultAssociationsXml(ctx, Path.GetDirectoryName(exePath));
            return 0;
        }

        public override int OnVerify(PluginContext ctx)
        {
            string exePath = FindInstalledExe();
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                ctx.Log.Ok("Verified JPEGView installed at " + exePath);
            else
                ctx.Log.Warn("JPEGView.exe not found during verification.");

            string cmd = ctx.GetRegString(Registry.LocalMachine, @"SOFTWARE\Classes\" + ProgId + @"\shell\open\command", "");
            if (!string.IsNullOrWhiteSpace(cmd))
                ctx.Log.Ok("Verified ProgID " + ProgId + " registered for " + Extensions.Length + " image extensions.");
            else
                ctx.Log.Warn("ProgID " + ProgId + " command key missing.");

            return 0;
        }

        private static string FindInstalledExe()
        {
            string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
            string[] direct =
            {
                Path.Combine(pf64, @"JPEGView\JPEGView.exe"),
                Path.Combine(pf64, @"JPEGView64\JPEGView.exe"),
                Path.Combine(pf86, @"JPEGView\JPEGView.exe")
            };
            foreach (string p in direct)
            {
                if (File.Exists(p)) return p;
            }
            foreach (string root in new[] { pf64, pf86 })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string dir in Directory.GetDirectories(root, "*JPEGView*"))
                    {
                        string[] hits = Directory.GetFiles(dir, "JPEGView.exe", SearchOption.AllDirectories);
                        if (hits.Length > 0) return hits[0];
                    }
                }
                catch { }
            }
            return null;
        }

        private static void RegisterFileAssociations(PluginContext ctx, string exePath)
        {
            ctx.SetRegString(Registry.LocalMachine, @"SOFTWARE\Classes\" + ProgId, "", "JPEGView Image");
            ctx.SetRegString(Registry.LocalMachine, @"SOFTWARE\Classes\" + ProgId + @"\DefaultIcon", "", "\"" + exePath + "\",0");
            ctx.SetRegString(Registry.LocalMachine, @"SOFTWARE\Classes\" + ProgId + @"\shell\open\command", "", "\"" + exePath + "\" \"%1\"");

            const string capKey = @"SOFTWARE\Clients\Media\JPEGView\Capabilities";
            ctx.SetRegString(Registry.LocalMachine, capKey, "ApplicationName", "JPEGView");
            ctx.SetRegString(Registry.LocalMachine, capKey, "ApplicationDescription", "Fast lightweight image viewer");
            ctx.SetRegString(Registry.LocalMachine, @"SOFTWARE\RegisteredApplications", "JPEGView", capKey);

            foreach (string ext in Extensions)
            {
                ctx.SetRegString(Registry.LocalMachine, capKey + @"\FileAssociations", ext, ProgId);
                ctx.SetRegString(Registry.LocalMachine, @"SOFTWARE\Classes\" + ext + @"\OpenWithProgids", ProgId, "");
            }
        }

        private static void ImportDefaultAssociationsXml(PluginContext ctx, string installDir)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<DefaultAssociations>");
            foreach (string ext in Extensions)
            {
                sb.AppendFormat("  <Association Identifier=\"{0}\" ProgId=\"{1}\" ApplicationName=\"JPEGView\" />\r\n", ext, ProgId);
            }
            sb.AppendLine("</DefaultAssociations>");

            string xmlPath = Path.Combine(installDir, "base11-associations.xml");
            File.WriteAllText(xmlPath, sb.ToString(), new UTF8Encoding(false));

            PluginProcResult dismRes = ctx.Run("dism.exe", string.Format("/Online /Import-DefaultAppAssociations:\"{0}\"", xmlPath), 60000);
            if (dismRes.ExitCode == 0)
                ctx.Log.Ok("Imported default image associations for JPEGView (" + Extensions.Length + " extensions).");
            else
                ctx.Log.Warn("DISM Import-DefaultAppAssociations exited " + dismRes.ExitCode);
        }

        private static int Main(string[] args)
        {
            return PluginRunner.Run(new InstallJpegViewPlugin(), args);
        }
    }
}
