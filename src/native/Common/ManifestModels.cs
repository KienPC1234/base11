using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Base11.Common
{
    [DataContract]
    public sealed class PackagesManifest
    {
        [DataMember(Name = "profile")]
        public string Profile { get; set; }

        [DataMember(Name = "generated_at")]
        public string GeneratedAt { get; set; }

        [DataMember(Name = "offline_installers")]
        public List<OfflineInstallerEntry> OfflineInstallers { get; set; }

        [DataMember(Name = "winget_packages")]
        public List<string> WingetPackages { get; set; }

        [DataMember(Name = "disable_scheduled_tasks")]
        public List<string> DisableScheduledTasks { get; set; }

        [DataMember(Name = "plugins")]
        public List<PluginEntry> Plugins { get; set; }
    }

    [DataContract]
    public sealed class PluginFileEntry
    {
        [DataMember(Name = "filename")]
        public string Filename { get; set; }

        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }
    }

    [DataContract]
    public sealed class PluginEntry
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "enabled")]
        public bool? Enabled { get; set; }

        [DataMember(Name = "type")]
        public string Type { get; set; }

        [DataMember(Name = "stage")]
        public string Stage { get; set; }

        [DataMember(Name = "filename")]
        public string Filename { get; set; }

        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "args")]
        public string Args { get; set; }

        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }

        [DataMember(Name = "offline_args")]
        public string OfflineArgs { get; set; }

        [DataMember(Name = "references")]
        public List<string> References { get; set; }

        [DataMember(Name = "verify")]
        public PluginVerifyConfig Verify { get; set; }

        [DataMember(Name = "files")]
        public List<PluginFileEntry> Files { get; set; }
    }

    [DataContract]
    public sealed class PluginVerifyConfig
    {
        [DataMember(Name = "files_absent")]
        public List<string> FilesAbsent { get; set; }

        [DataMember(Name = "files_present")]
        public List<string> FilesPresent { get; set; }
    }

    [DataContract]
    public sealed class OfflineInstallerEntry
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "winget_id")]
        public string WingetId { get; set; }

        [DataMember(Name = "filename")]
        public string Filename { get; set; }

        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "args")]
        public string Args { get; set; }

        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }
    }

    [DataContract]
    public sealed class WingetPackageEntry
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }
    }

    [DataContract]
    public sealed class ReleaseMetadata
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "profile")]
        public string Profile { get; set; }

        [DataMember(Name = "edition")]
        public string Edition { get; set; }

        [DataMember(Name = "base11_version")]
        public string Base11Version { get; set; }

        [DataMember(Name = "built_at")]
        public string BuiltAt { get; set; }
    }

    [DataContract]
    public sealed class RegistryTweakEntry
    {
        [DataMember(Name = "hive")]
        public string Hive { get; set; }

        [DataMember(Name = "path")]
        public string Path { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "type")]
        public string Type { get; set; }

        [DataMember(Name = "value")]
        public string Value { get; set; }

        [DataMember(Name = "action")]
        public string Action { get; set; }

        [DataMember(Name = "description")]
        public string Description { get; set; }
    }

    [DataContract]
    public sealed class BrandingConfig
    {
        [DataMember(Name = "enabled")]
        public bool? Enabled { get; set; }

        [DataMember(Name = "oem_manufacturer")]
        public string OemManufacturer { get; set; }

        [DataMember(Name = "oem_model")]
        public string OemModel { get; set; }

        [DataMember(Name = "oem_support_url")]
        public string OemSupportUrl { get; set; }

        [DataMember(Name = "oem_support_hours")]
        public string OemSupportHours { get; set; }

        [DataMember(Name = "dark_mode")]
        public bool? DarkMode { get; set; }

        [DataMember(Name = "clean_taskbar")]
        public bool? CleanTaskbar { get; set; }

        [DataMember(Name = "wallpaper_file")]
        public string Wallpaper { get; set; }

        [DataMember(Name = "lockscreen_file")]
        public string Lockscreen { get; set; }

        [DataMember(Name = "oem_logo_file")]
        public string OemLogo { get; set; }
    }

    [DataContract]
    public sealed class ProfileDocument
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "description")]
        public string Description { get; set; }

        [DataMember(Name = "extends")]
        public string Extends { get; set; }

        [DataMember(Name = "remove_appx")]
        public List<string> RemoveAppx { get; set; }

        [DataMember(Name = "exclude_appx")]
        public List<string> ExcludeAppx { get; set; }

        [DataMember(Name = "enable_features")]
        public List<string> EnableFeatures { get; set; }

        [DataMember(Name = "disable_features")]
        public List<string> DisableFeatures { get; set; }

        [DataMember(Name = "exclude_features")]
        public List<string> ExcludeFeatures { get; set; }

        [DataMember(Name = "remove_capabilities")]
        public List<string> RemoveCapabilities { get; set; }

        [DataMember(Name = "exclude_capabilities")]
        public List<string> ExcludeCapabilities { get; set; }

        [DataMember(Name = "disable_services")]
        public List<string> DisableServices { get; set; }

        [DataMember(Name = "exclude_services")]
        public List<string> ExcludeServices { get; set; }

        [DataMember(Name = "disable_scheduled_tasks")]
        public List<string> DisableScheduledTasks { get; set; }

        [DataMember(Name = "exclude_scheduled_tasks")]
        public List<string> ExcludeScheduledTasks { get; set; }

        [DataMember(Name = "registry_tweaks")]
        public List<RegistryTweakEntry> RegistryTweaks { get; set; }

        [DataMember(Name = "branding")]
        public BrandingConfig Branding { get; set; }

        [DataMember(Name = "remove_onedrive")]
        public bool? RemoveOneDrive { get; set; }

        [DataMember(Name = "auto_launch_installer")]
        public bool? AutoLaunchInstaller { get; set; }

        [DataMember(Name = "offline_installers")]
        public List<OfflineInstallerEntry> OfflineInstallers { get; set; }

        [DataMember(Name = "winget_packages")]
        public List<string> WingetPackages { get; set; }

        [DataMember(Name = "exclude_winget_packages")]
        public List<string> ExcludeWingetPackages { get; set; }

        [DataMember(Name = "plugins")]
        public List<PluginEntry> Plugins { get; set; }

        [DataMember(Name = "exclude_plugins")]
        public List<string> ExcludePlugins { get; set; }
    }

    [DataContract]
    public sealed class EditionEntry
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "edition_id")]
        public string EditionId { get; set; }

        [DataMember(Name = "generic_key")]
        public string GenericKey { get; set; }

        [DataMember(Name = "description")]
        public string Description { get; set; }
    }

    [DataContract]
    public sealed class EditionsDocument
    {
        [DataMember(Name = "editions")]
        public List<EditionEntry> Editions { get; set; }
    }

    public static class JsonHelper
    {
        public static T Load<T>(string filePath) where T : class
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return null;
            }
            string raw = File.ReadAllText(filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(raw);
            using (var ms = new MemoryStream(bytes))
            {
                var serializer = new DataContractJsonSerializer(typeof(T));
                return serializer.ReadObject(ms) as T;
            }
        }

        public static void Save<T>(string filePath, T value)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            using (var ms = new MemoryStream())
            {
                var serializer = new DataContractJsonSerializer(typeof(T));
                serializer.WriteObject(ms, value);
                File.WriteAllText(filePath, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
            }
        }
    }

    public sealed class FileLogger
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly string _logPath;
        private readonly object _sync = new object();

        public FileLogger(string logPath)
        {
            _logPath = logPath;
            string dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        public void Write(string level, string message)
        {
            string line = string.Format("[{0}] [{1}] {2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), level, message);
            lock (_sync)
            {
                try
                {
                    File.AppendAllText(_logPath, line + Environment.NewLine, Utf8NoBom);
                }
                catch
                {
                }
            }
        }
    }
}
