using System;
using System.Collections.Generic;
using System.IO;
using Base11.Common;

namespace Base11.Builder
{
    public sealed class BuildContext
    {
        public const string Version = "0.9.0";

        public string RepoRoot { get; set; }
        public string IsoPath { get; set; }
        public string Profile { get; set; }
        public string ProfilePath { get; set; }
        public string Edition { get; set; }
        public string WorkDir { get; set; }
        public string ExtractDir { get; set; }
        public string MountDir { get; set; }
        public string BootMountDir { get; set; }
        public string OutputPath { get; set; }
        public bool OutputPathExplicit { get; set; }
        public string DetectedVersion { get; set; }
        public string DriversPath { get; set; }
        public string InstallersPath { get; set; }
        public string DefaultUsername { get; set; }
        public string ComputerName { get; set; }
        public string TimeZone { get; set; }
        public string UiLanguage { get; set; }
        public List<string> CustomWingetPackages { get; set; }
        public List<OfflineInstallerEntry> CustomOfflineInstallers { get; set; }
        public List<PluginEntry> CustomPlugins { get; set; }

        public bool BundleOfflineApps { get; set; }
        public bool UseEsd { get; set; }
        public bool KeepWorkDir { get; set; }
        public bool NoBanner { get; set; }
        public bool PauseOnExit { get; set; }
        public bool DryRun { get; set; }

        // Runtime state
        public string WimPath { get; set; }
        public string OscdimgPath { get; set; }
        public string MountedIsoDrive { get; set; }
        public bool SourceIsoMounted { get; set; }
        public bool ImageMounted { get; set; }
        public bool BootImageMounted { get; set; }
        public List<string> LoadedHiveMountNames { get; private set; }
        public FileLogger Logger { get; set; }
        public string LogFilePath { get; set; }

        public BuildContext(string repoRoot)
        {
            RepoRoot = repoRoot;
            Profile = "base";
            Edition = "Windows 11 Pro";
            TimeZone = "auto";
            WorkDir = Path.Combine(repoRoot, "work");
            DriversPath = Path.Combine(repoRoot, "drivers");
            InstallersPath = Path.Combine(repoRoot, "installers");
            LoadedHiveMountNames = new List<string>();
        }

        public void InitializeDerivedPaths()
        {
            ExtractDir = Path.Combine(WorkDir, "iso_extract");
            MountDir = Path.Combine(WorkDir, "mount");
            BootMountDir = Path.Combine(WorkDir, "mount_boot");

            string slug = GetProfileSlug();
            if (string.IsNullOrWhiteSpace(OutputPath))
            {
                OutputPathExplicit = false;
                string ver = string.IsNullOrWhiteSpace(DetectedVersion) ? "Win11" : DetectedVersion;
                OutputPath = Path.Combine(RepoRoot, "output", string.Format("Base11_{0}_{1}.iso", ver, slug));
            }
            else
            {
                OutputPathExplicit = true;
            }
        }

        public string GetProfileSlug()
        {
            return !string.IsNullOrWhiteSpace(ProfilePath)
                ? Path.GetFileNameWithoutExtension(ProfilePath)
                : Profile;
        }

        public void ApplyDetectedVersion(string rawVersion)
        {
            if (string.IsNullOrWhiteSpace(rawVersion)) return;
            string clean = System.Text.RegularExpressions.Regex.Replace(rawVersion.Trim(), @"[^A-Za-z0-9.\-]", "");
            if (string.IsNullOrEmpty(clean)) return;
            DetectedVersion = clean;
            if (!OutputPathExplicit)
            {
                OutputPath = Path.Combine(RepoRoot, "output", string.Format("Base11_{0}_{1}.iso", clean, GetProfileSlug()));
            }
        }

        public string FormatVersionTemplate(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string ver = string.IsNullOrWhiteSpace(DetectedVersion) ? "Win11" : DetectedVersion;
            return text.Replace("{VERSION}", ver);
        }

        public void Log(string level, string message)
        {
            if (Logger != null) Logger.Write(level, message);
        }
    }
}
