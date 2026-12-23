using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Principal;
using System.Text.RegularExpressions;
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
            if (ext == ".msixbundle" || ext == ".msix" || ext == ".appxbundle" || ext == ".appx")
                return hdr[0] == 0x50 && hdr[1] == 0x4B && hdr[2] == 0x03 && hdr[3] == 0x04; // ZIP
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
                if (item == null || string.IsNullOrWhiteSpace(item.Filename)) continue;
                string sourceUrl = !string.IsNullOrWhiteSpace(item.Url)
                    ? item.Url
                    : (!string.IsNullOrWhiteSpace(item.WingetId) ? "winget://" + item.WingetId.Trim() : null);
                if (string.IsNullOrWhiteSpace(sourceUrl)) continue;

                string cachedFile = Path.Combine(ctx.InstallersPath, item.Filename);
                if (TestValidInstallerBinary(cachedFile))
                {
                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Cached offline installer", item.Filename);
                    continue;
                }

                string partFile = cachedFile + ".part";
                if (File.Exists(partFile)) File.Delete(partFile);
                try
                {
                    string expectedSha = item.Sha256;
                    string resolvedSha;
                    string resolvedUrl = ResolveDownloadUrl(sourceUrl, item.Filename, out resolvedSha);
                    if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(resolvedSha))
                    {
                        expectedSha = resolvedSha;
                    }

                    DownloadFileWithProgress(resolvedUrl, partFile, "Downloading " + item.Filename, !string.IsNullOrWhiteSpace(expectedSha));
                    if (!string.IsNullOrWhiteSpace(expectedSha))
                    {
                        string actualSha = ProcessHelper.ComputeSha256(partFile);
                        if (!actualSha.Equals(expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(partFile);
                            throw new InvalidDataException(string.Format("SHA-256 mismatch (expected {0}, got {1})", expectedSha, actualSha));
                        }
                    }
                    if (File.Exists(cachedFile)) File.Delete(cachedFile);
                    File.Move(partFile, cachedFile);
                    if (!TestValidInstallerBinary(cachedFile))
                    {
                        File.Delete(cachedFile);
                        throw new InvalidDataException("Downloaded file failed binary header/size validation.");
                    }
                }
                catch (Exception ex)
                {
                    if (File.Exists(partFile)) try { File.Delete(partFile); } catch { }
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Download failed", item.Filename + " (" + ex.Message + ")");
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

                SyncSinglePluginFile(ctx, pl.Id.Trim(), plDir, pl.Filename, pl.Url, pl.Sha256, pl.Id.Trim() + "/" + Path.GetFileName(pl.Filename));

                if (pl.Files != null)
                {
                    foreach (PluginFileEntry dep in pl.Files)
                    {
                        if (dep == null || string.IsNullOrWhiteSpace(dep.Filename)) continue;
                        SyncSinglePluginFile(ctx, pl.Id.Trim(), plDir, dep.Filename, dep.Url, dep.Sha256, pl.Id + "/" + dep.Filename);
                    }
                }
            }
        }

        private static void SyncSinglePluginFile(BuildContext ctx, string pluginId, string destDir, string filename, string url, string expectedSha256, string label)
        {
            string safeName = Path.GetFileName(filename);
            string cachedFile = Path.Combine(destDir, safeName);

            if (string.IsNullOrWhiteSpace(url))
            {
                // Local plugin source: always refresh from repoRoot\plugins\<id>\<file> (or repoRoot\plugins\<file>)
                string localById = Path.Combine(ctx.RepoRoot, "plugins", pluginId, safeName);
                string localFlat = Path.Combine(ctx.RepoRoot, "plugins", filename);
                string localSrc = File.Exists(localById) ? localById : (File.Exists(localFlat) ? localFlat : null);
                if (localSrc != null)
                {
                    File.Copy(localSrc, cachedFile, true);
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Synced local plugin", label);
                }
                else if (File.Exists(cachedFile) && new FileInfo(cachedFile).Length > 0)
                {
                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Cached plugin file", label);
                }
                else
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Plugin file missing", label);
                }
                return;
            }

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

            string partFile = cachedFile + ".part";
            if (File.Exists(partFile)) File.Delete(partFile);
            try
            {
                string resolvedSha;
                string resolvedUrl = ResolveDownloadUrl(url, safeName, out resolvedSha);
                string effectiveSha = !string.IsNullOrWhiteSpace(expectedSha256) ? expectedSha256 : resolvedSha;
                DownloadFileWithProgress(resolvedUrl, partFile, "Downloading " + safeName, !string.IsNullOrWhiteSpace(effectiveSha));
                if (!string.IsNullOrWhiteSpace(effectiveSha))
                {
                    string actual = ProcessHelper.ComputeSha256(partFile);
                    if (!actual.Equals(effectiveSha.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(partFile);
                        throw new InvalidDataException(string.Format("SHA-256 mismatch (expected {0}, got {1})", effectiveSha, actual));
                    }
                }
                if (File.Exists(cachedFile)) File.Delete(cachedFile);
                File.Move(partFile, cachedFile);
            }
            catch (Exception ex)
            {
                if (File.Exists(partFile)) try { File.Delete(partFile); } catch { }
                ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Plugin download failed", label + " (" + ex.Message + ")");
            }
        }

        private static void DownloadFileWithProgress(string url, string destPath, string label, bool hasSha)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long received = 0;
            long total = -1;
            int doneFlag = 0;

            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "base11-builder/" + BuildContext.Version);
                wc.DownloadProgressChanged += (s, e) =>
                {
                    System.Threading.Interlocked.Exchange(ref received, e.BytesReceived);
                    if (e.TotalBytesToReceive > 0)
                    {
                        System.Threading.Interlocked.Exchange(ref total, e.TotalBytesToReceive);
                    }
                };

                System.Threading.Tasks.Task dlTask = wc.DownloadFileTaskAsync(new Uri(url), destPath);
                System.Threading.Tasks.Task uiTask = System.Threading.Tasks.Task.Run(() =>
                {
                    while (System.Threading.Volatile.Read(ref doneFlag) == 0)
                    {
                        long cur = System.Threading.Interlocked.Read(ref received);
                        long tot = System.Threading.Interlocked.Read(ref total);
                        double pct = (tot > 0) ? Math.Min(99.0, (cur * 100.0) / tot) : 0;
                        string detail = (tot > 0)
                            ? string.Format("{0:0.0}/{1:0.0} MB", cur / 1048576.0, tot / 1048576.0)
                            : string.Format("{0:0.0} MB", cur / 1048576.0);
                        ConsoleUi.WriteProgressInline(label, pct, sw.Elapsed, false, detail);
                        System.Threading.Thread.Sleep(120);
                    }
                });

                try
                {
                    dlTask.GetAwaiter().GetResult();
                }
                finally
                {
                    System.Threading.Volatile.Write(ref doneFlag, 1);
                    try { uiTask.Wait(500); } catch { }
                    sw.Stop();
                }

                double finalMb = File.Exists(destPath) ? Math.Round(new FileInfo(destPath).Length / 1048576.0, 1) : 0;
                string doneDetail = hasSha
                    ? string.Format("{0:0.0} MB · sha256", finalMb)
                    : string.Format("{0:0.0} MB", finalMb);
                ConsoleUi.WriteProgressInline(label, 100, sw.Elapsed, true, doneDetail);
            }
        }

        private static string ResolveDownloadUrl(string url, string targetFilename, out string resolvedSha256)
        {
            resolvedSha256 = null;
            if (string.IsNullOrWhiteSpace(url)) return url;

            const string ghPrefix = "github-latest://";
            if (url.StartsWith(ghPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Format: github-latest://owner/repo/asset-wildcard
                string rest = url.Substring(ghPrefix.Length).Trim('/');
                string[] parts = rest.Split(new[] { '/' }, 3);
                if (parts.Length < 3)
                {
                    throw new ArgumentException("Invalid github-latest:// URL (expected github-latest://owner/repo/pattern): " + url);
                }

                string apiUrl = string.Format("https://api.github.com/repos/{0}/{1}/releases/latest", parts[0], parts[1]);
                string regexPattern = "^" + Regex.Escape(parts[2]).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";

                string json;
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "base11-builder/" + BuildContext.Version);
                    wc.Headers.Add("Accept", "application/vnd.github+json");
                    json = wc.DownloadString(apiUrl);
                }

                foreach (Match m in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    string dlUrl = m.Groups[1].Value.Replace("\\/", "/");
                    string assetName = Path.GetFileName(new Uri(dlUrl).AbsolutePath);
                    if (Regex.IsMatch(assetName, regexPattern, RegexOptions.IgnoreCase))
                    {
                        return dlUrl;
                    }
                }
                throw new InvalidOperationException("No release asset matching '" + parts[2] + "' found in " + apiUrl);
            }

            const string wgPrefix = "winget://";
            if (url.StartsWith(wgPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Format: winget://<PackageId> or winget://<PackageId>?type=<wix|msi|exe|msix>
                string spec = url.Substring(wgPrefix.Length).Trim('/');
                string pkgId = spec;
                string explicitType = null;
                int qIdx = spec.IndexOf('?');
                if (qIdx >= 0)
                {
                    pkgId = spec.Substring(0, qIdx).Trim();
                    string query = spec.Substring(qIdx + 1);
                    Match tm = Regex.Match(query, @"(?:^|&)type=([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
                    if (tm.Success) explicitType = tm.Groups[1].Value;
                }

                return ResolveWingetManifest(pkgId, targetFilename, explicitType, out resolvedSha256);
            }

            return url;
        }

        private static string ResolveWingetManifest(string pkgId, string targetFilename, string explicitType, out string sha256)
        {
            sha256 = null;
            string desiredExt = !string.IsNullOrWhiteSpace(targetFilename) ? Path.GetExtension(targetFilename).ToLowerInvariant() : string.Empty;

            var typeAttempts = new List<string>();
            if (!string.IsNullOrWhiteSpace(explicitType))
            {
                typeAttempts.Add(explicitType);
            }
            else
            {
                typeAttempts.Add(null); // default x64 installer
                if (desiredExt == ".msi")
                {
                    typeAttempts.Add("wix");
                    typeAttempts.Add("msi");
                }
                else if (desiredExt == ".msixbundle" || desiredExt == ".msix")
                {
                    typeAttempts.Add("msix");
                }
            }

            string fallbackUrl = null;
            string fallbackSha = null;

            foreach (string instType in typeAttempts)
            {
                string args = string.Format("show --id \"{0}\" --exact --architecture x64 --accept-source-agreements", pkgId);
                if (!string.IsNullOrWhiteSpace(instType))
                {
                    args += " --installer-type " + instType;
                }

                ProcessResult res = ProcessHelper.Run("winget.exe", args, 45000);
                if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut)) continue;

                Match urlMatch = Regex.Match(res.StdOut, @"Installer Url:\s*(\S+)", RegexOptions.IgnoreCase);
                if (!urlMatch.Success) continue;

                string dlUrl = urlMatch.Groups[1].Value.Trim();
                Match shaMatch = Regex.Match(res.StdOut, @"Installer SHA256:\s*([0-9A-Fa-f]{64})", RegexOptions.IgnoreCase);
                string dlSha = shaMatch.Success ? shaMatch.Groups[1].Value.Trim() : null;

                if (fallbackUrl == null)
                {
                    fallbackUrl = dlUrl;
                    fallbackSha = dlSha;
                }

                if (string.IsNullOrEmpty(desiredExt) || dlUrl.EndsWith(desiredExt, StringComparison.OrdinalIgnoreCase))
                {
                    sha256 = dlSha;
                    return dlUrl;
                }
            }

            if (!string.IsNullOrEmpty(fallbackUrl))
            {
                sha256 = fallbackSha;
                return fallbackUrl;
            }

            throw new InvalidOperationException("winget show could not resolve x64 installer URL for package '" + pkgId + "'.");
        }
    }
}
