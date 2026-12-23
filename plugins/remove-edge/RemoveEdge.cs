using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Base11.PluginSdk;

namespace Base11.Plugin.RemoveEdge
{
    internal sealed class RemoveEdgePlugin : Base11Plugin
    {
        private const string WebView2Guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        public override int OnOffline(PluginContext ctx)
        {
            string policyFile = ctx.MountPath(@"Windows\System32\IntegratedServicesRegionPolicySet.json");
            bool changed = ctx.PatchProtectedFile(policyFile, json => Regex.Replace(
                json,
                @"(\""guid\""\s*:\s*\""\{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6\}\""[\s\S]{0,200}?\""defaultState\""\s*:\s*)\""disabled\""",
                "$1\"enabled\"",
                RegexOptions.IgnoreCase));

            if (changed) ctx.Log.Ok("Enabled offline Edge DMA uninstall policy.");
            return 0;
        }

        public override int OnSpecialize(PluginContext ctx)
        {
            string edgeBat = ctx.PluginFile("Edge.bat");
            if (!File.Exists(edgeBat))
            {
                ctx.Log.Error("Companion script Edge.bat missing in " + ctx.PluginDir);
                return 1;
            }

            string batArgs = ctx.Args.Length > 0 ? string.Join(" ", ctx.Args) : "-auto";
            PluginProcResult res = ctx.Run("cmd.exe", string.Format("/c \"\"{0}\" {1}\"", edgeBat, batArgs));
            if (res.ExitCode != 0)
            {
                ctx.Log.Warn("Edge.bat exited with code " + res.ExitCode);
            }

            ConfigureCleanTaskbarLayout(ctx);
            return res.ExitCode;
        }

        public override int OnVerify(PluginContext ctx)
        {
            ctx.AssertFileAbsent(
                @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe",
                "Verified Microsoft Edge browser removed by plugin.",
                "msedge.exe still exists after Edge.bat.");

            bool wvFile = ctx.PathExists(@"%ProgramFiles(x86)%\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe")
                       || ctx.PathExists(@"%ProgramFiles%\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe");
            bool wvReg = !string.IsNullOrWhiteSpace(ctx.GetRegString(
                Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + WebView2Guid, "pv"));

            if (wvFile || wvReg)
                ctx.Log.Ok("Verified Microsoft Edge WebView2 Runtime is intact.");
            else
                ctx.Log.Warn("Microsoft Edge WebView2 Runtime not detected.");

            return 0;
        }

        private static void ConfigureCleanTaskbarLayout(PluginContext ctx)
        {
            try
            {
                string shellDir = @"C:\Users\Default\AppData\Local\Microsoft\Windows\Shell";
                Directory.CreateDirectory(shellDir);
                string layoutXml =
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                    "<LayoutModificationTemplate\r\n" +
                    "    xmlns=\"http://schemas.microsoft.com/Start/2014/LayoutModification\"\r\n" +
                    "    xmlns:defaultlayout=\"http://schemas.microsoft.com/Start/2014/FullDefaultLayout\"\r\n" +
                    "    xmlns:start=\"http://schemas.microsoft.com/Start/2014/StartLayout\"\r\n" +
                    "    xmlns:taskbar=\"http://schemas.microsoft.com/Start/2014/TaskbarLayout\"\r\n" +
                    "    Version=\"1\">\r\n" +
                    "  <CustomTaskbarLayoutCollection PinListPlacement=\"Replace\">\r\n" +
                    "    <defaultlayout:TaskbarLayout>\r\n" +
                    "      <taskbar:TaskbarPinList>\r\n" +
                    "        <taskbar:DesktopApp DesktopApplicationID=\"Microsoft.Windows.Explorer\" />\r\n" +
                    "      </taskbar:TaskbarPinList>\r\n" +
                    "    </defaultlayout:TaskbarLayout>\r\n" +
                    "  </CustomTaskbarLayoutCollection>\r\n" +
                    "</LayoutModificationTemplate>\r\n";
                File.WriteAllText(Path.Combine(shellDir, "LayoutModification.xml"), layoutXml, new UTF8Encoding(false));
                ctx.Log.Ok("Configured clean default taskbar layout (Edge unpinned for new users).");
            }
            catch (Exception ex)
            {
                ctx.Log.Warn("Could not write LayoutModification.xml: " + ex.Message);
            }
        }

        private static int Main(string[] args)
        {
            return PluginRunner.Run(new RemoveEdgePlugin(), args);
        }
    }
}
