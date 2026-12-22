using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Principal;
using Base11.Common;

namespace Base11.Builder
{
    public static class EnvironmentService
    {
        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static string FindOscdimg()
        {
            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            string[] candidates =
            {
                Path.Combine(pf86, @"Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe"),
                Path.Combine(pf, @"Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe"),
                Path.Combine(pf86, @"Windows Kits\11\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe")
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path)) return path;
            }

            ProcessResult where = ProcessHelper.Run("where.exe", "oscdimg.exe", 5000);
            if (where.ExitCode == 0 && !string.IsNullOrWhiteSpace(where.StdOut))
            {
                string first = where.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                if (File.Exists(first)) return first;
            }

            return null;
        }

        public static string GetDotNetFrameworkVersion(out bool meetsMinimum)
        {
            meetsMinimum = false;
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", false))
                {
                    if (key == null) return "not found";
                    object raw = key.GetValue("Release");
                    if (raw == null) return "unknown";
                    int rel = Convert.ToInt32(raw);
                    meetsMinimum = rel >= 394802; // .NET Framework 4.6.2+
                    if (rel >= 533320) return "4.8.1 (" + rel + ")";
                    if (rel >= 528040) return "4.8 (" + rel + ")";
                    if (rel >= 461808) return "4.7.2 (" + rel + ")";
                    if (rel >= 461308) return "4.7.1 (" + rel + ")";
                    if (rel >= 460798) return "4.7 (" + rel + ")";
                    if (rel >= 394802) return "4.6.2 (" + rel + ")";
                    return "< 4.6.2 (" + rel + ")";
                }
            }
            catch
            {
                return "unknown";
            }
        }

        private static string FindWinget()
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WindowsApps\winget.exe");
            if (File.Exists(local)) return local;

            ProcessResult where = ProcessHelper.Run("where.exe", "winget.exe", 5000);
            if (where.ExitCode == 0 && !string.IsNullOrWhiteSpace(where.StdOut))
            {
                string first = where.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                if (File.Exists(first)) return first;
            }
            return null;
        }

        public static bool InstallWindowsAdkDeploymentTools()
        {
            string winget = FindWinget();
            if (string.IsNullOrEmpty(winget))
            {
                ConsoleUi.WriteSubStep("✗", ConsoleUi.Red, "winget.exe not found", "manual ADK required");
                ConsoleUi.WriteNote("Install Windows ADK (Deployment Tools only) from:");
                ConsoleUi.WriteNote("https://learn.microsoft.com/en-us/windows-hardware/get-started/adk-install");
                return false;
            }

            ConsoleUi.WriteSubStep("▸", ConsoleUi.Cyan, "Installing Windows ADK Deployment Tools", "via winget");
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = winget,
                Arguments = "install --id Microsoft.WindowsADK --exact --source winget --accept-package-agreements --accept-source-agreements --override \"/features OptionId.DeploymentTools /quiet /norestart\"",
                UseShellExecute = false,
                CreateNoWindow = false
            };

            try
            {
                using (var proc = System.Diagnostics.Process.Start(psi))
                {
                    if (proc == null) return false;
                    proc.WaitForExit();
                }
            }
            catch (Exception ex)
            {
                ConsoleUi.WriteSubStep("✗", ConsoleUi.Red, "ADK install failed", ex.Message);
                return false;
            }

            bool ready = !string.IsNullOrEmpty(FindOscdimg());
            if (ready) ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Windows ADK Deployment Tools ready");
            else ConsoleUi.WriteSubStep("✗", ConsoleUi.Red, "oscdimg.exe still not found after install");
            return ready;
        }

        public static bool ValidateEnvironment(BuildContext ctx)
        {
            bool allGood = true;

            if (IsAdministrator())
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Administrator privileges");
            }
            else
            {
                allGood = false;
                if (!ctx.DryRun)
                {
                    throw new UnauthorizedAccessException("Administrator privileges are required to mount ISOs, service WIM images with DISM, and load offline registry hives.");
                }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Administrator privileges", "DryRun only");
            }

            string rootDrive = Path.GetPathRoot(Path.GetFullPath(ctx.WorkDir));
            var di = new DriveInfo(rootDrive);
            double freeGb = Math.Round(di.AvailableFreeSpace / 1073741824.0, 2);
            if (freeGb < 25.0)
            {
                allGood = false;
                if (!ctx.DryRun)
                {
                    throw new IOException(string.Format("Insufficient free disk space on {0}: {1} GB free (minimum 25 GB required).", rootDrive, freeGb));
                }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "WorkDir free space", string.Format("{0:0.00} GB (< 25)", freeGb));
            }
            else
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "WorkDir free space", string.Format("{0:0.00} GB (>= 25)", freeGb));
            }

            if (File.Exists(ctx.IsoPath))
            {
                double isoGb = Math.Round(new FileInfo(ctx.IsoPath).Length / 1073741824.0, 2);
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Source ISO verified", string.Format("{0:0.00} GB", isoGb));
            }
            else
            {
                allGood = false;
                if (!ctx.DryRun)
                {
                    throw new FileNotFoundException("Source ISO not found: " + ctx.IsoPath);
                }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Source ISO not found", Path.GetFileName(ctx.IsoPath));
            }

            bool netOk;
            string netVer = GetDotNetFrameworkVersion(out netOk);
            if (netOk)
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, ".NET Framework runtime", netVer);
            }
            else
            {
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, ".NET Framework runtime", netVer);
            }

            ctx.OscdimgPath = FindOscdimg();
            if (!string.IsNullOrEmpty(ctx.OscdimgPath))
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Windows ADK oscdimg.exe", "found");
            }
            else
            {
                allGood = false;
                if (!ctx.DryRun)
                {
                    throw new FileNotFoundException("Windows ADK oscdimg.exe not found. Install Windows ADK Deployment Tools.");
                }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Windows ADK oscdimg.exe", "missing");
            }

            Console.WriteLine();
            return allGood;
        }

        public static bool TestValidInstallerBinary(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            var fi = new FileInfo(filePath);
            if (fi.Length < 512 * 1024) return false;

            byte[] hdr = new byte[4];
            using (FileStream fs = File.OpenRead(filePath))
            {
                if (fs.Read(hdr, 0, 4) < 4) return false;
            }

            string ext = fi.Extension.ToLowerInvariant();
            if (ext == ".exe") return hdr[0] == 0x4D && hdr[1] == 0x5A; // MZ
            if (ext == ".msi") return hdr[0] == 0xD0 && hdr[1] == 0xCF && hdr[2] == 0x11 && hdr[3] == 0xE0; // OLE MSI
            if (ext == ".msixbundle" || ext == ".msix") return hdr[0] == 0x50 && hdr[1] == 0x4B && hdr[2] == 0x03 && hdr[3] == 0x04; // ZIP
            return false;
        }

        public static void SyncOfflineInstallers(BuildContext ctx, MergedProfile profile)
        {
            List<OfflineInstallerEntry> targets = ctx.CustomOfflineInstallers ?? profile.OfflineInstallers;
            if (!ctx.BundleOfflineApps || targets == null || targets.Count == 0)
            {
                return;
            }

            if (!Directory.Exists(ctx.InstallersPath))
            {
                Directory.CreateDirectory(ctx.InstallersPath);
            }

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            foreach (OfflineInstallerEntry item in targets)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Url) || string.IsNullOrWhiteSpace(item.Filename)) continue;
                string cachedFile = Path.Combine(ctx.InstallersPath, item.Filename);
                if (TestValidInstallerBinary(cachedFile))
                {
                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Cached offline installer", item.Filename);
                    continue;
                }

                string partFile = cachedFile + ".part";
                if (File.Exists(partFile)) File.Delete(partFile);
                Console.WriteLine("  [Offline] Downloading " + item.Name + " -> " + item.Filename + "...");
                try
                {
                    using (var wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "base11-builder/" + BuildContext.Version);
                        wc.DownloadFile(item.Url, partFile);
                    }
                    if (File.Exists(cachedFile)) File.Delete(cachedFile);
                    File.Move(partFile, cachedFile);
                    if (!TestValidInstallerBinary(cachedFile))
                    {
                        File.Delete(cachedFile);
                        throw new InvalidDataException("Downloaded file failed binary header/size validation.");
                    }
                    double mb = Math.Round(new FileInfo(cachedFile).Length / 1048576.0, 1);
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Green, "[OK]") + string.Format(" Downloaded {0} ({1} MB)", item.Filename, mb));
                }
                catch (Exception ex)
                {
                    if (File.Exists(partFile)) try { File.Delete(partFile); } catch { }
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Yellow, "[WARN]") + " Failed to download " + item.Name + ": " + ex.Message);
                }
            }
        }

        public static void SyncPlugins(BuildContext ctx, MergedProfile profile)
        {
            List<PluginEntry> targets = ctx.CustomPlugins ?? profile.Plugins;
            if (targets == null || targets.Count == 0) return;

            string pluginsCacheRoot = Path.Combine(ctx.InstallersPath, "plugins");
            Directory.CreateDirectory(pluginsCacheRoot);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            foreach (PluginEntry pl in targets)
            {
                if (pl == null || (pl.Enabled.HasValue && !pl.Enabled.Value)) continue;
                if (string.IsNullOrWhiteSpace(pl.Id) || string.IsNullOrWhiteSpace(pl.Filename)) continue;

                string plDir = Path.Combine(pluginsCacheRoot, pl.Id.Trim());
                Directory.CreateDirectory(plDir);

                SyncSinglePluginFile(ctx, plDir, pl.Filename, pl.Url, pl.Sha256, pl.Name ?? pl.Id);

                if (pl.Files != null)
                {
                    foreach (PluginFileEntry dep in pl.Files)
                    {
                        if (dep == null || string.IsNullOrWhiteSpace(dep.Filename)) continue;
                        SyncSinglePluginFile(ctx, plDir, dep.Filename, dep.Url, dep.Sha256, pl.Id + "/" + dep.Filename);
                    }
                }
            }
        }

        private static void SyncSinglePluginFile(BuildContext ctx, string destDir, string filename, string url, string expectedSha256, string label)
        {
            string safeName = Path.GetFileName(filename);
            string cachedFile = Path.Combine(destDir, safeName);

            if (File.Exists(cachedFile) && new FileInfo(cachedFile).Length > 0)
            {
                if (string.IsNullOrWhiteSpace(expectedSha256) ||
                    ProcessHelper.ComputeSha256(cachedFile).Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Cached plugin file", label);
                    return;
                }
                File.Delete(cachedFile);
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                // Allow local plugin scripts placed under repoRoot\plugins\<filename>
                string localSrc = Path.Combine(ctx.RepoRoot, "plugins", filename);
                if (File.Exists(localSrc))
                {
                    File.Copy(localSrc, cachedFile, true);
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Copied local plugin", label);
                }
                else
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Plugin file missing", label);
                }
                return;
            }

            string partFile = cachedFile + ".part";
            if (File.Exists(partFile)) File.Delete(partFile);
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "base11-builder/" + BuildContext.Version);
                    wc.DownloadFile(url, partFile);
                }
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    string actual = ProcessHelper.ComputeSha256(partFile);
                    if (!actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(partFile);
                        throw new InvalidDataException(string.Format("SHA-256 mismatch (expected {0}, got {1})", expectedSha256, actual));
                    }
                }
                if (File.Exists(cachedFile)) File.Delete(cachedFile);
                File.Move(partFile, cachedFile);
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Downloaded plugin", label);
            }
            catch (Exception ex)
            {
                if (File.Exists(partFile)) try { File.Delete(partFile); } catch { }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Plugin download failed", label + " (" + ex.Message + ")");
            }
        }
    }
}
