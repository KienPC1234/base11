using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Base11.Common;

namespace Base11.Provisioner
{
    internal static class Program
    {
        private const string BaseDir = @"C:\Base11";
        private const string UltimatePerfTemplateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        private const string HighPerfTemplateGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
        private const string EdgeBrowserGuid = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";
        private const string WebView2Guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus sps);

        private static int Main(string[] args)
        {
            string logPath = Path.Combine(BaseDir, "setup-complete.log");
            string sentinelPath = Path.Combine(BaseDir, ".setup-complete.done");
            string packagesPath = Path.Combine(BaseDir, "packages.json");
            string installersDir = Path.Combine(BaseDir, "installers");
            string donePath = Path.Combine(BaseDir, "offline-done.json");

            var log = new FileLogger(logPath);

            if (File.Exists(sentinelPath))
            {
                log.Write("SKIP", "Provisioning already completed (sentinel exists).");
                return 0;
            }

            log.Write("INFO", "=== Starting Base11Provisioner (native .NET winexe) ===");
            int criticalFailures = 0;

            try
            {
                PackagesManifest manifest = null;
                try
                {
                    manifest = JsonHelper.Load<PackagesManifest>(packagesPath);
                }
                catch (Exception ex)
                {
                    criticalFailures++;
                    log.Write("ERROR", "Failed to parse packages.json: " + ex.Message);
                }

                ConfigurePowerPlans(log);
                DisableTelemetryTasks(manifest, log);

                string pluginsDir = Path.Combine(BaseDir, "plugins");
                int pluginFailures;
                bool edgeHandledByPlugin = RunPlugins(pluginsDir, manifest, log, out pluginFailures);
                criticalFailures += pluginFailures;

                if (!edgeHandledByPlugin)
                {
                    RemoveEdgeBrowser(log);
                }
                else
                {
                    string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
                    string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    string msedgeExe = Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe");
                    if (!File.Exists(msedgeExe)) log.Write("OK", "Verified Microsoft Edge browser removed by plugin.");
                    else log.Write("WARN", "msedge.exe still exists after remove-edge plugin.");
                    if (IsWebView2Intact(pf86, pf64)) log.Write("OK", "Verified Microsoft Edge WebView2 Runtime is intact.");
                    else log.Write("WARN", "Microsoft Edge WebView2 Runtime not detected.");
                    ConfigureCleanTaskbarLayout(log);
                }

                int installerFailures;
                List<string> doneIds = InstallOfflinePackages(installersDir, manifest, log, out installerFailures);
                criticalFailures += installerFailures;

                try
                {
                    JsonHelper.Save(donePath, doneIds);
                }
                catch (Exception ex)
                {
                    log.Write("WARN", "Failed to write offline-done.json: " + ex.Message);
                }

                CreateDesktopLauncher(log);

                if (criticalFailures == 0)
                {
                    try
                    {
                        File.WriteAllText(sentinelPath, DateTime.UtcNow.ToString("o"), Encoding.ASCII);
                        log.Write("INFO", "=== Base11Provisioner finished cleanly (0 critical failures) ===");
                    }
                    catch (Exception ex)
                    {
                        log.Write("WARN", "Failed to write sentinel file: " + ex.Message);
                    }
                    return 0;
                }

                log.Write("WARN", string.Format("=== Base11Provisioner finished with {0} critical failure(s); sentinel NOT written ===", criticalFailures));
                return 1;
            }
            catch (Exception fatal)
            {
                log.Write("ERROR", "Unhandled exception in Base11Provisioner: " + fatal.ToString());
                return 1;
            }
        }

        private static bool HasBattery()
        {
            SystemPowerStatus status;
            if (!GetSystemPowerStatus(out status))
            {
                return false;
            }
            return status.BatteryFlag != 128 && status.BatteryFlag != 255;
        }

