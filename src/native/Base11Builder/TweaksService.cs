using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base11.Common;

namespace Base11.Builder
{
    public static class TweaksService
    {
        public static void ApplyAllTweaks(BuildContext ctx, MergedProfile profile)
        {
            ConsoleUi.WriteStageHeader(3, 4, "Apply Customizations & Packages");
            ConsoleUi.WriteNote(string.Format("Profile '{0}' ({1})", profile.Name, string.Join(" -> ", profile.Chain)));

            // 1. Offline Appx removal
            RemoveProvisionedAppx(ctx, profile);

            // 2. Offline Appx provisioning (ensure winget + WindowsTerminal offline)
            ProvisionOfflineAppx(ctx);

            // 3. Offline Optional Features (enable WSL/VMP, remove Recall)
            ConfigureOptionalFeatures(ctx, profile);

            // 3b. Remove unused Optional Capabilities (IE11, Steps Recorder, Quick Assist, Math Recognizer)
            RemoveOptionalCapabilities(ctx, profile);

            // 4. Branding assets & native base11.theme
            string wallName;
            string lockName;
            bool hasLogo;
            StageBrandingAssets(ctx, profile, out wallName, out lockName, out hasLogo);

            // 4b. Enable native DMA Edge uninstall policy offline in install.wim so it is active before specialize boots
            EnableOfflineEdgeUninstallPolicy(ctx);

            // 4c. Remove bundled offline OneDriveSetup.exe installer stub (~100 MB) and default Start shortcut
            RemoveOfflineOneDriveStub(ctx);

            // 5. Offline Registry & Services
            RegistryService.ApplyOfflineRegistryTweaks(ctx, profile, wallName, lockName, hasLogo);

            // 6. Offline Driver Injection
            InjectOfflineDrivers(ctx);

            // 6b. Run offline-stage plugins (stage == "offline") against MountDir
            RunOfflineStagePlugins(ctx, profile);

            // 7. Offline Component Cleanup (prefer /ResetBase to purge superseded WinSxS payloads)
            ProcessResult cleanRes = ImageService.RunDismWithProgress(
                string.Format("/Image:\"{0}\" /Cleanup-Image /StartComponentCleanup /ResetBase", ctx.MountDir),
                "Cleaning component store");
            if (cleanRes.ExitCode != 0)
            {
                cleanRes = ImageService.RunDismWithProgress(
                    string.Format("/Image:\"{0}\" /Cleanup-Image /StartComponentCleanup", ctx.MountDir),
                    "Cleaning component store (std)");
                if (cleanRes.ExitCode != 0)
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Component cleanup warning", "exit " + cleanRes.ExitCode);
                }
            }
            Console.WriteLine();
        }

        private static List<string> GetProvisionedPackageNames(string mountDir)
        {
            ProcessResult res = ProcessHelper.Run("dism.exe", string.Format("/English /Image:\"{0}\" /Get-ProvisionedAppxPackages", mountDir), 120000);
            var names = new List<string>();
            if (res.ExitCode != 0) return names;
            foreach (Match m in Regex.Matches(res.StdOut, @"PackageName\s*:\s*(\S+)", RegexOptions.IgnoreCase))
            {
                names.Add(m.Groups[1].Value.Trim());
            }
            return names;
        }

