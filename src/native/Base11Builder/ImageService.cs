using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Base11.Common;

namespace Base11.Builder
{
    public sealed class WimImageInfo
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
    }

    public static class ImageService
    {
        private static readonly Guid VirtualStorageTypeVendorMicrosoft = new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B");
        private const uint VIRTUAL_STORAGE_TYPE_DEVICE_ISO = 1;
        private const uint VIRTUAL_DISK_ACCESS_READ = 0x000d0000;
        private const uint VIRTUAL_DISK_ACCESS_ATTACH_RO = 0x00010000;
        private const uint VIRTUAL_DISK_ACCESS_DETACH = 0x00040000;
        private const uint OPEN_VIRTUAL_DISK_FLAG_NONE = 0x00000000;
        private const uint ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY = 0x00000001;
        private const uint ATTACH_VIRTUAL_DISK_FLAG_PERMANENT_LIFETIME = 0x00000004;
        private const uint DETACH_VIRTUAL_DISK_FLAG_NONE = 0x00000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct VIRTUAL_STORAGE_TYPE
        {
            public uint DeviceId;
            public Guid VendorId;
        }

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern uint OpenVirtualDisk(
            ref VIRTUAL_STORAGE_TYPE virtualStorageType,
            string path,
            uint virtualDiskAccessMask,
            uint flags,
            IntPtr parameters,
            out IntPtr handle);

        [DllImport("virtdisk.dll")]
        private static extern uint AttachVirtualDisk(
            IntPtr virtualDiskHandle,
            IntPtr securityDescriptor,
            uint flags,
            uint providerSpecificFlags,
            IntPtr parameters,
            IntPtr overlapped);

        [DllImport("virtdisk.dll")]
        private static extern uint DetachVirtualDisk(
            IntPtr virtualDiskHandle,
            uint flags,
            uint providerSpecificFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static ProcessResult RunDismWithProgress(string arguments, string label, int timeoutMs = 1800000)
        {
            if (arguments.IndexOf("/Online", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new InvalidOperationException("SAFETY VIOLATION: /Online is strictly forbidden in offline servicing.");
            }

            var psi = new ProcessStartInfo
            {
                FileName = "dism.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var sw = Stopwatch.StartNew();
            double lastPct = 0;
            int doneFlag = 0;

            using (var proc = new Process { StartInfo = psi })
            {
                proc.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    lock (stdout) { stdout.AppendLine(e.Data); }
                    Match m = Regex.Match(e.Data, @"(\d{1,3}(?:\.\d)?)\s*%");
                    if (m.Success)
                    {
                        double pct;
                        if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pct))
                        {
                            double cur = Volatile.Read(ref lastPct);
                            if (pct > cur) Volatile.Write(ref lastPct, pct);
                        }
                    }
                };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) { stderr.AppendLine(e.Data); } };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                // Dedicated background UI renderer so spinner & elapsed timer stay smooth even when DISM blocks on I/O
                Task uiTask = Task.Run(() =>
                {
                    while (Volatile.Read(ref doneFlag) == 0)
                    {
                        ConsoleUi.WriteProgressInline(label, Volatile.Read(ref lastPct), sw.Elapsed, false, null);
                        Thread.Sleep(150);
                    }
                });

                bool exited = proc.WaitForExit(timeoutMs);
                if (!exited)
                {
                    Volatile.Write(ref doneFlag, 1);
                    try { uiTask.Wait(500); } catch { }
                    try { proc.Kill(); } catch { }
                    Console.WriteLine();
                    throw new TimeoutException("DISM operation timed out: " + label);
                }
                proc.WaitForExit();
                sw.Stop();
                Volatile.Write(ref doneFlag, 1);
                try { uiTask.Wait(500); } catch { }

                if (proc.ExitCode == 0)
                {
                    ConsoleUi.WriteProgressInline(label, 100, sw.Elapsed, true, null);
                }
                else
                {
                    Console.WriteLine();
                }

                return new ProcessResult
                {
                    ExitCode = proc.ExitCode,
                    StdOut = stdout.ToString(),
                    StdErr = stderr.ToString()
                };
            }
        }

        private static ProcessResult RunWithSpinner(string fileName, string arguments, string label, int timeoutMs = 60000)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var sw = Stopwatch.StartNew();

            using (var proc = new Process { StartInfo = psi })
            {
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

                ConsoleUi.WriteProgressInline(label, 0, TimeSpan.Zero, false, null);
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                while (!proc.WaitForExit(200))
                {
                    if (sw.ElapsedMilliseconds > timeoutMs)
                    {
                        try { proc.Kill(); } catch { }
                        Console.WriteLine();
                        return new ProcessResult { ExitCode = -1, StdOut = stdout.ToString(), StdErr = "Timed out after " + (timeoutMs / 1000) + "s." };
                    }
                    ConsoleUi.WriteProgressInline(label, 50, sw.Elapsed, false, "working");
                }
                proc.WaitForExit();
                sw.Stop();
                ConsoleUi.WriteProgressInline(label, proc.ExitCode == 0 ? 100 : 0, sw.Elapsed, true, proc.ExitCode == 0 ? "ok" : ("exit " + proc.ExitCode));
                return new ProcessResult { ExitCode = proc.ExitCode, StdOut = stdout.ToString(), StdErr = stderr.ToString() };
            }
        }

        public static string ResetDirectory(string dirPath)
        {
            if (Directory.Exists(dirPath))
            {
                string dirName = Path.GetFileName(dirPath.TrimEnd('\\'));
                if (File.Exists(Path.Combine(dirPath, @"Windows\System32\ntoskrnl.exe")))
                {
                    RunDismWithProgress(string.Format("/Unmount-Image /MountDir:\"{0}\" /Discard", dirPath), "Discarding " + dirName, 600000);
                }

                RunWithSpinner("cmd.exe", string.Format("/c rd /s /q \"{0}\"", dirPath), "Clearing " + dirName, 60000);
                if (Directory.Exists(dirPath))
                {
                    RunDismWithProgress("/Cleanup-Mountpoints", "Cleaning mountpoints", 120000);
                    RunWithSpinner("cmd.exe", string.Format("/c rd /s /q \"{0}\"", dirPath), "Retrying clear " + dirName, 60000);
                }
                if (Directory.Exists(dirPath))
                {
                    // Leftover TrustedInstaller-owned WinSxS stub from an interrupted build; avoid hanging on recursive takeown/icacls
                    string fallbackDir = dirPath.TrimEnd('\\') + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Stale ACL-locked stub", dirName + " -> using " + Path.GetFileName(fallbackDir));
                    Directory.CreateDirectory(fallbackDir);
                    return fallbackDir;
                }
            }
            Directory.CreateDirectory(dirPath);
            return dirPath;
        }

        private static void CleanupStaleMounts(BuildContext ctx)
        {
            ProcessResult res = RunWithSpinner("dism.exe", "/English /Get-MountedWimInfo", "Checking stale WIM mounts", 45000);
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
            {
                if (res.ExitCode != 0)
                {
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "Get-MountedWimInfo warning", res.StdErr.Trim().Length > 0 ? res.StdErr.Trim() : ("exit " + res.ExitCode));
                }
                return;
            }

            string currentMount = null;
            string currentImage = null;
            var toDiscard = new List<string>();
            string targetMount = Path.GetFullPath(ctx.MountDir).TrimEnd('\\');
            string targetExtract = Path.GetFullPath(ctx.ExtractDir).TrimEnd('\\');

            foreach (string rawLine in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                Match mDir = Regex.Match(line, @"^Mount Dir\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                if (mDir.Success) { currentMount = mDir.Groups[1].Value.Trim(); continue; }
                Match mImg = Regex.Match(line, @"^Image File\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                if (mImg.Success)
                {
                    currentImage = mImg.Groups[1].Value.Trim();
                    bool matchMount = !string.IsNullOrEmpty(currentMount) &&
                                      currentMount.TrimEnd('\\').Equals(targetMount, StringComparison.OrdinalIgnoreCase);
                    bool matchImg = !string.IsNullOrEmpty(currentImage) &&
                                    currentImage.StartsWith(targetExtract, StringComparison.OrdinalIgnoreCase);
                    if ((matchMount || matchImg) && !string.IsNullOrEmpty(currentMount))
                    {
                        toDiscard.Add(currentMount);
                    }
                    currentMount = null;
                    currentImage = null;
                }
            }

            foreach (string staleDir in toDiscard.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                RunDismWithProgress(string.Format("/Unmount-Image /MountDir:\"{0}\" /Discard", staleDir), "Discarding stale WIM", 600000);
            }
            if (toDiscard.Count > 0)
            {
                RunDismWithProgress("/Cleanup-Mountpoints", "Cleaning mountpoints", 120000);
            }
        }

        private static void ClearReadOnlyAttributes(string dirPath)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(entry);
                    if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                    {
                        File.SetAttributes(entry, attr & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
                    }
                }
                catch { }
            }
            try
            {
                FileAttributes rootAttr = File.GetAttributes(dirPath);
                if ((rootAttr & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(dirPath, rootAttr & ~FileAttributes.ReadOnly);
                }
            }
            catch { }
        }

        public static string MountIso(BuildContext ctx)
        {
            var before = new HashSet<string>(DriveInfo.GetDrives().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);

            var vst = new VIRTUAL_STORAGE_TYPE
            {
                DeviceId = VIRTUAL_STORAGE_TYPE_DEVICE_ISO,
                VendorId = VirtualStorageTypeVendorMicrosoft
            };

            IntPtr handle;
            uint res = OpenVirtualDisk(ref vst, ctx.IsoPath, VIRTUAL_DISK_ACCESS_READ | VIRTUAL_DISK_ACCESS_ATTACH_RO, OPEN_VIRTUAL_DISK_FLAG_NONE, IntPtr.Zero, out handle);
            if (res != 0)
            {
                throw new IOException("OpenVirtualDisk failed for ISO (Win32 error " + res + "): " + ctx.IsoPath);
            }

            try
            {
                res = AttachVirtualDisk(handle, IntPtr.Zero, ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY | ATTACH_VIRTUAL_DISK_FLAG_PERMANENT_LIFETIME, 0, IntPtr.Zero, IntPtr.Zero);
                if (res != 0 && res != 0x800700AA) // already attached
                {
                    throw new IOException("AttachVirtualDisk failed for ISO (Win32 error " + res + ").");
                }
            }
            finally
            {
                CloseHandle(handle);
            }

            ctx.SourceIsoMounted = true;
            for (int i = 0; i < 20; i++)
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (!before.Contains(d.Name) && d.IsReady)
                    {
                        ctx.MountedIsoDrive = d.Name;
                        return d.Name;
                    }
                }
                Thread.Sleep(250);
            }

            // Fallback: check any ready CD-ROM containing sources\install.wim or install.esd
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType == DriveType.CDRom && d.IsReady)
                {
                    if (File.Exists(Path.Combine(d.Name, @"sources\install.wim")) ||
                        File.Exists(Path.Combine(d.Name, @"sources\install.esd")))
                    {
                        ctx.MountedIsoDrive = d.Name;
                        return d.Name;
                    }
                }
            }

            throw new IOException("ISO mounted but no drive letter became ready.");
        }

        public static void DismountIso(BuildContext ctx)
        {
            if (!ctx.SourceIsoMounted || string.IsNullOrEmpty(ctx.IsoPath)) return;
            try
            {
                var vst = new VIRTUAL_STORAGE_TYPE
                {
                    DeviceId = VIRTUAL_STORAGE_TYPE_DEVICE_ISO,
                    VendorId = VirtualStorageTypeVendorMicrosoft
                };
                IntPtr handle;
                if (OpenVirtualDisk(ref vst, ctx.IsoPath, VIRTUAL_DISK_ACCESS_DETACH, OPEN_VIRTUAL_DISK_FLAG_NONE, IntPtr.Zero, out handle) == 0)
                {
                    try { DetachVirtualDisk(handle, DETACH_VIRTUAL_DISK_FLAG_NONE, 0); }
                    finally { CloseHandle(handle); }
                }
            }
            catch { }
            ctx.SourceIsoMounted = false;
            ctx.MountedIsoDrive = null;
        }

        public static void CopyDirectoryWithProgress(string sourceDir, string destDir, string label)
        {
            var files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
            long totalBytes = 0;
            var smallFiles = new List<string>();
            var largeFiles = new List<string>();
            foreach (string f in files)
            {
                long len = new FileInfo(f).Length;
                totalBytes += len;
                if (len >= 64L * 1024 * 1024) largeFiles.Add(f);
                else smallFiles.Add(f);
            }
            if (totalBytes <= 0) totalBytes = 1;

            long copiedBytes = 0;
            int doneFlag = 0;
            var sw = Stopwatch.StartNew();

            // Dedicated UI ticker decoupled from disk I/O threads
            Task uiTask = Task.Run(() =>
            {
                while (Volatile.Read(ref doneFlag) == 0)
                {
                    long cur = Interlocked.Read(ref copiedBytes);
                    double pct = (cur * 100.0) / totalBytes;
                    string extra = string.Format("{0:0.00}/{1:0.00} GB", cur / 1073741824.0, totalBytes / 1073741824.0);
                    ConsoleUi.WriteProgressInline(label, pct, sw.Elapsed, false, extra);
                    Thread.Sleep(150);
                }
            });

            try
            {
                // Copy small files in parallel utilizing CPU/NVMe queue depth
                var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, Math.Min(16, Environment.ProcessorCount)) };
                Parallel.ForEach(smallFiles, opts, srcFile =>
                {
                    CopySingleFile(sourceDir, destDir, srcFile, 256 * 1024, ref copiedBytes);
                });

                // Stream large files sequentially with 4 MB buffer to avoid SSD thrashing
                foreach (string srcFile in largeFiles)
                {
                    CopySingleFile(sourceDir, destDir, srcFile, 4 * 1024 * 1024, ref copiedBytes);
                }
            }
            finally
            {
                Volatile.Write(ref doneFlag, 1);
                try { uiTask.Wait(500); } catch { }
            }

            sw.Stop();
            string doneExtra = string.Format("{0:0.00}/{1:0.00} GB", totalBytes / 1073741824.0, totalBytes / 1073741824.0);
            ConsoleUi.WriteProgressInline(label, 100, sw.Elapsed, true, doneExtra);
        }

        private static void CopySingleFile(string sourceDir, string destDir, string srcFile, int bufferSize, ref long copiedBytes)
        {
            string rel = srcFile.Substring(sourceDir.Length).TrimStart('\\', '/');
            string dstFile = Path.Combine(destDir, rel);
            string dstParent = Path.GetDirectoryName(dstFile);
            if (!Directory.Exists(dstParent)) Directory.CreateDirectory(dstParent);

            byte[] buffer = new byte[bufferSize];
            using (var input = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            using (var output = new FileStream(dstFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, FileOptions.SequentialScan))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    Interlocked.Add(ref copiedBytes, read);
                }
            }
            try { File.SetAttributes(dstFile, FileAttributes.Normal); } catch { }
        }

        public static List<WimImageInfo> GetWimEditions(string wimOrEsdPath)
        {
            ProcessResult res = ProcessHelper.Run("dism.exe", string.Format("/English /Get-WimInfo /WimFile:\"{0}\"", wimOrEsdPath), 60000);
            if (res.ExitCode != 0)
            {
                throw new InvalidOperationException("Failed to inspect WIM/ESD image: " + res.StdOut + " " + res.StdErr);
            }

            var list = new List<WimImageInfo>();
            WimImageInfo current = null;
            foreach (string rawLine in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                Match idx = Regex.Match(line, @"^Index\s*:\s*(\d+)$", RegexOptions.IgnoreCase);
                if (idx.Success)
                {
                    current = new WimImageInfo { Index = int.Parse(idx.Groups[1].Value) };
                    list.Add(current);
                    continue;
                }
                if (current != null)
                {
                    Match name = Regex.Match(line, @"^Name\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (name.Success) current.Name = name.Groups[1].Value.Trim();
                    Match desc = Regex.Match(line, @"^Description\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (desc.Success) current.Description = desc.Groups[1].Value.Trim();
                }
            }
            return list;
        }

        public static List<string> GetWimLanguages(string wimOrEsdPath, int index)
        {
            ProcessResult res = ProcessHelper.Run("dism.exe", string.Format("/English /Get-WimInfo /WimFile:\"{0}\" /Index:{1}", wimOrEsdPath, index), 60000);
            var langs = new List<string>();
            if (res.ExitCode != 0) return langs;

            bool inLangSection = false;
            foreach (string rawLine in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("Languages :", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Languages:", StringComparison.OrdinalIgnoreCase))
                {
                    inLangSection = true;
                    continue;
                }
                if (inLangSection)
                {
                    Match m = Regex.Match(line, @"^([a-z]{2,3}-[A-Za-z0-9-]+)(?:\s+\(Default\))?$");
                    if (m.Success)
                    {
                        langs.Add(m.Groups[1].Value);
                    }
                    else if (line.Contains(":"))
                    {
                        inLangSection = false;
                    }
                }
            }
            return langs;
        }

        public static void ExtractAndMountImage(BuildContext ctx)
        {
            ConsoleUi.WriteStageHeader(2, 4, "Image Extraction");
            CleanupStaleMounts(ctx);
            ctx.MountDir = ResetDirectory(ctx.MountDir);
            ctx.ExtractDir = ResetDirectory(ctx.ExtractDir);

            string drive = MountIso(ctx);
            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Mounted source ISO", drive);

            CopyDirectoryWithProgress(drive, ctx.ExtractDir, "Extracting ISO contents");
            DismountIso(ctx);

            string sourcesDir = Path.Combine(ctx.ExtractDir, "sources");
            string installWim = Path.Combine(sourcesDir, "install.wim");
            string installEsd = Path.Combine(sourcesDir, "install.esd");
            string sourceImage = File.Exists(installWim) ? installWim : (File.Exists(installEsd) ? installEsd : null);
            if (sourceImage == null)
            {
                throw new FileNotFoundException("Neither sources\\install.wim nor sources\\install.esd found in extracted ISO.");
            }

            ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Inspecting image editions", Path.GetFileName(sourceImage));
            List<WimImageInfo> editions = GetWimEditions(sourceImage);
            WimImageInfo target = editions.FirstOrDefault(e => !string.IsNullOrEmpty(e.Name) && e.Name.Equals(ctx.Edition, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                ConsoleUi.WriteSubStep("✗", ConsoleUi.Red, "Edition not found", ctx.Edition);
                foreach (WimImageInfo ed in editions)
                {
                    ConsoleUi.WriteNote(string.Format("Index {0}: {1}", ed.Index, ed.Name));
                }
                throw new InvalidOperationException("Target edition '" + ctx.Edition + "' not found in source image.");
            }

            if (string.IsNullOrWhiteSpace(ctx.UiLanguage))
            {
                List<string> langs = GetWimLanguages(sourceImage, target.Index);
                ctx.UiLanguage = langs.Count > 0 ? langs[0] : "en-US";
                ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Auto-detected UILanguage", ctx.UiLanguage);
            }

            ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Target edition", string.Format("index {0}", target.Index));
            string compactWim = Path.Combine(sourcesDir, "install_compact.wim");
            ProcessResult exportRes = RunDismWithProgress(
                string.Format("/Export-Image /SourceImageFile:\"{0}\" /SourceIndex:{1} /DestinationImageFile:\"{2}\" /Compress:fast",
                    sourceImage, target.Index, compactWim),
                "Exporting " + target.Name);
            if (exportRes.ExitCode != 0)
            {
                throw new InvalidOperationException("DISM /Export-Image failed (exit " + exportRes.ExitCode + "): " + exportRes.StdOut);
            }

            if (File.Exists(installWim)) File.Delete(installWim);
            if (File.Exists(installEsd)) File.Delete(installEsd);
            File.Move(compactWim, installWim);
            ctx.WimPath = installWim;

            ProcessResult mountRes = RunDismWithProgress(
                string.Format("/Mount-Image /ImageFile:\"{0}\" /Index:1 /MountDir:\"{1}\"", ctx.WimPath, ctx.MountDir),
                "Mounting install.wim");
            if (mountRes.ExitCode != 0)
            {
                throw new InvalidOperationException("DISM /Mount-Image failed (exit " + mountRes.ExitCode + "): " + mountRes.StdOut);
            }

            ctx.ImageMounted = true;
            Console.WriteLine();
        }

        public static void CommitAndUnmountImage(BuildContext ctx)
        {
            ConsoleUi.WriteStageHeader(4, 4, "Build Output ISO");
            ProcessResult res = RunDismWithProgress(
                string.Format("/Unmount-Image /MountDir:\"{0}\" /Commit", ctx.MountDir),
                "Committing install.wim");
            if (res.ExitCode != 0)
            {
                throw new InvalidOperationException("DISM /Unmount-Image /Commit failed (exit " + res.ExitCode + "): " + res.StdOut);
            }
            ctx.ImageMounted = false;

            if (ctx.UseEsd)
            {
                ConsoleUi.WriteNote("Compressing install.wim -> install.esd (recovery mode, may take several minutes)");
                string esdPath = Path.Combine(Path.GetDirectoryName(ctx.WimPath), "install.esd");
                ProcessResult esdRes = RunDismWithProgress(
                    string.Format("/Export-Image /SourceImageFile:\"{0}\" /SourceIndex:1 /DestinationImageFile:\"{1}\" /Compress:recovery /CheckIntegrity",
                        ctx.WimPath, esdPath),
                    "Compressing install.esd");
                if (esdRes.ExitCode != 0)
                {
                    throw new InvalidOperationException("DISM ESD export failed (exit " + esdRes.ExitCode + "): " + esdRes.StdOut);
                }
                File.Delete(ctx.WimPath);
                ctx.WimPath = esdPath;
            }
            else
            {
                // Re-export WIM with /Compress:max to reclaim deleted Appx/WinSxS space and switch from XPRESS (/Compress:fast) to LZX
                string trimmedWim = Path.Combine(Path.GetDirectoryName(ctx.WimPath), "install_trimmed.wim");
                if (File.Exists(trimmedWim)) File.Delete(trimmedWim);
                ProcessResult optRes = RunDismWithProgress(
                    string.Format("/Export-Image /SourceImageFile:\"{0}\" /SourceIndex:1 /DestinationImageFile:\"{1}\" /Compress:max /CheckIntegrity",
                        ctx.WimPath, trimmedWim),
                    "Optimizing install.wim (LZX)");
                if (optRes.ExitCode == 0 && File.Exists(trimmedWim))
                {
                    long oldBytes = new FileInfo(ctx.WimPath).Length;
                    long newBytes = new FileInfo(trimmedWim).Length;
                    File.Delete(ctx.WimPath);
                    File.Move(trimmedWim, ctx.WimPath);
                    double savedMb = Math.Round((oldBytes - newBytes) / 1048576.0, 0);
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Reclaimed WIM space",
                        string.Format("{0:0.00} GB (saved {1:0} MB)", newBytes / 1073741824.0, Math.Max(0, savedMb)));
                }
                else
                {
                    if (File.Exists(trimmedWim)) { try { File.Delete(trimmedWim); } catch { } }
                    ConsoleUi.WriteSubStep("⚠", ConsoleUi.Yellow, "WIM LZX optimize skipped", "exit " + optRes.ExitCode);
                }
            }
        }

        public static void SafeCleanup(BuildContext ctx)
        {
            bool hadWork = ctx.LoadedHiveMountNames.Count > 0 || ctx.ImageMounted || ctx.BootImageMounted || ctx.SourceIsoMounted;
            if (!hadWork) return;

            ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Fail-safe cleanup", "running");
            RegistryService.UnloadAllTrackedHives(ctx);

            if (ctx.ImageMounted && Directory.Exists(ctx.MountDir))
            {
                ConsoleUi.WriteSubStep("·", ConsoleUi.Yellow, "Discarding mounted image", Path.GetFileName(ctx.MountDir));
                ProcessHelper.Run("dism.exe", string.Format("/Unmount-Image /MountDir:\"{0}\" /Discard", ctx.MountDir), 300000);
                ctx.ImageMounted = false;
            }
            if (ctx.BootImageMounted && Directory.Exists(ctx.BootMountDir))
            {
                ProcessHelper.Run("dism.exe", string.Format("/Unmount-Image /MountDir:\"{0}\" /Discard", ctx.BootMountDir), 180000);
                ctx.BootImageMounted = false;
            }
            DismountIso(ctx);
            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Fail-safe cleanup", "done");
        }
    }
}
