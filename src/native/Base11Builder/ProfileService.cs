using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Base11.Common;

namespace Base11.Builder
{
    public sealed class MergedProfile
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<string> Chain { get; set; }
        public List<string> RemoveAppx { get; set; }
        public List<string> EnableFeatures { get; set; }
        public List<string> DisableFeatures { get; set; }
        public List<string> RemoveCapabilities { get; set; }
        public List<string> DisableServices { get; set; }
        public List<string> DisableScheduledTasks { get; set; }
        public List<RegistryTweakEntry> RegistryTweaks { get; set; }
        public BrandingConfig Branding { get; set; }
        public bool RemoveOneDrive { get; set; }
        public bool AutoLaunchInstaller { get; set; }
        public List<OfflineInstallerEntry> OfflineInstallers { get; set; }
        public List<string> WingetPackages { get; set; }
        public List<PluginEntry> Plugins { get; set; }
    }

    public static class ProfileService
    {
        public static List<EditionEntry> LoadEditions(string repoRoot)
        {
            string primaryPath = Path.Combine(repoRoot, "config", "editions.json");
            string legacyPath = Path.Combine(repoRoot, "profiles", "editions.json");
            string path = File.Exists(primaryPath) ? primaryPath : legacyPath;
            EditionsDocument doc = JsonHelper.Load<EditionsDocument>(path);
            if (doc != null && doc.Editions != null && doc.Editions.Count > 0)
            {
                return doc.Editions;
            }
            return new List<EditionEntry>
            {
                new EditionEntry
                {
                    Name = "Windows 11 Pro",
                    EditionId = "Professional",
                    GenericKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T",
                    Description = "Standard professional edition"
                }
            };
        }

        public static List<string> ListAvailableProfiles(string repoRoot)
        {
            var results = new List<string>();
            string profilesDir = Path.Combine(repoRoot, "profiles");
            if (Directory.Exists(profilesDir))
            {
                foreach (string f in Directory.GetFiles(profilesDir, "*.json").OrderBy(x => x))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (!name.Equals("editions", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(name);
                    }
                }
                string customDir = Path.Combine(profilesDir, "custom");
                if (Directory.Exists(customDir))
                {
                    foreach (string f in Directory.GetFiles(customDir, "*.json").OrderBy(x => x))
                    {
                        results.Add(f);
                    }
                }
            }
            return results;
        }

        public static MergedProfile ResolveProfile(string repoRoot, string profileNameOrPath)
        {
            var chainDocs = new List<ProfileDocument>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string current = profileNameOrPath;
            while (!string.IsNullOrWhiteSpace(current))
            {
                string filePath = ResolveProfileFile(repoRoot, current);
                if (!visited.Add(filePath))
                {
                    throw new InvalidOperationException("Circular profile inheritance detected at: " + filePath);
                }

                ProfileDocument doc = JsonHelper.Load<ProfileDocument>(filePath);
                if (doc == null)
                {
                    throw new InvalidOperationException("Failed to load profile JSON: " + filePath);
                }
                if (string.IsNullOrWhiteSpace(doc.Name))
                {
                    doc.Name = Path.GetFileNameWithoutExtension(filePath);
                }
                chainDocs.Add(doc);

                if (!string.IsNullOrWhiteSpace(doc.Extends))
                {
                    if (doc.Extends.Equals("none", StringComparison.OrdinalIgnoreCase)) break;
                    current = doc.Extends;
                }
                else if (!doc.Name.Equals("base", StringComparison.OrdinalIgnoreCase))
                {
                    // Implicitly inherit base.json unless explicitly set to "none"
                    current = "base";
                }
                else
                {
                    break;
                }
            }

            chainDocs.Reverse();

            var merged = new MergedProfile
            {
                Name = chainDocs.Last().Name,
                Description = chainDocs.Last().Description ?? string.Empty,
                Chain = chainDocs.Select(d => d.Name).ToList(),
                RemoveAppx = new List<string>(),
                EnableFeatures = new List<string>(),
                DisableFeatures = new List<string>(),
                RemoveCapabilities = new List<string>(),
                DisableServices = new List<string>(),
                DisableScheduledTasks = new List<string>(),
                RegistryTweaks = new List<RegistryTweakEntry>(),
                Branding = new BrandingConfig(),
                RemoveOneDrive = true,
                AutoLaunchInstaller = true,
                OfflineInstallers = new List<OfflineInstallerEntry>(),
                WingetPackages = new List<string>(),
                Plugins = new List<PluginEntry>()
            };

            foreach (ProfileDocument doc in chainDocs)
            {
                MergeUniqueStrings(merged.RemoveAppx, doc.RemoveAppx);
                RemoveStrings(merged.RemoveAppx, doc.ExcludeAppx);

                MergeUniqueStrings(merged.EnableFeatures, doc.EnableFeatures);
                MergeUniqueStrings(merged.DisableFeatures, doc.DisableFeatures);
                RemoveStrings(merged.DisableFeatures, doc.ExcludeFeatures);
                RemoveStrings(merged.EnableFeatures, doc.ExcludeFeatures);

                MergeUniqueStrings(merged.RemoveCapabilities, doc.RemoveCapabilities);
                RemoveStrings(merged.RemoveCapabilities, doc.ExcludeCapabilities);

                MergeUniqueStrings(merged.DisableServices, doc.DisableServices);
                RemoveStrings(merged.DisableServices, doc.ExcludeServices);

                MergeUniqueStrings(merged.DisableScheduledTasks, doc.DisableScheduledTasks);
                RemoveStrings(merged.DisableScheduledTasks, doc.ExcludeScheduledTasks);

                if (doc.RemoveOneDrive.HasValue)
                {
                    merged.RemoveOneDrive = doc.RemoveOneDrive.Value;
                }
                if (doc.AutoLaunchInstaller.HasValue)
                {
                    merged.AutoLaunchInstaller = doc.AutoLaunchInstaller.Value;
                }

                if (doc.RegistryTweaks != null)
                {
                    foreach (RegistryTweakEntry tw in doc.RegistryTweaks)
                    {
                        if (tw == null || string.IsNullOrWhiteSpace(tw.Hive) || string.IsNullOrWhiteSpace(tw.Path)) continue;
                        int existingIdx = merged.RegistryTweaks.FindIndex(x =>
                            string.Equals(x.Hive, tw.Hive, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Path, tw.Path, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Name ?? "", tw.Name ?? "", StringComparison.OrdinalIgnoreCase));
                        if (existingIdx >= 0) merged.RegistryTweaks[existingIdx] = tw;
                        else merged.RegistryTweaks.Add(tw);
                    }
                }

                if (doc.Branding != null)
                {
                    if (doc.Branding.Enabled.HasValue) merged.Branding.Enabled = doc.Branding.Enabled;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.OemManufacturer)) merged.Branding.OemManufacturer = doc.Branding.OemManufacturer;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.OemModel)) merged.Branding.OemModel = doc.Branding.OemModel;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.OemSupportUrl)) merged.Branding.OemSupportUrl = doc.Branding.OemSupportUrl;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.OemSupportHours)) merged.Branding.OemSupportHours = doc.Branding.OemSupportHours;
                    if (doc.Branding.DarkMode.HasValue) merged.Branding.DarkMode = doc.Branding.DarkMode;
                    if (doc.Branding.CleanTaskbar.HasValue) merged.Branding.CleanTaskbar = doc.Branding.CleanTaskbar;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.Wallpaper)) merged.Branding.Wallpaper = doc.Branding.Wallpaper;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.Lockscreen)) merged.Branding.Lockscreen = doc.Branding.Lockscreen;
                    if (!string.IsNullOrWhiteSpace(doc.Branding.OemLogo)) merged.Branding.OemLogo = doc.Branding.OemLogo;
                }

                if (doc.OfflineInstallers != null)
                {
                    foreach (OfflineInstallerEntry item in doc.OfflineInstallers)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.Filename)) continue;
                        int idx = merged.OfflineInstallers.FindIndex(x => x.Filename.Equals(item.Filename, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) merged.OfflineInstallers[idx] = item;
                        else merged.OfflineInstallers.Add(item);
                    }
                }

                MergeUniqueStrings(merged.WingetPackages, doc.WingetPackages);
                RemoveStrings(merged.WingetPackages, doc.ExcludeWingetPackages);

                if (doc.Plugins != null)
                {
                    foreach (PluginEntry pl in doc.Plugins)
                    {
                        if (pl == null || string.IsNullOrWhiteSpace(pl.Id)) continue;
                        int idx = merged.Plugins.FindIndex(x => x.Id.Equals(pl.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) merged.Plugins[idx] = pl;
                        else merged.Plugins.Add(pl);
                    }
                }
                if (doc.ExcludePlugins != null && doc.ExcludePlugins.Count > 0)
                {
                    var excl = new HashSet<string>(doc.ExcludePlugins, StringComparer.OrdinalIgnoreCase);
                    merged.Plugins.RemoveAll(p => excl.Contains(p.Id));
                }
            }

            return merged;
        }

        private static string ResolveProfileFile(string repoRoot, string nameOrPath)
        {
            if (File.Exists(nameOrPath))
            {
                return Path.GetFullPath(nameOrPath);
            }
            string direct = Path.Combine(repoRoot, "profiles", nameOrPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? nameOrPath : nameOrPath + ".json");
            if (File.Exists(direct))
            {
                return Path.GetFullPath(direct);
            }
            string custom = Path.Combine(repoRoot, "profiles", "custom", nameOrPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? nameOrPath : nameOrPath + ".json");
            if (File.Exists(custom))
            {
                return Path.GetFullPath(custom);
            }
            throw new FileNotFoundException("Profile not found: " + nameOrPath);
        }

        private static void MergeUniqueStrings(List<string> target, List<string> additions)
        {
            if (additions == null) return;
            foreach (string s in additions)
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                if (!target.Any(x => x.Equals(s, StringComparison.OrdinalIgnoreCase)))
                {
                    target.Add(s);
                }
            }
        }

        private static void RemoveStrings(List<string> target, List<string> removals)
        {
            if (removals == null || removals.Count == 0) return;
            var set = new HashSet<string>(removals, StringComparer.OrdinalIgnoreCase);
            target.RemoveAll(x => set.Contains(x));
        }
    }
}
