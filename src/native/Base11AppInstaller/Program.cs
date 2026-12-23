using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Base11.Common;

namespace Base11.AppInstaller
{
    internal static class Program
    {
        private const string BaseDir = @"C:\Base11";
        private const int STD_OUTPUT_HANDLE = -11;
        private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;

        private const string Esc = "\x1b";
        private const string Reset = "\x1b[0m";
        private const string Bold = "\x1b[1m";
        private const string Dim = "\x1b[2m";
        private const string Cyan = "\x1b[96m";
        private const string Green = "\x1b[92m";
        private const string Yellow = "\x1b[93m";
        private const string Red = "\x1b[91m";
        private const string White = "\x1b[97m";
        private const string Gray = "\x1b[90m";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        private static bool _ansiEnabled;

        private static int Main(string[] args)
        {
            Console.Title = "base11 // App Installer";
            Console.OutputEncoding = Encoding.UTF8;
            _ansiEnabled = EnableVirtualTerminal();

            string logPath = Path.Combine(BaseDir, "install.log");
            string packagesPath = Path.Combine(BaseDir, "packages.json");
            string donePath = Path.Combine(BaseDir, "offline-done.json");
            string releasePath = Path.Combine(BaseDir, "release.json");

            var log = new FileLogger(logPath);

            ReleaseMetadata release = null;
            PackagesManifest manifest = null;
            HashSet<string> offlineDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try { release = JsonHelper.Load<ReleaseMetadata>(releasePath); } catch { }
            try { manifest = JsonHelper.Load<PackagesManifest>(packagesPath); } catch (Exception ex) { log.Write("WARN", "packages.json load error: " + ex.Message); }
            try
            {
                List<string> doneList = JsonHelper.Load<List<string>>(donePath);
                if (doneList != null)
                {
                    foreach (string id in doneList)
                    {
                        if (!string.IsNullOrWhiteSpace(id)) offlineDone.Add(id.Trim());
                    }
                }
            }
            catch { }

            string profileName = (manifest != null && !string.IsNullOrEmpty(manifest.Profile))
                ? manifest.Profile
                : (release != null && !string.IsNullOrEmpty(release.Profile) ? release.Profile : "base");
            string version = (release != null && !string.IsNullOrEmpty(release.Base11Version)) ? release.Base11Version : "0.9.0";
            string titleModel = (release != null && !string.IsNullOrEmpty(release.Name)) ? release.Name : "Base11";

            DrawHeader(titleModel, profileName, version, logPath);
            log.Write("INFO", string.Format("Starting Base11AppInstaller (v{0}, profile={1}).", version, profileName));

            int okCount = 0;
            int skipCount = 0;
            int failCount = 0;

            // Step 1: Verify user theme & wallpaper
            DrawStepHeader(1, 4, 10, "Verify Dark Mode & 4K Wallpaper");
            VerifyUserDesktopTheme(log);

            // Step 2: Check internet connectivity
            DrawStepHeader(2, 4, 30, "Check Internet Connectivity");
            bool isOnline = EnsureOnlineWithPrompt(log);

            // Step 3: Verify / bootstrap winget
            DrawStepHeader(3, 4, 55, "Verify Windows Package Manager (winget)");
            string wingetExe = null;
            if (isOnline)
            {
                wingetExe = EnsureWingetReady(log);
            }
            else
            {
                WriteStatus("SKIP", "Offline mode selected; skipping winget bootstrap.");
                log.Write("SKIP", "Offline mode selected; skipping winget bootstrap.");
            }

            // Step 4: Install configured online winget packages
            DrawStepHeader(4, 4, 75, "Install Online Packages via winget");
            List<string> packages = (manifest != null && manifest.WingetPackages != null)
                ? manifest.WingetPackages
                : new List<string>();

            if (!isOnline || string.IsNullOrEmpty(wingetExe))
            {
                WriteStatus("WARN", "Skipping online winget installations (offline or winget unavailable).");
                log.Write("WARN", "Skipping online winget installations.");
            }
            else if (packages.Count == 0)
            {
                WriteStatus("SKIP", "No online winget packages configured for this profile.");
                log.Write("SKIP", "No online winget packages configured.");
            }
            else
            {
                for (int i = 0; i < packages.Count; i++)
                {
                    string rawId = packages[i];
                    if (string.IsNullOrWhiteSpace(rawId)) continue;

                    string pkgId = rawId.Trim();

                    if (offlineDone.Contains(pkgId))
                    {
                        WriteStatus("SKIP", string.Format("{0} - already installed offline", pkgId));
                        log.Write("SKIP", string.Format("Already installed offline: {0}", pkgId));
                        skipCount++;
                        continue;
                    }

                    Console.Write("   " + Style(Cyan, ">") + string.Format(" [{0}/{1}] Installing {2}...", i + 1, packages.Count, pkgId));
                    string wgArgs = string.Format(
                        "install --id \"{0}\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                        pkgId);
                    ProcessResult res = ProcessHelper.Run(wingetExe, wgArgs, 600000);

                    // 0 = OK, 3010 = OK reboot required, -1978335189 = already installed, -1978335135 = no applicable upgrade
                    if (res.ExitCode == 0 || res.ExitCode == 3010)
                    {
                        Console.WriteLine(" " + Style(Green, "[OK]"));
                        log.Write("OK", string.Format("Installed {0} exit={1}", pkgId, res.ExitCode));
                        okCount++;
                    }
                    else if (res.ExitCode == -1978335189 || res.ExitCode == -1978335135)
                    {
                        Console.WriteLine(" " + Style(Yellow, "[ALREADY INSTALLED]"));
                        log.Write("OK", string.Format("Already installed: {0}", pkgId));
                        skipCount++;
                    }
                    else
                    {
                        Console.WriteLine(" " + Style(Red, "[FAILED: " + res.ExitCode + "]"));
                        log.Write("FAILED", string.Format("Failed {0} exit={1}", pkgId, res.ExitCode));
                        failCount++;
                    }
                }
            }

            DrawOverallBar(100, 4, 4);
            DrawSummaryCard(okCount, skipCount, failCount, logPath);
            log.Write("INFO", string.Format("Finished: ok={0}, skipped={1}, failed={2}.", okCount, skipCount, failCount));

            bool completedAll = (failCount == 0) && (packages.Count == 0 || (isOnline && !string.IsNullOrEmpty(wingetExe)));
            if (completedAll)
            {
                CleanupBase11KeepLogs(log);
                WriteStatus("OK", @"Cleaned C:\Base11 (logs preserved).");
            }

            Console.WriteLine();
            Console.Write("  Press Enter to close...");
            Console.ReadLine();

            if (completedAll)
            {
                ScheduleSelfDelete(Path.Combine(BaseDir, "Base11AppInstaller.exe"));
            }
            return failCount > 0 ? 1 : 0;
        }

        private static void CleanupBase11KeepLogs(FileLogger log)
        {
            string selfExe = Path.Combine(BaseDir, "Base11AppInstaller.exe");
            try
            {
                string publicDesktop = Environment.GetEnvironmentVariable("PUBLIC");
                if (string.IsNullOrWhiteSpace(publicDesktop)) publicDesktop = @"C:\Users\Public";
                string desktopLnk = Path.Combine(publicDesktop, @"Desktop\Base11 App Installer.lnk");
                if (File.Exists(desktopLnk))
                {
                    try { File.Delete(desktopLnk); } catch { }
                }

                foreach (string dir in Directory.GetDirectories(BaseDir))
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
                foreach (string file in Directory.GetFiles(BaseDir))
                {
                    if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                    if (file.Equals(selfExe, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(file); } catch { }
                }
                log.Write("OK", @"Cleaned C:\Base11 staging files and Desktop shortcut (logs preserved).");
            }
            catch (Exception ex)
            {
                log.Write("WARN", "Post-install cleanup note: " + ex.Message);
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

        private static bool EnableVirtualTerminal()
        {
            try
            {
                IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
                uint mode;
                if (!GetConsoleMode(handle, out mode)) return false;
                return SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
            }
            catch
            {
                return false;
            }
        }

        private static string Style(string ansi, string text)
        {
            return _ansiEnabled ? ansi + text + Reset : text;
        }

        private static void DrawHeader(string model, string profile, string version, string logPath)
        {
            string[] logo =
            {
                " ███████████    █████████    █████████  ██████████    ████  ████ ",
                "░░███░░░░░███  ███░░░░░███  ███░░░░░███░░███░░░░░█   ░░███ ░░███ ",
                " ░███    ░███ ░███    ░███ ░███    ░░░  ░███  █ ░     ░███  ░███ ",
                " ░██████████  ░███████████ ░░█████████  ░██████       ░███  ░███ ",
                " ░███░░░░░███ ░███░░░░░███  ░░░░░░░░███ ░███░░█       ░███  ░███ ",
                " ░███    ░███ ░███    ░███  ███    ░███ ░███ ░   █    ░███  ░███ ",
                " ███████████  █████   █████░░█████████  ██████████    █████ █████",
                "░░░░░░░░░░░  ░░░░░   ░░░░░  ░░░░░░░░░  ░░░░░░░░░░    ░░░░░ ░░░░░ "
            };
            string[] grad =
            {
                "\x1b[38;2;56;189;248m",
                "\x1b[38;2;72;176;250m",
                "\x1b[38;2;88;163;252m",
                "\x1b[38;2;104;150;252m",
                "\x1b[38;2;120;138;250m",
                "\x1b[38;2;134;128;248m",
                "\x1b[38;2;148;120;246m",
                "\x1b[38;2;100;116;139m"
            };

            Console.WriteLine();
            Console.WriteLine("  " + Style(Cyan, "╔" + new string('═', 74) + "╗"));
            for (int i = 0; i < logo.Length; i++)
            {
                string line = "    " + logo[i] + "     ";
                Console.WriteLine("  " + Style(Cyan, "║") + Style(grad[i], line) + Style(Cyan, "║"));
            }
            string subLeft = string.Format("  {0}  //  App Installer", model);
            string subRight = string.Format("v{0}  ", version);
            int pad = Math.Max(1, 74 - subLeft.Length - subRight.Length);
            Console.WriteLine("  " + Style(Cyan, "║") + Style(White, subLeft) + new string(' ', pad) + Style(Gray, subRight) + Style(Cyan, "║"));
            Console.WriteLine("  " + Style(Cyan, "╚" + new string('═', 74) + "╝"));
            Console.WriteLine("   " + Style(Cyan, "●") + string.Format(" Profile: {0}   |   Log: {1}", profile, logPath));
            Console.WriteLine();
        }

        private static void DrawOverallBar(int percent, int step, int totalSteps)
        {
            int width = 32;
            int filled = (int)Math.Round(width * (percent / 100.0));
            string bar = new string('█', filled) + new string('░', width - filled);
            Console.WriteLine("  " + Style(Gray, "OVERALL ") + "[" + Style(Green, bar) + "] " +
                              Style(White, percent.ToString().PadLeft(3) + "%") +
                              Style(Gray, string.Format("  Step {0}/{1}", step, totalSteps)));
        }

        private static void DrawStepHeader(int step, int totalSteps, int percent, string title)
        {
            Console.WriteLine();
            DrawOverallBar(percent, step, totalSteps);
            string label = string.Format(" [{0}/{1}] {2} ", step, totalSteps, title);
            int fill = Math.Max(2, 73 - label.Length);
            Console.WriteLine("  " + Style(Cyan, "╭─" + label + new string('─', fill) + "╮"));
        }

        private static void WriteStatus(string tag, string message)
        {
            string color = Gray;
            if (tag == "OK") color = Green;
            else if (tag == "WARN") color = Yellow;
            else if (tag == "FAILED") color = Red;
            else if (tag == "SKIP") color = Cyan;

            Console.WriteLine("   " + Style(color, "[" + tag + "]").PadRight(_ansiEnabled ? 18 : 9) + " " + message);
        }

        private static void DrawSummaryCard(int ok, int skipped, int failed, string logPath)
        {
            string borderColor = failed == 0 ? Green : Yellow;
            Console.WriteLine();
            Console.WriteLine("  " + Style(borderColor, "╭─ Summary " + new string('─', 64) + "╮"));
            Console.WriteLine("  " + Style(borderColor, "│") +
                              string.Format("  Installed: {0}   Skipped: {1}   Failed: {2}", ok, skipped, failed).PadRight(74) +
                              Style(borderColor, "│"));
            Console.WriteLine("  " + Style(borderColor, "│") +
                              ("  Log File : " + logPath).PadRight(74) +
                              Style(borderColor, "│"));
            Console.WriteLine("  " + Style(borderColor, "╰" + new string('─', 74) + "╯"));
        }

        private static void VerifyUserDesktopTheme(FileLogger log)
        {
            try
            {
                using (RegistryKey pers = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (pers != null)
                    {
                        pers.SetValue("AppsUseLightTheme", 0, RegistryValueKind.DWord);
                        pers.SetValue("SystemUsesLightTheme", 0, RegistryValueKind.DWord);
                    }
                }
                using (RegistryKey search = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Search"))
                {
                    if (search != null)
                    {
                        search.SetValue("SearchboxTaskbarMode", 1, RegistryValueKind.DWord);
                    }
                }
                using (RegistryKey adv = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
                {
                    if (adv != null)
                    {
                        adv.SetValue("HideFileExt", 0, RegistryValueKind.DWord);
                        adv.SetValue("ShowTaskViewButton", 0, RegistryValueKind.DWord);
                        adv.SetValue("TaskbarMn", 0, RegistryValueKind.DWord);
                        try { adv.SetValue("TaskbarDa", 0, RegistryValueKind.DWord); } catch { }
                    }
                }

                string wallDir = @"C:\Windows\Web\Wallpaper\Base11";
                string wallPath = new[] { "wallpaper.png", "wallpaper.jpg" }
                    .Select(f => Path.Combine(wallDir, f))
                    .FirstOrDefault(File.Exists);

                if (!string.IsNullOrEmpty(wallPath))
                {
                    Base11Native.Wallpaper.Apply(wallPath);
                    WriteStatus("OK", "Dark Mode, compact Search icon & 4K wallpaper verified (" + Path.GetFileName(wallPath) + ").");
                    log.Write("OK", "Verified Dark Mode, compact Search icon and wallpaper: " + wallPath);
                }
                else
                {
                    WriteStatus("OK", "Dark Mode, compact Search icon & Explorer settings verified.");
                    log.Write("OK", "Verified Dark Mode, compact Search icon and Explorer settings.");
                }

                // Remove any pinned Edge taskbar shortcut for the current user before reloading Explorer
                try
                {
                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    string edgeTaskbar = Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk");
                    if (File.Exists(edgeTaskbar)) File.Delete(edgeTaskbar);
                }
                catch { }

                // Always reload Explorer shell cleanly so Dark Mode, compact Search icon, and taskbar changes apply immediately
                try
                {
                    ProcessHelper.Run("taskkill.exe", "/F /IM explorer.exe", 10000);
                    System.Threading.Thread.Sleep(600);
                    if (Process.GetProcessesByName("explorer").Length == 0)
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                            UseShellExecute = true
                        });
                    }
                    WriteStatus("OK", "Reloaded Explorer shell.");
                    log.Write("OK", "Reloaded Explorer shell.");
                }
                catch (Exception ex)
                {
                    WriteStatus("WARN", "Explorer reload warning: " + ex.Message);
                    log.Write("WARN", "Explorer reload warning: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                WriteStatus("WARN", "Theme verification warning: " + ex.Message);
                log.Write("WARN", "Theme verification warning: " + ex.Message);
            }
        }

        private static bool TestInternet()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string[] probes =
            {
                "http://www.msftconnecttest.com/connecttest.txt",
                "https://www.microsoft.com",
                "https://github.com"
            };

            foreach (string url in probes)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "GET" : "HEAD";
                    req.UserAgent = "base11-appinstaller/0.9.0";
                    req.Timeout = 5000;
                    req.ReadWriteTimeout = 5000;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code >= 200 && code < 400) return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        private static bool EnsureOnlineWithPrompt(FileLogger log)
        {
            while (true)
            {
                if (TestInternet())
                {
                    WriteStatus("OK", "Internet connection verified.");
                    log.Write("OK", "Internet connection verified.");
                    return true;
                }

                WriteStatus("WARN", "No internet connection detected. Online winget installs require network access.");
                Console.Write("   Press [R] Retry, [C] Continue offline, or [Q] Quit: ");
                ConsoleKeyInfo key = Console.ReadKey(true);
                Console.WriteLine(key.KeyChar);

                if (key.Key == ConsoleKey.R) continue;
                if (key.Key == ConsoleKey.C) return false;
                if (key.Key == ConsoleKey.Q || key.Key == ConsoleKey.Escape)
                {
                    Environment.Exit(0);
                }
            }
        }

        private static string FindWingetExecutable()
        {
            string localWinApps = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WindowsApps\winget.exe");
            if (File.Exists(localWinApps)) return localWinApps;

            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string winAppsDir = Path.Combine(pf, "WindowsApps");
            try
            {
                if (Directory.Exists(winAppsDir))
                {
                    string match = Directory.GetDirectories(winAppsDir, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe")
                        .OrderByDescending(d => d)
                        .Select(d => Path.Combine(d, "winget.exe"))
                        .FirstOrDefault(File.Exists);
                    if (!string.IsNullOrEmpty(match)) return match;
                }
            }
            catch { }

            ProcessResult whereRes = ProcessHelper.Run("where.exe", "winget.exe", 5000);
            if (whereRes.ExitCode == 0 && !string.IsNullOrWhiteSpace(whereRes.StdOut))
            {
                string first = whereRes.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrEmpty(first) && File.Exists(first.Trim())) return first.Trim();
            }

            return null;
        }

        private static string EnsureWingetReady(FileLogger log)
        {
            string exe = FindWingetExecutable();
            if (!string.IsNullOrEmpty(exe))
            {
                ProcessResult ver = ProcessHelper.Run(exe, "--version", 15000);
                if (ver.ExitCode == 0 && !string.IsNullOrWhiteSpace(ver.StdOut))
                {
                    WriteStatus("OK", "winget ready: " + ver.StdOut.Trim());
                    log.Write("OK", "winget verified: " + ver.StdOut.Trim());
                    ProcessHelper.Run(exe, "source update --name winget --disable-interactivity", 60000);
                    return exe;
                }
            }

            WriteStatus("WARN", "winget missing or not registered. Bootstrapping VCLibs + App Installer...");
            log.Write("WARN", "Bootstrapping winget from official Microsoft endpoints.");

            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                string tempDir = Path.Combine(Path.GetTempPath(), "base11_winget");
                Directory.CreateDirectory(tempDir);

                string vcLibsPath = Path.Combine(tempDir, "Microsoft.VCLibs.x64.14.00.Desktop.appx");
                string wingetBundlePath = Path.Combine(tempDir, "Microsoft.DesktopAppInstaller.msixbundle");

                using (var wc = new WebClient())
                {
                    wc.DownloadFile("https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx", vcLibsPath);
                    wc.DownloadFile("https://aka.ms/getwinget", wingetBundlePath);
                }

                string psCmd = string.Format(
                    "Add-AppxPackage -Path '{0}' -ErrorAction SilentlyContinue; Add-AppxPackage -Path '{1}' -ErrorAction Stop",
                    vcLibsPath.Replace("'", "''"),
                    wingetBundlePath.Replace("'", "''"));

                ProcessResult addRes = ProcessHelper.Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psCmd + "\"", 180000);
                if (addRes.ExitCode != 0)
                {
                    WriteStatus("FAILED", "App Installer registration failed (exit " + addRes.ExitCode + ").");
                    log.Write("FAILED", "winget bootstrap failed: " + addRes.StdErr);
                    return null;
                }

                exe = FindWingetExecutable();
                if (!string.IsNullOrEmpty(exe))
                {
                    ProcessResult ver = ProcessHelper.Run(exe, "--version", 15000);
                    if (ver.ExitCode == 0)
                    {
                        WriteStatus("OK", "winget bootstrapped: " + ver.StdOut.Trim());
                        log.Write("OK", "winget bootstrapped: " + ver.StdOut.Trim());
                        ProcessHelper.Run(exe, "source update --name winget --disable-interactivity", 60000);
                        return exe;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteStatus("FAILED", "winget bootstrap error: " + ex.Message);
                log.Write("FAILED", "winget bootstrap error: " + ex.Message);
            }

            return null;
        }
    }
}
