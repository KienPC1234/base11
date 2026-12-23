using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using Base11.Common;

namespace Base11.Builder
{
    public static class RegistryService
    {
        private static readonly Dictionary<string, string> HiveMountNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "DEFAULT", "BASE11_DEFAULT" },
            { "SOFTWARE", "BASE11_SOFTWARE" },
            { "SYSTEM", "BASE11_SYSTEM" }
        };

        private static string GetHiveFilePath(string mountDir, string hive)
        {
            if (hive.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(mountDir, @"Users\Default\NTUSER.DAT");
            if (hive.Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(mountDir, @"Windows\System32\config\SOFTWARE");
            if (hive.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(mountDir, @"Windows\System32\config\SYSTEM");
            throw new ArgumentException("Unsupported offline registry hive: " + hive);
        }

        private static void LoadHive(BuildContext ctx, string hive)
        {
            string mountName = HiveMountNames[hive];
            string hiveFile = GetHiveFilePath(ctx.MountDir, hive);
            if (!File.Exists(hiveFile))
            {
                throw new FileNotFoundException("Offline registry hive not found: " + hiveFile);
            }

            ProcessResult res = ProcessHelper.Run("reg.exe", string.Format("load HKLM\\{0} \"{1}\"", mountName, hiveFile), 30000);
            if (res.ExitCode != 0)
            {
                throw new InvalidOperationException(string.Format("Failed to load offline hive {0}: {1}", hive, res.StdErr));
            }
            if (!ctx.LoadedHiveMountNames.Contains(mountName))
            {
                ctx.LoadedHiveMountNames.Add(mountName);
            }
        }

        private static void UnloadHiveWithRetry(BuildContext ctx, string mountName)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            for (int attempt = 1; attempt <= 6; attempt++)
            {
                ProcessResult res = ProcessHelper.Run("reg.exe", "unload HKLM\\" + mountName, 30000);
                if (res.ExitCode == 0)
                {
                    ctx.LoadedHiveMountNames.Remove(mountName);
                    return;
                }
                Thread.Sleep(500 * attempt);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Hive unload warning", "HKLM\\" + mountName);
        }

        public static void UnloadAllTrackedHives(BuildContext ctx)
        {
            foreach (string mountName in ctx.LoadedHiveMountNames.ToList())
            {
                UnloadHiveWithRetry(ctx, mountName);
            }
        }

        private static void SetOfflineValue(string mountName, string subPath, string name, string typeStr, object value)
        {
            string fullSubKey = mountName + "\\" + subPath.TrimStart('\\');
            try
            {
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(fullSubKey))
                {
                    if (key == null) return;
                    string propName = (name == "(Default)") ? "" : name;

                    if (string.Equals(typeStr, "DWord", StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(propName, Convert.ToInt32(value), RegistryValueKind.DWord);
                    }
                    else if (string.Equals(typeStr, "QWord", StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(propName, Convert.ToInt64(value), RegistryValueKind.QWord);
                    }
                    else if (string.Equals(typeStr, "ExpandString", StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(propName, Convert.ToString(value ?? string.Empty), RegistryValueKind.ExpandString);
                    }
                    else
                    {
                        key.SetValue(propName, Convert.ToString(value ?? string.Empty), RegistryValueKind.String);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Registry ACL skip", name);
            }
        }

        private static void DeleteOfflineValue(string mountName, string subPath, string name)
        {
            string fullSubKey = mountName + "\\" + subPath.TrimStart('\\');
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(fullSubKey, true))
                {
                    if (key != null && key.GetValue(name) != null)
                    {
                        key.DeleteValue(name, false);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Registry ACL delete skip", name);
            }
        }

        public static void ApplyOfflineRegistryTweaks(BuildContext ctx, MergedProfile profile, string stagedWallpaperName, string stagedLockscreenName, bool hasOemLogo)
        {
            var tweaksByHive = new Dictionary<string, List<RegistryTweakEntry>>(StringComparer.OrdinalIgnoreCase)
            {
                { "DEFAULT", new List<RegistryTweakEntry>() },
                { "SOFTWARE", new List<RegistryTweakEntry>() },
                { "SYSTEM", new List<RegistryTweakEntry>() }
            };

            foreach (RegistryTweakEntry tw in profile.RegistryTweaks)
            {
                if (tw == null || string.IsNullOrWhiteSpace(tw.Hive)) continue;
                List<RegistryTweakEntry> bucket;
                if (tweaksByHive.TryGetValue(tw.Hive, out bucket))
                {
                    bucket.Add(tw);
                }
            }

            // Branding tweaks
            BrandingConfig br = profile.Branding;
            bool brandingOn = br != null && (!br.Enabled.HasValue || br.Enabled.Value);
            if (brandingOn)
            {
                if (!br.DarkMode.HasValue || br.DarkMode.Value)
                {
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "AppsUseLightTheme", Type = "DWord", Value = "0" });
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", Name = "SystemUsesLightTheme", Type = "DWord", Value = "0" });
                }
                if (!br.CleanTaskbar.HasValue || br.CleanTaskbar.Value)
                {
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Search", Name = "SearchboxTaskbarMode", Type = "DWord", Value = "1" });
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "ShowTaskViewButton", Type = "DWord", Value = "0" });
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "TaskbarDa", Type = "DWord", Value = "0" });
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "TaskbarMn", Type = "DWord", Value = "0" });
                }
                if (!string.IsNullOrEmpty(stagedWallpaperName))
                {
                    string wallTarget = @"C:\Windows\Web\Wallpaper\Base11\" + stagedWallpaperName;
                    tweaksByHive["DEFAULT"].Add(new RegistryTweakEntry { Path = @"Control Panel\Desktop", Name = "Wallpaper", Type = "String", Value = wallTarget });
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = @"Microsoft\Windows\CurrentVersion\Themes", Name = "InstallTheme", Type = "String", Value = @"C:\Windows\Resources\Themes\base11.theme" });
                }
                if (!string.IsNullOrEmpty(stagedLockscreenName))
                {
                    string lockTarget = @"C:\Windows\Web\Wallpaper\Base11\" + stagedLockscreenName;
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = @"Microsoft\Windows\CurrentVersion\PersonalizationCSP", Name = "LockScreenImagePath", Type = "String", Value = lockTarget });
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = @"Microsoft\Windows\CurrentVersion\PersonalizationCSP", Name = "LockScreenImageUrl", Type = "String", Value = lockTarget });
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = @"Microsoft\Windows\CurrentVersion\PersonalizationCSP", Name = "LockScreenImageStatus", Type = "DWord", Value = "1" });
                }

                string oemPath = @"Microsoft\Windows\CurrentVersion\OEMInformation";
                if (!string.IsNullOrEmpty(br.OemManufacturer))
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = oemPath, Name = "Manufacturer", Type = "String", Value = br.OemManufacturer });
                if (!string.IsNullOrEmpty(br.OemModel))
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = oemPath, Name = "Model", Type = "String", Value = br.OemModel });
                if (!string.IsNullOrEmpty(br.OemSupportUrl))
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = oemPath, Name = "SupportURL", Type = "String", Value = br.OemSupportUrl });
                if (!string.IsNullOrEmpty(br.OemSupportHours))
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = oemPath, Name = "SupportHours", Type = "String", Value = br.OemSupportHours });
                if (hasOemLogo)
                    tweaksByHive["SOFTWARE"].Add(new RegistryTweakEntry { Path = oemPath, Name = "Logo", Type = "String", Value = @"C:\Windows\System32\oemlogo.bmp" });
            }

            int totalApplied = 0;
            foreach (string hive in new[] { "DEFAULT", "SOFTWARE", "SYSTEM" })
            {
                List<RegistryTweakEntry> list = tweaksByHive[hive];
                bool hasServices = hive == "SYSTEM" && profile.DisableServices.Count > 0;
                if (list.Count == 0 && !hasServices) continue;

                string mountName = HiveMountNames[hive];
                LoadHive(ctx, hive);
                try
                {
                    if (hive == "SOFTWARE")
                    {
                        using (RegistryKey cv = Registry.LocalMachine.OpenSubKey(mountName + @"\Microsoft\Windows NT\CurrentVersion", false))
                        {
                            if (cv != null)
                            {
                                string dispVer = Convert.ToString(cv.GetValue("DisplayVersion") ?? "").Trim();
                                string buildNum = Convert.ToString(cv.GetValue("CurrentBuildNumber") ?? "").Trim();
                                string detected = !string.IsNullOrEmpty(dispVer) ? dispVer : buildNum;
                                if (!string.IsNullOrEmpty(detected))
                                {
                                    ctx.ApplyDetectedVersion(detected);
                                    string detail = !string.IsNullOrEmpty(dispVer) && !string.IsNullOrEmpty(buildNum)
                                        ? string.Format("{0} (Build {1})", dispVer, buildNum)
                                        : detected;
                                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Detected Windows release", detail);
                                }
                            }
                        }
                    }

                    foreach (RegistryTweakEntry tw in list)
                    {
                        if (string.Equals(tw.Action, "delete", StringComparison.OrdinalIgnoreCase))
                        {
                            DeleteOfflineValue(mountName, tw.Path, tw.Name);
                        }
                        else
                        {
                            string resolvedVal = tw.Value != null ? ctx.FormatVersionTemplate(tw.Value) : tw.Value;
                            SetOfflineValue(mountName, tw.Path, tw.Name, tw.Type ?? "DWord", resolvedVal);
                        }
                        totalApplied++;
                    }

                    if (hasServices)
                    {
                        foreach (string svc in profile.DisableServices)
                        {
                            string svcSubKey = mountName + @"\ControlSet001\Services\" + svc;
                            using (RegistryKey existing = Registry.LocalMachine.OpenSubKey(svcSubKey, false))
                            {
                                if (existing == null) continue;
                            }
                            SetOfflineValue(mountName, @"ControlSet001\Services\" + svc, "Start", "DWord", 4);
                            totalApplied++;
                        }
                    }
                }
                finally
                {
                    UnloadHiveWithRetry(ctx, mountName);
                }
            }

            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Offline registry & services", string.Format("{0} applied", totalApplied));
        }
    }
}