        private static string FindExistingSchemeByFriendlyResource(string resourceIdToken, string fallbackTemplateGuid)
        {
            // Locale-independent lookup via PowerSchemes registry FriendlyName resource ID (e.g. ",-18" / ",-20") or exact GUID
            try
            {
                using (RegistryKey schemes = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes", false))
                {
                    if (schemes == null) return null;
                    foreach (string sub in schemes.GetSubKeyNames())
                    {
                        if (sub.Equals(fallbackTemplateGuid, StringComparison.OrdinalIgnoreCase))
                        {
                            return sub;
                        }
                        using (RegistryKey sk = schemes.OpenSubKey(sub, false))
                        {
                            if (sk == null) continue;
                            string friendly = Convert.ToString(sk.GetValue("FriendlyName") ?? string.Empty);
                            if (!string.IsNullOrEmpty(resourceIdToken) &&
                                friendly.IndexOf(resourceIdToken, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return sub;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static void ConfigurePowerPlans(FileLogger log)
        {
            try
            {
                // Locale-independent lookup: Ultimate Performance uses powrprof.dll,-18; High Performance uses powrprof.dll,-20 / template GUID
                string ultimateGuid = FindExistingSchemeByFriendlyResource("powrprof.dll,-18", UltimatePerfTemplateGuid);
                if (string.IsNullOrEmpty(ultimateGuid))
                {
                    ProcessResult dup = ProcessHelper.Run("powercfg.exe", "/duplicatescheme " + UltimatePerfTemplateGuid, 30000);
                    ultimateGuid = ExtractFirstGuid(dup.StdOut);
                    if (!string.IsNullOrEmpty(ultimateGuid))
                    {
                        log.Write("OK", "Unlocked Ultimate Performance (" + ultimateGuid + ").");
                    }
                    else
                    {
                        log.Write("WARN", "Could not duplicate Ultimate Performance scheme (exit " + dup.ExitCode + ").");
                    }
                }

                string highPerfGuid = FindExistingSchemeByFriendlyResource("powrprof.dll,-20", HighPerfTemplateGuid);
                if (string.IsNullOrEmpty(highPerfGuid))
                {
                    ProcessResult dup = ProcessHelper.Run("powercfg.exe", "/duplicatescheme " + HighPerfTemplateGuid, 30000);
                    highPerfGuid = ExtractFirstGuid(dup.StdOut);
                    if (!string.IsNullOrEmpty(highPerfGuid))
                    {
                        log.Write("OK", "Unlocked High Performance (" + highPerfGuid + ").");
                    }
                }

                string[][] hiddenAttrs =
                {
                    new[] { "54533251-82be-4824-96c1-47b60b740d00", "be337238-0d82-4146-a960-4f3749d470c7" },
                    new[] { "501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5" },
                    new[] { "54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964c" }
                };
                foreach (string[] attr in hiddenAttrs)
                {
                    ProcessHelper.Run("powercfg.exe", string.Format("-attributes {0} {1} -ATTRIB_HIDE", attr[0], attr[1]), 15000);
                }

                if (HasBattery())
                {
                    ProcessHelper.Run("powercfg.exe", "/setactive " + BalancedGuid, 15000);
                    log.Write("OK", "Battery detected: active plan = Balanced (Ultimate/High unlocked).");
                }
                else if (!string.IsNullOrEmpty(ultimateGuid))
                {
                    ProcessHelper.Run("powercfg.exe", "/setactive " + ultimateGuid, 15000);
                    log.Write("OK", "Desktop/VM detected: active plan = Ultimate Performance (" + ultimateGuid + ").");
                }
                else if (!string.IsNullOrEmpty(highPerfGuid))
                {
                    ProcessHelper.Run("powercfg.exe", "/setactive " + highPerfGuid, 15000);
                    log.Write("OK", "Desktop/VM detected: active plan = High Performance (" + highPerfGuid + ").");
                }
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Power plan configuration error: " + ex.Message);
            }
        }

        private static string ExtractFirstGuid(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            Match match = Regex.Match(output, @"([0-9a-fA-F-]{36})");
            return match.Success ? match.Groups[1].Value : null;
        }

        private static void DisableTelemetryTasks(PackagesManifest manifest, FileLogger log)
        {
            if (manifest == null || manifest.DisableScheduledTasks == null || manifest.DisableScheduledTasks.Count == 0)
            {
                return;
            }

            int disabled = 0;
            int skipped = 0;
            foreach (string taskPath in manifest.DisableScheduledTasks)
            {
                if (string.IsNullOrWhiteSpace(taskPath)) continue;
                try
                {
                    ProcessResult res = ProcessHelper.Run("schtasks.exe", string.Format("/Change /TN \"{0}\" /DISABLE", taskPath.Trim()), 15000);
                    if (res.ExitCode == 0) disabled++;
                    else skipped++;
                }
                catch (Exception ex)
                {
                    skipped++;
                    log.Write("WARN", string.Format("Failed disabling task '{0}': {1}", taskPath, ex.Message));
                }
            }
            log.Write("OK", string.Format("Telemetry scheduled tasks disabled={0}, skipped={1}.", disabled, skipped));
        }

        private static void UnlockEdgeRegionPolicy(FileLogger log)
        {
            string policyFile = @"C:\Windows\System32\IntegratedServicesRegionPolicySet.json";
            if (!File.Exists(policyFile)) return;

            string aclBackup = Path.Combine(Path.GetTempPath(), "base11_region_policy.acl");
            bool tookOwnership = false;
            try
            {
                // 1. Save original ACL before modifying
                if (File.Exists(aclBackup)) File.Delete(aclBackup);
                ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /save \"{1}\" /Q", policyFile, aclBackup), 15000);

                // 2. Grant Administrators temporary write access
                ProcessResult ownRes = ProcessHelper.Run("takeown.exe", string.Format("/F \"{0}\" /A", policyFile), 15000);
                ProcessResult aclRes = ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /grant *S-1-5-32-544:F /Q", policyFile), 15000);
                tookOwnership = (ownRes.ExitCode == 0 || aclRes.ExitCode == 0);

                string json = File.ReadAllText(policyFile, Encoding.UTF8);
                string updated = Regex.Replace(
                    json,
                    @"(\""guid\""\s*:\s*\""\{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6\}\""[\s\S]{0,200}?\""defaultState\""\s*:\s*)\""disabled\""",
                    "$1\"enabled\"",
                    RegexOptions.IgnoreCase);

                if (!string.Equals(json, updated, StringComparison.Ordinal))
                {
                    File.WriteAllText(policyFile, updated, new UTF8Encoding(false));
                    log.Write("OK", "Enabled native 'Edge is uninstallable' policy in IntegratedServicesRegionPolicySet.json.");
                }
                else
                {
                    log.Write("INFO", "IntegratedServicesRegionPolicySet.json already enabled or pattern unchanged.");
                }
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Could not patch IntegratedServicesRegionPolicySet.json: " + ex.Message);
            }
            finally
            {
                // 3. Always restore TrustedInstaller ownership & original ACL
                if (tookOwnership)
                {
                    try
                    {
                        ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /setowner \"NT SERVICE\\TrustedInstaller\" /Q", policyFile), 15000);
                        if (File.Exists(aclBackup))
                        {
                            ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /restore \"{1}\" /Q", Path.GetDirectoryName(policyFile), aclBackup), 15000);
                        }
                        log.Write("OK", "Restored TrustedInstaller ownership and original ACL on IntegratedServicesRegionPolicySet.json.");
                    }
                    catch (Exception ex)
                    {
                        log.Write("WARN", "Could not restore ACL on IntegratedServicesRegionPolicySet.json: " + ex.Message);
                    }
                }
                if (File.Exists(aclBackup))
                {
                    try { File.Delete(aclBackup); } catch { }
                }
            }
        }

        private static bool IsWebView2Intact(string pf86, string pf64)
        {
            string[] wvPaths =
            {
                Path.Combine(pf86, @"Microsoft\EdgeWebView\Application"),
                Path.Combine(pf64, @"Microsoft\EdgeWebView\Application")
            };
            foreach (string dir in wvPaths)
            {
                if (Directory.Exists(dir) && Directory.GetFiles(dir, "msedgewebview2.exe", SearchOption.AllDirectories).Length > 0)
                {
                    return true;
                }
            }
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + WebView2Guid, false))
            {
                return key != null && !string.IsNullOrWhiteSpace(Convert.ToString(key.GetValue("pv") ?? string.Empty));
            }
        }

        private static void RemoveEdgeBrowser(FileLogger log)
        {
            string[] swRoots = { @"SOFTWARE", @"SOFTWARE\WOW6432Node", @"SOFTWARE\Policies", @"SOFTWARE\WOW6432Node\Policies" };
            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (string.IsNullOrWhiteSpace(pf86)) pf86 = @"C:\Program Files (x86)";
            string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            try
            {
                // 1. Enable native DMA Edge uninstall policy and restore original system ACL immediately
                UnlockEdgeRegionPolicy(log);

                // 2. Stop running Edge browser processes only (never touch msedgewebview2)
                ProcessHelper.Run("taskkill.exe", "/F /IM msedge.exe /T", 10000);

                // 3. Clear Win32 Uninstall blocks + EdgeUpdateDev locks across 64-bit & WOW6432Node
                foreach (string sw in swRoots)
                {
                    try
                    {
                        using (RegistryKey uninst = Registry.LocalMachine.OpenSubKey(sw + @"\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge", true))
                        {
                            if (uninst != null)
                            {
                                uninst.DeleteValue("NoRemove", false);
                                uninst.DeleteValue("NoModify", false);
                                uninst.DeleteValue("NoRepair", false);
                                uninst.SetValue("ForceRemove", 1, RegistryValueKind.DWord);
                                uninst.SetValue("Delete", 1, RegistryValueKind.DWord);
                            }
                        }
                        using (RegistryKey eu = Registry.LocalMachine.OpenSubKey(sw + @"\Microsoft\EdgeUpdate", true))
                        {
                            if (eu != null)
                            {
                                eu.DeleteValue("DoNotUpdateToEdgeWithChromium", false);
                                eu.DeleteValue("InstallDefault", false);
                                eu.DeleteValue("Install" + EdgeBrowserGuid, false);
                            }
                        }
                        using (RegistryKey cs = Registry.LocalMachine.OpenSubKey(sw + @"\Microsoft\EdgeUpdate\ClientState\" + EdgeBrowserGuid, true))
                        {
                            if (cs != null) cs.DeleteValue("experiment_control_labels", false);
                        }
                        using (RegistryKey devKey = Registry.LocalMachine.CreateSubKey(sw + @"\Microsoft\EdgeUpdateDev"))
                        {
                            if (devKey != null)
                            {
                                devKey.SetValue("AllowUninstall", 1, RegistryValueKind.DWord);
                                devKey.SetValue("CanContinueWithMissingUpdate", 1, RegistryValueKind.DWord);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Write("WARN", string.Format("Edge pre-uninstall registry prep ({0}): {1}", sw, ex.Message));
                    }
                }

                // 4. Temporarily set EEA DeviceRegion/Geo ONLY while official Edge setup.exe runs, then restore original values in finally
                object origDeviceRegion = null;
                bool hadDeviceRegion = false;
                string origDefName = null, origDefNation = null, origCurName = null, origCurNation = null;

                try
                {
                    using (RegistryKey dr = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion"))
                    {
                        if (dr != null)
                        {
                            origDeviceRegion = dr.GetValue("DeviceRegion");
                            hadDeviceRegion = (origDeviceRegion != null);
                            dr.SetValue("DeviceRegion", 94, RegistryValueKind.DWord); // Germany (EEA)
                        }
                    }
                    using (RegistryKey defGeo = Registry.Users.CreateSubKey(@".DEFAULT\Control Panel\International\Geo"))
                    {
                        if (defGeo != null)
                        {
                            origDefName = Convert.ToString(defGeo.GetValue("Name") ?? string.Empty);
                            origDefNation = Convert.ToString(defGeo.GetValue("Nation") ?? string.Empty);
                            defGeo.SetValue("Name", "DE", RegistryValueKind.String);
                            defGeo.SetValue("Nation", "94", RegistryValueKind.String);
                        }
                    }
                    using (RegistryKey curGeo = Registry.CurrentUser.CreateSubKey(@"Control Panel\International\Geo"))
                    {
                        if (curGeo != null)
                        {
                            origCurName = Convert.ToString(curGeo.GetValue("Name") ?? string.Empty);
                            origCurNation = Convert.ToString(curGeo.GetValue("Nation") ?? string.Empty);
                            curGeo.SetValue("Name", "DE", RegistryValueKind.String);
                            curGeo.SetValue("Nation", "94", RegistryValueKind.String);
                        }
                    }

                    var searchDirs = new[] { Path.Combine(pf86, "Microsoft"), Path.Combine(pf64, "Microsoft") }
                        .Where(Directory.Exists)
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                    var setups = new List<string>();
                    foreach (string root in searchDirs)
                    {
                        foreach (string sub in new[] { "Edge", "EdgeCore" })
                        {
                            string dir = Path.Combine(root, sub);
                            if (!Directory.Exists(dir)) continue;
                            try
                            {
                                setups.AddRange(Directory.GetFiles(dir, "setup.exe", SearchOption.AllDirectories)
                                    .Where(p => p.IndexOf("EdgeWebView", StringComparison.OrdinalIgnoreCase) < 0));
                            }
                            catch (Exception ex)
                            {
                                log.Write("WARN", "Error scanning " + dir + ": " + ex.Message);
                            }
                        }
                    }

                    foreach (string setupExe in setups.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!File.Exists(setupExe)) continue;
                        ProcessResult res = ProcessHelper.Run(setupExe, "--uninstall --msedge --system-level --verbose-logging --force-uninstall", 180000);
                        log.Write("INFO", string.Format("Edge uninstaller ({0}) exited {1}.", setupExe, res.ExitCode));
                    }
                }
                finally
                {
                    try
                    {
                        using (RegistryKey dr = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion", true))
                        {
                            if (dr != null)
                            {
                                if (hadDeviceRegion) dr.SetValue("DeviceRegion", origDeviceRegion, RegistryValueKind.DWord);
                                else dr.DeleteValue("DeviceRegion", false);
                            }
                        }
                        using (RegistryKey defGeo = Registry.Users.OpenSubKey(@".DEFAULT\Control Panel\International\Geo", true))
                        {
                            if (defGeo != null)
                            {
                                if (!string.IsNullOrEmpty(origDefName)) defGeo.SetValue("Name", origDefName, RegistryValueKind.String);
                                if (!string.IsNullOrEmpty(origDefNation)) defGeo.SetValue("Nation", origDefNation, RegistryValueKind.String);
                            }
                        }
                        using (RegistryKey curGeo = Registry.CurrentUser.OpenSubKey(@"Control Panel\International\Geo", true))
                        {
                            if (curGeo != null)
                            {
                                if (!string.IsNullOrEmpty(origCurName)) curGeo.SetValue("Name", origCurName, RegistryValueKind.String);
                                if (!string.IsNullOrEmpty(origCurNation)) curGeo.SetValue("Nation", origCurNation, RegistryValueKind.String);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Write("WARN", "Failed restoring DeviceRegion/Geo: " + ex.Message);
                    }
                }

                // 5. Verify actual Edge removal outcome & WebView2 integrity
                string msedgeExe = Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe");
                if (!File.Exists(msedgeExe))
                {
                    log.Write("OK", "Verified Microsoft Edge browser removed cleanly.");
                }
                else
                {
                    log.Write("WARN", "Microsoft Edge browser still present at " + msedgeExe + " (not force-deleted for OS safety).");
                }

                if (IsWebView2Intact(pf86, pf64))
                {
                    log.Write("OK", "Verified Microsoft Edge WebView2 Runtime is intact.");
                }
                else
                {
                    log.Write("WARN", "Microsoft Edge WebView2 Runtime not detected.");
                }

                // 6. Block Edge browser reinstall ONLY (do NOT set global InstallDefault=0 so WebView2 updates keep working)
                foreach (string sw in swRoots)
                {
                    try
                    {
                        using (RegistryKey eu = Registry.LocalMachine.CreateSubKey(sw + @"\Microsoft\EdgeUpdate"))
                        {
                            if (eu != null)
                            {
                                eu.SetValue("DoNotUpdateToEdgeWithChromium", 1, RegistryValueKind.DWord);
                                eu.SetValue("Install" + EdgeBrowserGuid, 0, RegistryValueKind.DWord);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Write("WARN", string.Format("Edge post-uninstall policy ({0}): {1}", sw, ex.Message));
                    }
                }

                // 7. Clean Edge shortcuts & configure default taskbar layout (unpin Edge for new users)
                try
                {
                    Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Microsoft\Active Setup\Installed Components\{9459C573-B17A-45AE-9F64-1857B5D58CEE}", false);
                }
                catch (Exception ex)
                {
                    log.Write("WARN", "Active Setup cleanup note: " + ex.Message);
                }

                var shortcuts = new List<string>
                {
                    Path.Combine(GetPublicDesktopPath(), "Microsoft Edge.lnk"),
                    @"C:\Users\Default\Desktop\Microsoft Edge.lnk",
                    @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk"
                };
                try
                {
                    foreach (string userDir in Directory.GetDirectories(@"C:\Users"))
                    {
                        shortcuts.Add(Path.Combine(userDir, @"Desktop\Microsoft Edge.lnk"));
                        shortcuts.Add(Path.Combine(userDir, @"Desktop\edge.lnk"));
                        shortcuts.Add(Path.Combine(userDir, @"AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\Microsoft Edge.lnk"));
                        shortcuts.Add(Path.Combine(userDir, @"AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk"));
                        shortcuts.Add(Path.Combine(userDir, @"AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Tombstones\Microsoft Edge.lnk"));
                    }
                }
                catch (Exception ex)
                {
                    log.Write("WARN", "User profile shortcut scan warning: " + ex.Message);
                }

                foreach (string lnk in shortcuts.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (File.Exists(lnk))
                    {
                        try { File.Delete(lnk); }
                        catch (Exception ex) { log.Write("WARN", "Could not delete shortcut " + lnk + ": " + ex.Message); }
                    }
                }

                ConfigureCleanTaskbarLayout(log);
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Edge browser uninstall error: " + ex.Message);
            }
        }

        private static void ConfigureCleanTaskbarLayout(FileLogger log)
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
                log.Write("OK", "Configured clean default taskbar layout (Edge unpinned for new users).");
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Could not write LayoutModification.xml: " + ex.Message);
            }
        }

        private static bool RunPlugins(string pluginsRoot, PackagesManifest manifest, FileLogger log, out int failures)
        {
            failures = 0;
            bool edgePluginExecuted = false;
            if (manifest == null || manifest.Plugins == null || manifest.Plugins.Count == 0)
            {
                return false;
            }
            if (!Directory.Exists(pluginsRoot))
            {
                log.Write("WARN", "Plugins declared in manifest but C:\\Base11\\plugins directory is missing.");
                return false;
            }

            foreach (PluginEntry pl in manifest.Plugins)
            {
                if (pl == null || (pl.Enabled.HasValue && !pl.Enabled.Value)) continue;
                if (string.IsNullOrWhiteSpace(pl.Id) || string.IsNullOrWhiteSpace(pl.Filename)) continue;
                if (!string.IsNullOrWhiteSpace(pl.Stage) && pl.Stage.Equals("offline", StringComparison.OrdinalIgnoreCase)) continue;

                string plDir = Path.Combine(pluginsRoot, pl.Id.Trim());
                string mainFile = Path.Combine(plDir, Path.GetFileName(pl.Filename));
                if (!File.Exists(mainFile))
                {
                    log.Write("ERROR", string.Format("Plugin '{0}' script missing: {1}", pl.Id, mainFile));
                    failures++;
                    continue;
                }

                // Mandatory SHA-256 verification of main plugin script
                if (string.IsNullOrWhiteSpace(pl.Sha256))
                {
                    log.Write("ERROR", string.Format("Plugin '{0}' missing SHA-256 hash; refusing to execute.", pl.Id));
                    failures++;
                    continue;
                }
                string actualMainHash = ProcessHelper.ComputeSha256(mainFile);
                if (!actualMainHash.Equals(pl.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    log.Write("ERROR", string.Format("Plugin '{0}' SHA-256 mismatch (expected {1}, got {2}); skipped.", pl.Id, pl.Sha256, actualMainHash));
                    failures++;
                    continue;
                }

                // Mandatory SHA-256 verification of every companion file
                bool depsOk = true;
                if (pl.Files != null)
                {
                    foreach (PluginFileEntry dep in pl.Files)
                    {
                        if (dep == null || string.IsNullOrWhiteSpace(dep.Filename)) continue;
                        string depPath = Path.Combine(plDir, Path.GetFileName(dep.Filename));
                        if (!File.Exists(depPath) || string.IsNullOrWhiteSpace(dep.Sha256))
                        {
                            log.Write("ERROR", string.Format("Plugin '{0}' companion file missing or unverified: {1}", pl.Id, dep.Filename));
                            depsOk = false;
                            break;
                        }
                        string actualDepHash = ProcessHelper.ComputeSha256(depPath);
                        if (!actualDepHash.Equals(dep.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            log.Write("ERROR", string.Format("Plugin '{0}' companion '{1}' SHA-256 mismatch; skipped.", pl.Id, dep.Filename));
                            depsOk = false;
                            break;
                        }
                    }
                }
                if (!depsOk)
                {
                    failures++;
                    continue;
                }

                string ext = Path.GetExtension(mainFile).ToLowerInvariant();
                string type = !string.IsNullOrWhiteSpace(pl.Type) ? pl.Type.Trim().ToLowerInvariant() : ext.TrimStart('.');
                string args = pl.Args ?? string.Empty;

                try
                {
                    ProcessResult res;
                    if (type == "ps1" || ext == ".ps1")
                    {
                        string psArgs = string.Format("-NoProfile -ExecutionPolicy Bypass -File \"{0}\" {1}", mainFile, args).Trim();
                        res = ProcessHelper.Run("powershell.exe", psArgs, 300000, true, plDir);
                    }
                    else if (type == "bat" || type == "cmd" || ext == ".bat" || ext == ".cmd")
                    {
                        string cmdArgs = string.Format("/c \"\"{0}\" {1}\"", mainFile, args).Trim();
                        res = ProcessHelper.Run("cmd.exe", cmdArgs, 300000, true, plDir);
                    }
                    else if (type == "reg" || ext == ".reg")
                    {
                        res = ProcessHelper.Run("reg.exe", string.Format("import \"{0}\"", mainFile), 60000, true, plDir);
                    }
                    else if (type == "msi" || ext == ".msi")
                    {
                        string msiArgs = string.IsNullOrWhiteSpace(args) ? "/qn /norestart" : args;
                        res = ProcessHelper.Run("msiexec.exe", string.Format("/i \"{0}\" {1}", mainFile, msiArgs), 300000, true, plDir);
                    }
                    else if (type == "exe" || ext == ".exe")
                    {
                        res = ProcessHelper.Run(mainFile, args, 300000, true, plDir);
                    }
                    else
                    {
                        log.Write("WARN", string.Format("Unsupported plugin type '{0}' for '{1}'; skipped.", type, pl.Id));
                        continue;
                    }

                    if (res.ExitCode == 0)
                    {
                        log.Write("OK", string.Format("Plugin '{0}' ({1}) completed cleanly (exit 0).", pl.Id, pl.Filename));
                        if (pl.Id.Equals("remove-edge", StringComparison.OrdinalIgnoreCase)) edgePluginExecuted = true;
                    }
                    else
                    {
                        log.Write("WARN", string.Format("Plugin '{0}' exited with code {1}.", pl.Id, res.ExitCode));
                        if (pl.Id.Equals("remove-edge", StringComparison.OrdinalIgnoreCase)) edgePluginExecuted = true;
                    }
                }
                catch (Exception ex)
                {
                    log.Write("ERROR", string.Format("Plugin '{0}' execution error: {1}", pl.Id, ex.Message));
                    failures++;
                }
            }

            return edgePluginExecuted;
        }

        private static List<string> InstallOfflinePackages(string installersDir, PackagesManifest manifest, FileLogger log, out int failures)
        {
            failures = 0;
            var doneIds = new List<string>();
            if (!Directory.Exists(installersDir))
            {
                return doneIds;
            }

            if (manifest == null || manifest.OfflineInstallers == null || manifest.OfflineInstallers.Count == 0)
            {
                log.Write("INFO", "No offline_installers declared in packages.json; skipping offline execution.");
                return doneIds;
            }

            var expectedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string shaFile = Path.Combine(installersDir, "checksums.sha256");
            if (File.Exists(shaFile))
            {
                foreach (string line in File.ReadAllLines(shaFile))
                {
                    Match m = Regex.Match(line ?? string.Empty, @"^([0-9A-Fa-f]{64})\s+\*?(.+)$");
                    if (m.Success)
                    {
                        expectedHashes[m.Groups[2].Value.Trim()] = m.Groups[1].Value.ToUpperInvariant();
                    }
                }
            }

            // Strictly execute ONLY binaries declared in manifest AND backed by a verified SHA-256 hash
            foreach (OfflineInstallerEntry meta in manifest.OfflineInstallers)
            {
                if (meta == null || string.IsNullOrWhiteSpace(meta.Filename)) continue;
                string fileName = Path.GetFileName(meta.Filename);
                string filePath = Path.Combine(installersDir, fileName);
                string ext = Path.GetExtension(fileName);

                if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!File.Exists(filePath))
                {
                    log.Write("WARN", "Manifest offline installer missing on disk: " + fileName);
                    continue;
                }

                string expectedHash = null;
                if (!expectedHashes.TryGetValue(fileName, out expectedHash) || string.IsNullOrWhiteSpace(expectedHash))
                {
                    expectedHash = meta.Sha256;
                }
                if (string.IsNullOrWhiteSpace(expectedHash))
                {
                    log.Write("WARN", "Missing SHA-256 checksum for '" + fileName + "'; refusing to execute unverified binary.");
                    failures++;
                    continue;
                }

                string actualHash = ProcessHelper.ComputeSha256(filePath);
                if (!actualHash.Equals(expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    log.Write("ERROR", string.Format("SHA-256 mismatch for '{0}' (expected {1}, got {2}); skipped.", fileName, expectedHash, actualHash));
                    failures++;
                    continue;
                }

                string displayName = !string.IsNullOrEmpty(meta.Name) ? meta.Name : Path.GetFileNameWithoutExtension(fileName);
                string wingetId = !string.IsNullOrEmpty(meta.WingetId) ? meta.WingetId : string.Empty;
                string installArgs = !string.IsNullOrEmpty(meta.Args)
                    ? meta.Args
                    : (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) ? "/qn /norestart" : "/S");

                try
                {
                    ProcessResult res = ext.Equals(".msi", StringComparison.OrdinalIgnoreCase)
                        ? ProcessHelper.Run("msiexec.exe", string.Format("/i \"{0}\" {1}", filePath, installArgs), 300000)
                        : ProcessHelper.Run(filePath, installArgs, 300000);

                    if (res.ExitCode == 0 || res.ExitCode == 3010 || res.ExitCode == 1638)
                    {
                        log.Write("OK", string.Format("Installed offline: {0} (exit {1}).", displayName, res.ExitCode));
                        if (!string.IsNullOrEmpty(wingetId))
                        {
                            doneIds.Add(wingetId);
                        }
                    }
                    else
                    {
                        log.Write("WARN", string.Format("Installer '{0}' exited with code {1}.", displayName, res.ExitCode));
                        failures++;
                    }
                }
                catch (Exception ex)
                {
                    log.Write("ERROR", string.Format("Failed running '{0}': {1}", displayName, ex.Message));
                    failures++;
                }
            }

            return doneIds;
        }

        private static string GetPublicDesktopPath()
        {
            string pub = Environment.GetEnvironmentVariable("PUBLIC");
            return string.IsNullOrWhiteSpace(pub) ? @"C:\Users\Public\Desktop" : Path.Combine(pub, "Desktop");
        }

        private static void CreateDesktopLauncher(FileLogger log)
        {
            try
            {
                string targetExe = Path.Combine(BaseDir, "Base11AppInstaller.exe");
                if (!File.Exists(targetExe))
                {
                    return;
                }

                string pubDesktop = GetPublicDesktopPath();
                if (!Directory.Exists(pubDesktop))
                {
                    Directory.CreateDirectory(pubDesktop);
                }

                string shortcutPath = Path.Combine(pubDesktop, "Base11 App Installer.lnk");
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    log.Write("WARN", "WScript.Shell COM class unavailable; skipping Desktop shortcut.");
                    return;
                }

                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetExe;
                shortcut.WorkingDirectory = BaseDir;
                shortcut.Description = "Install optional online winget packages configured in Base11";
                shortcut.IconLocation = targetExe + ",0";
                shortcut.Save();

                log.Write("OK", "Created Public Desktop shortcut: " + shortcutPath);
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Could not create Desktop shortcut: " + ex.Message);
            }
        }
    }
}