        private static void RemoveProvisionedAppx(BuildContext ctx, MergedProfile profile)
        {
            if (profile.RemoveAppx.Count == 0) return;

            List<string> installed = GetProvisionedPackageNames(ctx.MountDir);
            var toRemove = new List<string>();
            int skipped = 0;

            foreach (string pattern in profile.RemoveAppx)
            {
                string match = installed.FirstOrDefault(p => p.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null)
                {
                    if (!toRemove.Contains(match)) toRemove.Add(match);
                }
                else
                {
                    skipped++;
                }
            }

            int removed = 0;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < toRemove.Count; i++)
            {
                string pkg = toRemove[i];
                double pct = ((i + 1) * 100.0) / Math.Max(1, toRemove.Count);
                ConsoleUi.WriteProgressInline(string.Format("Removing Appx ({0}/{1})", i + 1, toRemove.Count), pct, sw.Elapsed, false, null);
                ProcessResult r = ProcessHelper.Run("dism.exe", string.Format("/Image:\"{0}\" /Remove-ProvisionedAppxPackage /PackageName:{1}", ctx.MountDir, pkg), 120000);
                if (r.ExitCode == 0) removed++;
            }
            sw.Stop();
            ConsoleUi.WriteProgressInline(string.Format("Removing Appx (removed={0}, skip={1})", removed, skipped), 100, sw.Elapsed, true, null);
        }

        private static void ProvisionOfflineAppx(BuildContext ctx)
        {
            List<string> installed = GetProvisionedPackageNames(ctx.MountDir);
            bool hasWinget = installed.Any(p => p.IndexOf("Microsoft.DesktopAppInstaller", StringComparison.OrdinalIgnoreCase) >= 0);

            if (hasWinget)
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Offline winget present", "DesktopAppInstaller");
            }
            else
            {
                Console.WriteLine("  [Appx] Microsoft.DesktopAppInstaller missing; downloading VCLibs + winget for offline injection...");
                try
                {
                    string cacheDir = Path.Combine(ctx.InstallersPath, "_winget_cache");
                    Directory.CreateDirectory(cacheDir);
                    string vcLibs = Path.Combine(cacheDir, "Microsoft.VCLibs.x64.14.00.Desktop.appx");
                    string wgBundle = Path.Combine(cacheDir, "Microsoft.DesktopAppInstaller.msixbundle");

                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                    using (var wc = new WebClient())
                    {
                        if (!File.Exists(vcLibs)) wc.DownloadFile("https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx", vcLibs);
                        if (!File.Exists(wgBundle)) wc.DownloadFile("https://aka.ms/getwinget", wgBundle);
                    }

                    ProcessResult addRes = ImageService.RunDismWithProgress(
                        string.Format("/Image:\"{0}\" /Add-ProvisionedAppxPackage /PackagePath:\"{1}\" /DependencyPackagePath:\"{2}\" /SkipLicense",
                            ctx.MountDir, wgBundle, vcLibs),
                        "Provisioning winget offline");
                    if (addRes.ExitCode != 0)
                    {
                        Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Offline winget provisioning exited " + addRes.ExitCode);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Could not provision winget offline: " + ex.Message);
                }
            }

            string wtBundle = Path.Combine(ctx.InstallersPath, "WindowsTerminal.msixbundle");
            List<OfflineInstallerEntry> selectedOffline = ctx.CustomOfflineInstallers;
            bool wantTerminal = selectedOffline == null || selectedOffline.Any(x => x.Filename != null && x.Filename.Equals("WindowsTerminal.msixbundle", StringComparison.OrdinalIgnoreCase));
            if (wantTerminal && EnvironmentService.TestValidInstallerBinary(wtBundle))
            {
                ProcessResult wtRes = ImageService.RunDismWithProgress(
                    string.Format("/Image:\"{0}\" /Add-ProvisionedAppxPackage /PackagePath:\"{1}\" /SkipLicense", ctx.MountDir, wtBundle),
                    "Provisioning Windows Terminal");
                if (wtRes.ExitCode != 0)
                {
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Windows Terminal provisioning exited " + wtRes.ExitCode);
                }
            }
        }

        private static void ConfigureOptionalFeatures(BuildContext ctx, MergedProfile profile)
        {
            foreach (string feat in profile.EnableFeatures)
            {
                ProcessResult res = ImageService.RunDismWithProgress(
                    string.Format("/Image:\"{0}\" /Enable-Feature /FeatureName:{1} /All /NoRestart", ctx.MountDir, feat),
                    "Enabling " + feat);
                if (res.ExitCode != 0)
                {
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Enable-Feature '" + feat + "' exited " + res.ExitCode);
                }
            }

            foreach (string feat in profile.DisableFeatures)
            {
                ProcessResult res = ImageService.RunDismWithProgress(
                    string.Format("/Image:\"{0}\" /Disable-Feature /FeatureName:{1} /Remove /NoRestart", ctx.MountDir, feat),
                    "Removing " + feat);
                if (res.ExitCode != 0)
                {
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Disable-Feature '" + feat + "' exited " + res.ExitCode);
                }
            }
        }

        private static void RemoveOptionalCapabilities(BuildContext ctx, MergedProfile profile)
        {
            if (profile.RemoveCapabilities == null || profile.RemoveCapabilities.Count == 0) return;

            ProcessResult listRes = ProcessHelper.Run("dism.exe",
                string.Format("/English /Image:\"{0}\" /Get-Capabilities", ctx.MountDir), 120000);
            if (listRes.ExitCode != 0) return;

            var installed = new List<string>();
            string currentCap = null;
            foreach (string rawLine in listRes.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                Match mCap = Regex.Match(line, @"^Capability Identity\s*:\s*(\S+)$", RegexOptions.IgnoreCase);
                if (mCap.Success)
                {
                    currentCap = mCap.Groups[1].Value.Trim();
                    continue;
                }
                if (currentCap != null && line.StartsWith("State", StringComparison.OrdinalIgnoreCase))
                {
                    if (line.IndexOf("Installed", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        line.IndexOf("Not Present", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        installed.Add(currentCap);
                    }
                    currentCap = null;
                }
            }

            var toRemove = new List<string>();
            int skipped = 0;
            foreach (string pattern in profile.RemoveCapabilities)
            {
                if (string.IsNullOrWhiteSpace(pattern)) continue;
                string match = installed.FirstOrDefault(c => c.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null)
                {
                    if (!toRemove.Contains(match)) toRemove.Add(match);
                }
                else
                {
                    skipped++;
                }
            }

            if (toRemove.Count == 0) return;

            int removed = 0;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < toRemove.Count; i++)
            {
                string cap = toRemove[i];
                double pct = ((i + 1) * 100.0) / Math.Max(1, toRemove.Count);
                ConsoleUi.WriteProgressInline(string.Format("Removing capabilities ({0}/{1})", i + 1, toRemove.Count), pct, sw.Elapsed, false, null);
                ProcessResult r = ProcessHelper.Run("dism.exe",
                    string.Format("/Image:\"{0}\" /Remove-Capability /CapabilityName:{1}", ctx.MountDir, cap), 180000);
                if (r.ExitCode == 0) removed++;
            }
            sw.Stop();
            ConsoleUi.WriteProgressInline(string.Format("Removing capabilities ({0}, skip={1})", removed, skipped), 100, sw.Elapsed, true, null);
        }

        private static void StageBrandingAssets(BuildContext ctx, MergedProfile profile, out string wallName, out string lockName, out bool hasLogo)
        {
            wallName = null;
            lockName = null;
            hasLogo = false;

            BrandingConfig br = profile.Branding;
            if (br == null || (br.Enabled.HasValue && !br.Enabled.Value)) return;

            string wallDir = Path.Combine(ctx.MountDir, @"Windows\Web\Wallpaper\Base11");
            Directory.CreateDirectory(wallDir);

            if (!string.IsNullOrWhiteSpace(br.OemLogo))
            {
                string src = Path.Combine(ctx.RepoRoot, br.OemLogo);
                if (File.Exists(src))
                {
                    File.Copy(src, Path.Combine(ctx.MountDir, @"Windows\System32\oemlogo.bmp"), true);
                    hasLogo = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(br.Wallpaper))
            {
                string src = Path.Combine(ctx.RepoRoot, br.Wallpaper);
                if (File.Exists(src))
                {
                    wallName = "wallpaper" + Path.GetExtension(src);
                    File.Copy(src, Path.Combine(wallDir, wallName), true);

                    string themeTemplate = Path.Combine(ctx.RepoRoot, @"templates\base11.theme");
                    if (File.Exists(themeTemplate))
                    {
                        string themeText = File.ReadAllText(themeTemplate, Encoding.ASCII)
                            .Replace("wallpaper.png", wallName);
                        string themesDir = Path.Combine(ctx.MountDir, @"Windows\Resources\Themes");
                        Directory.CreateDirectory(themesDir);
                        File.WriteAllText(Path.Combine(themesDir, "base11.theme"), themeText, Encoding.ASCII);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(br.Lockscreen))
            {
                string src = Path.Combine(ctx.RepoRoot, br.Lockscreen);
                if (File.Exists(src))
                {
                    lockName = "lockscreen" + Path.GetExtension(src);
                    File.Copy(src, Path.Combine(wallDir, lockName), true);
                }
            }

            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Staged branding assets",
                string.Format("wall={0}, lock={1}, logo={2}",
                    wallName != null ? "yes" : "no",
                    lockName != null ? "yes" : "no",
                    hasLogo ? "yes" : "no"));
        }

        private static void EnableOfflineEdgeUninstallPolicy(BuildContext ctx)
        {
            string policyFile = Path.Combine(ctx.MountDir, @"Windows\System32\IntegratedServicesRegionPolicySet.json");
            if (!File.Exists(policyFile)) return;

            string aclBackup = Path.Combine(Path.GetTempPath(), "base11_offline_region_policy.acl");
            bool tookOwnership = false;
            try
            {
                if (File.Exists(aclBackup)) File.Delete(aclBackup);
                ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /save \"{1}\" /Q", policyFile, aclBackup), 15000);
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
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Offline Edge DMA policy", "enabled (pre-boot)");
                }
            }
            catch (Exception ex)
            {
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Offline Edge DMA policy", ex.Message);
            }
            finally
            {
                if (tookOwnership)
                {
                    try
                    {
                        ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /setowner \"NT SERVICE\\TrustedInstaller\" /Q", policyFile), 15000);
                        if (File.Exists(aclBackup))
                        {
                            ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /restore \"{1}\" /Q", Path.GetDirectoryName(policyFile), aclBackup), 15000);
                        }
                    }
                    catch { }
                }
                if (File.Exists(aclBackup)) { try { File.Delete(aclBackup); } catch { } }
            }
        }

        private static void RemoveOfflineOneDriveStub(BuildContext ctx)
        {
            string[] candidates =
            {
                Path.Combine(ctx.MountDir, @"Windows\System32\OneDriveSetup.exe"),
                Path.Combine(ctx.MountDir, @"Windows\SysWOW64\OneDriveSetup.exe"),
                Path.Combine(ctx.MountDir, @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk")
            };

            int removed = 0;
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    File.Delete(path);
                    removed++;
                }
                catch
                {
                    try
                    {
                        ProcessHelper.Run("takeown.exe", string.Format("/F \"{0}\" /A", path), 15000);
                        ProcessHelper.Run("icacls.exe", string.Format("\"{0}\" /grant *S-1-5-32-544:F /Q", path), 15000);
                        File.Delete(path);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Could not delete " + Path.GetFileName(path), ex.Message);
                    }
                }
            }

            if (removed > 0)
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Removed offline OneDrive stub", string.Format("{0} file(s)", removed));
            }
        }

        private static void InjectOfflineDrivers(BuildContext ctx)
        {
            foreach (string sub in new[] { "boot", "install" })
            {
                string dir = Path.Combine(ctx.DriversPath, sub);
                if (!Directory.Exists(dir)) continue;
                string[] infs = Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories);
                if (infs.Length == 0) continue;

                ImageService.RunDismWithProgress(
                    string.Format("/Image:\"{0}\" /Add-Driver /Driver:\"{1}\" /Recurse", ctx.MountDir, dir),
                    string.Format("Injecting {0} drivers ({1} inf)", sub, infs.Length));
            }
        }

        private static void RunOfflineStagePlugins(BuildContext ctx, MergedProfile profile)
        {
            List<PluginEntry> targets = ctx.CustomPlugins ?? profile.Plugins;
            if (targets == null || targets.Count == 0) return;

            string pluginsCacheRoot = Path.Combine(ctx.InstallersPath, "plugins");
            foreach (PluginEntry pl in targets)
            {
                if (pl == null || (pl.Enabled.HasValue && !pl.Enabled.Value)) continue;
                if (string.IsNullOrWhiteSpace(pl.Stage) || !pl.Stage.Equals("offline", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(pl.Id) || string.IsNullOrWhiteSpace(pl.Filename)) continue;

                string plDir = Path.Combine(pluginsCacheRoot, pl.Id.Trim());
                string mainFile = Path.Combine(plDir, Path.GetFileName(pl.Filename));
                if (!File.Exists(mainFile))
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Offline plugin missing", pl.Id);
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(pl.Sha256))
                {
                    string actual = ProcessHelper.ComputeSha256(mainFile);
                    if (!actual.Equals(pl.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        ConsoleUi.WriteSubStep("✗", ConsoleUi.Red, "Offline plugin SHA-256 mismatch", pl.Id);
                        continue;
                    }
                }

                string ext = Path.GetExtension(mainFile).ToLowerInvariant();
                string type = !string.IsNullOrWhiteSpace(pl.Type) ? pl.Type.Trim().ToLowerInvariant() : ext.TrimStart('.');
                string args = (pl.Args ?? string.Empty).Replace("{MOUNT}", ctx.MountDir);

                ProcessResult res;
                if (type == "ps1" || ext == ".ps1")
                {
                    res = ProcessHelper.Run("powershell.exe", string.Format("-NoProfile -ExecutionPolicy Bypass -File \"{0}\" {1}", mainFile, args).Trim(), 300000, true, plDir);
                }
                else if (type == "bat" || type == "cmd" || ext == ".bat" || ext == ".cmd")
                {
                    res = ProcessHelper.Run("cmd.exe", string.Format("/c \"\"{0}\" {1}\"", mainFile, args).Trim(), 300000, true, plDir);
                }
                else if (type == "exe" || ext == ".exe")
                {
                    res = ProcessHelper.Run(mainFile, args, 300000, true, plDir);
                }
                else
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Unsupported offline plugin type", pl.Id + " (" + type + ")");
                    continue;
                }

                if (res.ExitCode == 0)
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Offline plugin " + pl.Id, "exit 0");
                else
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Offline plugin " + pl.Id, "exit " + res.ExitCode);
            }
        }
    }
}
