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
        public string DriversPath { get; set; }
        public string InstallersPath { get; set; }
        public string DefaultUsername { get; set; }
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

            string slug = !string.IsNullOrWhiteSpace(ProfilePath)
                ? Path.GetFileNameWithoutExtension(ProfilePath)
                : Profile;
            if (string.IsNullOrWhiteSpace(OutputPath))
            {
                OutputPath = Path.Combine(RepoRoot, "output", string.Format("Base11_26H2_{0}.iso", slug));
            }
        }

        public void Log(string level, string message)
        {
            if (Logger != null) Logger.Write(level, message);
        }
    }
}
