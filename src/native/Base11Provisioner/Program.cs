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
                RunPlugins(pluginsDir, manifest, log, out pluginFailures);
                criticalFailures += pluginFailures;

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
                    bool hasAppInstaller = File.Exists(Path.Combine(BaseDir, "Base11AppInstaller.exe"));
                    CleanupStagingDirectory(hasAppInstaller, log);

                    if (hasAppInstaller)
                    {
                        try
                        {
                            File.WriteAllText(sentinelPath, DateTime.UtcNow.ToString("o"), Encoding.ASCII);
                        }
                        catch (Exception ex)
                        {
                            log.Write("WARN", "Failed to write sentinel file: " + ex.Message);
                        }
                        log.Write("INFO", "=== Base11Provisioner finished cleanly (0 critical failures; waiting for Base11AppInstaller) ===");
                    }
                    else
                    {
                        log.Write("INFO", "=== Base11Provisioner finished cleanly (0 critical failures; cleaned C:\\Base11 leaving logs only) ===");
                        ScheduleSelfDelete(Path.Combine(BaseDir, "Base11Provisioner.exe"));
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

        private static void CleanupStagingDirectory(bool keepAppInstallerFiles, FileLogger log)
        {
            foreach (string subDir in new[] { "installers", "plugins" })
            {
                string p = Path.Combine(BaseDir, subDir);
                if (Directory.Exists(p))
                {
                    try { Directory.Delete(p, true); }
                    catch (Exception ex) { log.Write("WARN", "Could not remove " + p + ": " + ex.Message); }
                }
            }

            if (keepAppInstallerFiles) return;

            string selfExe = Path.Combine(BaseDir, "Base11Provisioner.exe");
            try
            {
                foreach (string file in Directory.GetFiles(BaseDir))
                {
                    if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                    if (file.Equals(selfExe, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(file); } catch { }
                }
                foreach (string dir in Directory.GetDirectories(BaseDir))
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Staging cleanup note: " + ex.Message);
            }
        }

        private static void ScheduleSelfDelete(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return;
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{0}\"", exePath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch { }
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

        private static void RunPlugins(string pluginsRoot, PackagesManifest manifest, FileLogger log, out int failures)
        {
            failures = 0;
            if (manifest == null || manifest.Plugins == null || manifest.Plugins.Count == 0)
            {
                return;
            }
            if (!Directory.Exists(pluginsRoot))
            {
                log.Write("WARN", "Plugins declared in manifest but C:\\Base11\\plugins directory is missing.");
                return;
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
                    }
                    else
                    {
                        log.Write("WARN", string.Format("Plugin '{0}' exited with code {1}.", pl.Id, res.ExitCode));
                    }

                    // Forward structured [OK]/[WARN]/[INFO]/[ERROR] lines from plugin stdout to setup-complete.log
                    if (!string.IsNullOrWhiteSpace(res.StdOut))
                    {
                        foreach (string rawLine in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string ln = rawLine.Trim();
                            if (ln.StartsWith("[OK] ", StringComparison.OrdinalIgnoreCase))
                                log.Write("OK", "[" + pl.Id + "] " + ln.Substring(5).Trim());
                            else if (ln.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase))
                                log.Write("WARN", "[" + pl.Id + "] " + ln.Substring(7).Trim());
                            else if (ln.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase))
                                log.Write("ERROR", "[" + pl.Id + "] " + ln.Substring(8).Trim());
                            else if (ln.StartsWith("[INFO] ", StringComparison.OrdinalIgnoreCase))
                                log.Write("INFO", "[" + pl.Id + "] " + ln.Substring(7).Trim());
                        }
                    }

                    // Evaluate declarative post-checks (simple plugins without C# code)
                    if (pl.Verify != null)
                    {
                        VerifyPluginOutcome(pl.Id, pl.Verify, log);
                    }
                }
                catch (Exception ex)
                {
                    log.Write("ERROR", string.Format("Plugin '{0}' execution error: {1}", pl.Id, ex.Message));
                    failures++;
                }
            }
        }

        private static void VerifyPluginOutcome(string pluginId, PluginVerifyConfig verify, FileLogger log)
        {
            if (verify.FilesAbsent != null)
            {
                foreach (string rawPath in verify.FilesAbsent)
                {
                    if (string.IsNullOrWhiteSpace(rawPath)) continue;
                    bool exists = PathOrPatternExists(rawPath);
                    if (!exists)
                        log.Write("OK", string.Format("[{0}] Verified absent: {1}", pluginId, rawPath));
                    else
                        log.Write("WARN", string.Format("[{0}] Expected absent but still exists: {1}", pluginId, rawPath));
                }
            }
            if (verify.FilesPresent != null)
            {
                foreach (string rawPath in verify.FilesPresent)
                {
                    if (string.IsNullOrWhiteSpace(rawPath)) continue;
                    bool exists = PathOrPatternExists(rawPath);
                    if (exists)
                        log.Write("OK", string.Format("[{0}] Verified present: {1}", pluginId, rawPath));
                    else
                        log.Write("WARN", string.Format("[{0}] Expected present but missing: {1}", pluginId, rawPath));
                }
            }
        }

        private static bool PathOrPatternExists(string rawPath)
        {
            string expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
            if (expanded.IndexOf('*') < 0 && expanded.IndexOf('?') < 0)
            {
                return File.Exists(expanded) || Directory.Exists(expanded);
            }
            string[] parts = expanded.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            string pattern = parts[parts.Length - 1];
            // Find deepest non-wildcard parent directory
            int wildIdx = -1;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].IndexOf('*') >= 0 || parts[i].IndexOf('?') >= 0) { wildIdx = i; break; }
            }
            string root = string.Join("\\", parts, 0, wildIdx);
            if (root.EndsWith(":")) root += "\\";
            if (!Directory.Exists(root)) return false;
            try
            {
                return Directory.GetFiles(root, pattern, SearchOption.AllDirectories).Length > 0;
            }
            catch
            {
                return false;
            }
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
