using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Base11.Common;

namespace Base11.Builder
{
    public static class TuiApp
    {
        private const int MenuNavBack = -2;
        private const int MenuNavQuit = -1;

        private sealed class PackageItem
        {
            public string Kind { get; set; } // "offline", "online", "plugin"
            public string DisplayName { get; set; }
            public OfflineInstallerEntry OfflineEntry { get; set; }
            public string WingetId { get; set; }
            public PluginEntry PluginEntry { get; set; }
        }

        public static int Run(string repoRoot)
        {
            ConsoleUi.Init("BASE11 // Windows 11 Offline ISO Builder");
            bool altScreen = ConsoleUi.AnsiEnabled;
            try
            {
                if (altScreen) Console.Write("\x1b[?1049h\x1b[2J\x1b[H");
                Console.CursorVisible = false;
            }
            catch { }

            try
            {
                var ctx = new BuildContext(repoRoot);
                bool isAdmin = EnvironmentService.IsAdministrator();
                bool hasAdk = !string.IsNullOrEmpty(EnvironmentService.FindOscdimg());

                if (!hasAdk)
                {
                    int adkAns = PromptYesNo(0, "Windows ADK (oscdimg.exe) Not Found",
                        new[] { "oscdimg.exe is required to build bootable ISOs.", "Install Windows ADK Deployment Tools via winget now?" },
                        isAdmin, false, "Y / Enter Install", "N / Esc Skip");
                    if (adkAns == 1)
                    {
                        if (altScreen) { try { Console.Write("\x1b[?1049l"); altScreen = false; } catch { } }
                        Console.Clear();
                        EnvironmentService.InstallWindowsAdkDeploymentTools();
                        hasAdk = !string.IsNullOrEmpty(EnvironmentService.FindOscdimg());
                        altScreen = ConsoleUi.AnsiEnabled;
                        if (altScreen) { try { Console.Write("\x1b[?1049h\x1b[2J\x1b[H"); } catch { } }
                    }
                }

                List<EditionEntry> editions = ProfileService.LoadEditions(repoRoot);
                List<string> profiles = ProfileService.ListAvailableProfiles(repoRoot);
                string[] profLabels = profiles.Select(p => File.Exists(p) ? "custom/" + Path.GetFileNameWithoutExtension(p) : p).ToArray();
                string[] profDescs = profiles.Select(p =>
                {
                    try { return ProfileService.ResolveProfile(repoRoot, p).Description; }
                    catch { return "Profile configuration"; }
                }).ToArray();

                int edIdx = 0;
                int profIdx = Math.Max(0, profiles.FindIndex(p => p.Equals("base", StringComparison.OrdinalIgnoreCase)));
                int modeIdx = 0;
                MergedProfile merged = null;
                List<PackageItem> allPkgItems = null;
                bool[] packageChecks = null;
                string lastProfileKey = null;

                int step = 1;
                while (step >= 1 && step <= 6)
                {
                    if (step == 1)
                    {
                        int isoChoice = SelectMenu(1, "Select Source Windows 11 ISO",
                            new[] { "Open Windows File Picker", "Enter Path Manually", "Exit" },
                            new[] { "Browse for a .iso file using standard dialog", "Type or paste full path to Windows 11 ISO", "Quit base11 builder" },
                            isAdmin, hasAdk, 0);
                        if (isoChoice == MenuNavQuit || isoChoice == MenuNavBack || isoChoice == 2) return 0;

                        string chosen = null;
                        if (isoChoice == 0)
                        {
                            chosen = PickIsoDialog(ctx.IsoPath);
                            while (Console.KeyAvailable) Console.ReadKey(true);
                        }
                        else
                        {
                            if (altScreen) { try { Console.Write("\x1b[?1049l"); } catch { } }
                            chosen = PromptInput("Enter full path to Windows 11 ISO (empty to go back):", ctx.IsoPath);
                            if (altScreen) { try { Console.Write("\x1b[?1049h\x1b[2J\x1b[H"); } catch { } }
                        }

                        if (!string.IsNullOrWhiteSpace(chosen))
                        {
                            ctx.IsoPath = chosen;
                            step = 2;
                        }
                    }
                    else if (step == 2)
                    {
                        int res = SelectMenu(2, "Select Windows 11 Edition",
                            editions.Select(e => e.Name).ToArray(),
                            editions.Select(e => e.EditionId + " | " + (e.Description ?? "")).ToArray(),
                            isAdmin, hasAdk, edIdx);
                        if (res == MenuNavBack) { step = 1; continue; }
                        if (res == MenuNavQuit) return 0;
                        edIdx = res;
                        ctx.Edition = editions[edIdx].Name;
                        step = 3;
                    }
                    else if (step == 3)
                    {
                        int res = SelectMenu(3, "Select Optimization Profile", profLabels, profDescs, isAdmin, hasAdk, profIdx);
                        if (res == MenuNavBack) { step = 2; continue; }
                        if (res == MenuNavQuit) return 0;
                        profIdx = res;
                        string key = profiles[profIdx];
                        if (File.Exists(key))
                        {
                            ctx.ProfilePath = key;
                            ctx.Profile = Path.GetFileNameWithoutExtension(key);
                        }
                        else
                        {
                            ctx.ProfilePath = null;
                            ctx.Profile = key;
                        }
                        if (!string.Equals(lastProfileKey, key, StringComparison.OrdinalIgnoreCase))
                        {
                            merged = ProfileService.ResolveProfile(repoRoot, key);
                            allPkgItems = BuildPackageItems(merged);
                            packageChecks = Enumerable.Repeat(true, allPkgItems.Count).ToArray();
                            lastProfileKey = key;
                        }
                        step = 4;
                    }
                    else if (step == 4)
                    {
                        if (merged == null || allPkgItems == null)
                        {
                            string key = profiles[profIdx];
                            merged = ProfileService.ResolveProfile(repoRoot, key);
                            allPkgItems = BuildPackageItems(merged);
                            packageChecks = Enumerable.Repeat(true, allPkgItems.Count).ToArray();
                            lastProfileKey = key;
                        }
                        int pkgRes = SelectPackages(allPkgItems, ref packageChecks, isAdmin, hasAdk);
                        if (pkgRes == MenuNavBack) { step = 3; continue; }
                        if (pkgRes == MenuNavQuit) return 0;

                        ctx.CustomOfflineInstallers = new List<OfflineInstallerEntry>();
                        ctx.CustomWingetPackages = new List<string>();
                        ctx.CustomPlugins = new List<PluginEntry>();
                        for (int i = 0; i < allPkgItems.Count; i++)
                        {
                            if (!packageChecks[i]) continue;
                            if (allPkgItems[i].Kind == "offline") ctx.CustomOfflineInstallers.Add(allPkgItems[i].OfflineEntry);
                            else if (allPkgItems[i].Kind == "plugin") ctx.CustomPlugins.Add(allPkgItems[i].PluginEntry);
                            else ctx.CustomWingetPackages.Add(allPkgItems[i].WingetId);
                        }
                        step = 5;
                    }
                    else if (step == 5)
                    {
                        bool hasOfflineChecked = ctx.CustomOfflineInstallers != null && ctx.CustomOfflineInstallers.Count > 0;
                        int res = SelectMenu(5, "Select Build Options",
                            new[]
                            {
                                "Standard WIM (LZX + Auto User)",
                                "Standard WIM (LZX + Manual OOBE)",
                                "Compact ESD (Max + Auto User)",
                                "DryRun Preview (No Changes)"
                            },
                            new[]
                            {
                                "Trimmed & LZX-compressed WIM, Zero-OOBE local Admin",
                                "Trimmed & LZX-compressed WIM, create user in OOBE",
                                "Smallest ISO via recovery ESD (+5-10 min), Zero-OOBE",
                                "Validate environment and show build plan only"
                            },
                            isAdmin, hasAdk, modeIdx);
                        if (res == MenuNavBack) { step = 4; continue; }
                        if (res == MenuNavQuit) return 0;
                        modeIdx = res;

                        ctx.DryRun = (modeIdx == 3);
                        ctx.UseEsd = (modeIdx == 2);
                        ctx.BundleOfflineApps = (modeIdx != 3) && hasOfflineChecked;

                        if (modeIdx == 0 || modeIdx == 2)
                        {
                            if (altScreen) { try { Console.Write("\x1b[?1049l"); } catch { } }
                            string userInput = PromptCustomUsername(string.IsNullOrWhiteSpace(ctx.DefaultUsername) ? "Admin" : ctx.DefaultUsername);
                            if (altScreen) { try { Console.Write("\x1b[?1049h\x1b[2J\x1b[H"); } catch { } }
                            if (userInput == null) continue;
                            ctx.DefaultUsername = userInput;
                        }
                        else
                        {
                            ctx.DefaultUsername = "";
                        }

                        ctx.OutputPath = null;
                        ctx.InitializeDerivedPaths();
                        step = 6;
                    }
                    else if (step == 6)
                    {
                        int offCnt = ctx.CustomOfflineInstallers != null ? ctx.CustomOfflineInstallers.Count : 0;
                        int onCnt = ctx.CustomWingetPackages != null ? ctx.CustomWingetPackages.Count : 0;
                        int plCnt = ctx.CustomPlugins != null ? ctx.CustomPlugins.Count : 0;
                        string[] summary =
                        {
                            "Source ISO   : " + Path.GetFileName(ctx.IsoPath),
                            "Edition      : " + ctx.Edition,
                            "Profile      : " + merged.Name + " (" + string.Join(" -> ", merged.Chain) + ")",
                            "Mode         : " + (ctx.DryRun ? "DryRun" : ("Build / " + (ctx.UseEsd ? "ESD" : "WIM"))),
                            "Auto Admin   : " + (string.IsNullOrWhiteSpace(ctx.DefaultUsername) ? "Off (Manual OOBE)" : ctx.DefaultUsername + " (blank password)"),
                            string.Format("Items        : {0} offline, {1} online, {2} plugin(s)", offCnt, onCnt, plCnt),
                            "Output ISO   : " + Path.GetFileName(ctx.OutputPath)
                        };

                        int confirm = PromptYesNo(6, "Confirm Build Configuration", summary, isAdmin, hasAdk,
                            "Y / Enter Start Build", "← / Backspace Back   •   Esc / N Quit");
                        if (confirm == MenuNavBack) { step = 5; continue; }
                        if (confirm == 0) return 0;
                        break;
                    }
                }

                if (!ctx.DryRun && !isAdmin)
                {
                    if (altScreen) { try { Console.Write("\x1b[?1049l"); altScreen = false; } catch { } }
                    return RelaunchElevated(ctx);
                }

                if (altScreen) { try { Console.Write("\x1b[?1049l"); altScreen = false; } catch { } }
                Console.Clear();
                Console.CursorVisible = true;
                ctx.PauseOnExit = true;
                return Program.ExecuteBuildPipeline(ctx);
            }
            finally
            {
                if (altScreen) { try { Console.Write("\x1b[?1049l"); } catch { } }
                try { Console.CursorVisible = true; } catch { }
            }
        }

        private static List<PackageItem> BuildPackageItems(MergedProfile merged)
        {
            var items = new List<PackageItem>();
            if (merged.OfflineInstallers != null)
            {
                foreach (OfflineInstallerEntry off in merged.OfflineInstallers)
                {
                    if (off == null || string.IsNullOrWhiteSpace(off.Filename)) continue;
                    items.Add(new PackageItem
                    {
                        Kind = "offline",
                        DisplayName = !string.IsNullOrWhiteSpace(off.Name) ? off.Name : off.Filename,
                        OfflineEntry = off
                    });
                }
            }
            if (merged.Plugins != null)
            {
                foreach (PluginEntry pl in merged.Plugins)
                {
                    if (pl == null || (pl.Enabled.HasValue && !pl.Enabled.Value) || string.IsNullOrWhiteSpace(pl.Id)) continue;
                    items.Add(new PackageItem
                    {
                        Kind = "plugin",
                        DisplayName = !string.IsNullOrWhiteSpace(pl.Name) ? pl.Name : pl.Id,
                        PluginEntry = pl
                    });
                }
            }
            if (merged.WingetPackages != null)
            {
                foreach (string id in merged.WingetPackages)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    items.Add(new PackageItem
                    {
                        Kind = "online",
                        DisplayName = id,
                        WingetId = id
                    });
                }
            }
            return items;
        }

        private static string PromptCustomUsername(string defaultName)
        {
            string[] reserved = { "Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount" };
            char[] invalidChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '[', ']', ';', '=', ',', '+', '@' };

            while (true)
            {
                Console.Clear();
                Console.CursorVisible = true;
                Console.WriteLine();
                Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Cyan, "Zero-OOBE Local Admin Account (blank password)"));
                Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Gray, string.Format("Press Enter to use '{0}', or type a custom username (max 20 chars):", defaultName)));
                Console.Write("  > ");
                string input = Console.ReadLine();
                Console.CursorVisible = false;

                if (input == null) return null;
                string name = input.Trim();
                if (string.IsNullOrEmpty(name)) return defaultName;

                if (name.Length > 20 || name.IndexOfAny(invalidChars) >= 0 || reserved.Any(r => r.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Red, "Invalid or reserved Windows username. Press Enter to try again..."));
                    Console.ReadLine();
                    continue;
                }
                return name;
            }
        }

        private static int GetCardWidth()
        {
            int w = 80;
            try { w = Console.WindowWidth; } catch { }
            return Math.Max(28, Math.Min(116, w - 5));
        }

        private static string Truncate(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return string.Empty;
            if (text.Length <= maxLen) return text;
            return maxLen <= 3 ? text.Substring(0, maxLen) : text.Substring(0, maxLen - 3) + "...";
        }

        private static int RelaunchElevated(BuildContext ctx)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            var args = new StringBuilder();
            args.AppendFormat("--iso \"{0}\" --edition \"{1}\" --pause ", ctx.IsoPath, ctx.Edition);
            if (!string.IsNullOrWhiteSpace(ctx.ProfilePath)) args.AppendFormat("--profile-path \"{0}\" ", ctx.ProfilePath);
            else args.AppendFormat("--profile \"{0}\" ", ctx.Profile);
            if (!string.IsNullOrWhiteSpace(ctx.DefaultUsername)) args.AppendFormat("--username \"{0}\" ", ctx.DefaultUsername);
            if (!string.IsNullOrWhiteSpace(ctx.ComputerName)) args.AppendFormat("--computer-name \"{0}\" ", ctx.ComputerName);
            if (!string.IsNullOrWhiteSpace(ctx.TimeZone)) args.AppendFormat("--timezone \"{0}\" ", ctx.TimeZone);
            if (ctx.BundleOfflineApps) args.Append("--offline ");
            if (ctx.UseEsd) args.Append("--esd ");

            if (ctx.CustomOfflineInstallers != null || ctx.CustomWingetPackages != null || ctx.CustomPlugins != null)
            {
                string selPath = Path.Combine(ctx.WorkDir, "tui_selection.json");
                JsonHelper.Save(selPath, new PackagesManifest
                {
                    OfflineInstallers = ctx.CustomOfflineInstallers ?? new List<OfflineInstallerEntry>(),
                    WingetPackages = ctx.CustomWingetPackages ?? new List<string>(),
                    Plugins = ctx.CustomPlugins ?? new List<PluginEntry>()
                });
                args.AppendFormat("--packages-file \"{0}\" ", selPath);
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args.ToString(),
                Verb = "runas",
                UseShellExecute = true
            };
            try
            {
                Process.Start(psi);
                return 0;
            }
            catch
            {
                Console.WriteLine("  UAC elevation was cancelled.");
                return 1;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OPENFILENAMEW
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public string lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public string lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        private static readonly object DialogSync = new object();
        private static Thread _staDialogThread;
        private static AutoResetEvent _dialogRequestEvent;
        private static AutoResetEvent _dialogDoneEvent;
        private static string _dialogInitialDir;
        private static string _dialogResult;

        private static void EnsureStaDialogWorker()
        {
            if (_staDialogThread != null && _staDialogThread.IsAlive) return;
            _dialogRequestEvent = new AutoResetEvent(false);
            _dialogDoneEvent = new AutoResetEvent(false);
            _staDialogThread = new Thread(() =>
            {
                while (_dialogRequestEvent.WaitOne())
                {
                    _dialogResult = ShowNativeOpenIsoDialog(_dialogInitialDir);
                    _dialogDoneEvent.Set();
                }
            });
            _staDialogThread.IsBackground = true;
            _staDialogThread.SetApartmentState(ApartmentState.STA);
            _staDialogThread.Start();
        }

        private static string ShowNativeOpenIsoDialog(string initialDir)
        {
            const int MaxPathChars = 4096;
            const int OFN_HIDEREADONLY = 0x00000004;
            const int OFN_NOCHANGEDIR = 0x00000008;
            const int OFN_PATHMUSTEXIST = 0x00000800;
            const int OFN_FILEMUSTEXIST = 0x00001000;
            const int OFN_EXPLORER = 0x00080000;

            IntPtr owner = GetForegroundWindow();
            if (owner == IntPtr.Zero) owner = GetConsoleWindow();

            IntPtr fileBuf = Marshal.AllocHGlobal(MaxPathChars * 2);
            try
            {
                Marshal.WriteInt16(fileBuf, 0);
                var ofn = new OPENFILENAMEW();
                ofn.lStructSize = Marshal.SizeOf(typeof(OPENFILENAMEW));
                ofn.hwndOwner = owner;
                ofn.lpstrFilter = "ISO Images (*.iso)\0*.iso\0All Files (*.*)\0*.*\0\0";
                ofn.nFilterIndex = 1;
                ofn.lpstrFile = fileBuf;
                ofn.nMaxFile = MaxPathChars;
                ofn.lpstrInitialDir = initialDir;
                ofn.lpstrTitle = "Select Windows 11 ISO";
                ofn.Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_HIDEREADONLY;

                if (GetOpenFileNameW(ref ofn))
                {
                    return Marshal.PtrToStringUni(fileBuf);
                }
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(fileBuf);
            }
        }

        private static string PickIsoDialog(string currentIsoPath)
        {
            string initDir = null;
            if (!string.IsNullOrWhiteSpace(currentIsoPath))
            {
                string d = Path.GetDirectoryName(currentIsoPath);
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) initDir = d;
            }
            if (string.IsNullOrEmpty(initDir))
            {
                string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(dl)) initDir = dl;
            }

            lock (DialogSync)
            {
                EnsureStaDialogWorker();
                _dialogInitialDir = initDir;
                _dialogResult = null;
                _dialogRequestEvent.Set();
                _dialogDoneEvent.WaitOne();
                return _dialogResult;
            }
        }

        private static string PromptInput(string prompt, string currentValue)
        {
            Console.Clear();
            Console.CursorVisible = true;
            Console.WriteLine();
            Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Cyan, prompt));
            if (!string.IsNullOrWhiteSpace(currentValue))
            {
                Console.WriteLine("  " + ConsoleUi.Style(ConsoleUi.Gray, "Current: " + currentValue));
            }
            Console.Write("  > ");
            string line = Console.ReadLine();
            Console.CursorVisible = false;
            return line == null ? "" : line.Trim().Trim('"');
        }

        private static int RenderChrome(StringBuilder sb, int step, bool isAdmin, bool hasAdk, int cardWidth)
        {
            sb.Append("\x1b[H");
            int logoWidth = ConsoleUi.LogoLines[0].Length;
            int winH = 24;
            try { winH = Console.WindowHeight; } catch { }
            // Full logo needs: 3 (header box) + 8 (logo) + 1 (badges) + 2 (breadcrumb+blank) + 3 (card top/bot/footer) + 3 (min menu rows) = 20 rows
            bool showFullLogo = cardWidth >= logoWidth && winH >= 20;
            bool compactChrome = winH < 22;
            int rowsUsed = 0;

            sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "╔" + new string('═', cardWidth) + "╗")).Append("\x1b[K\n");
            rowsUsed++;
            if (showFullLogo)
            {
                for (int i = 0; i < ConsoleUi.LogoLines.Length; i++)
                {
                    string l = ConsoleUi.LogoLines[i];
                    int leftPad = Math.Max(0, (cardWidth - l.Length) / 2);
                    int rightPad = Math.Max(0, cardWidth - leftPad - l.Length);
                    sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "║"))
                      .Append(new string(' ', leftPad))
                      .Append(ConsoleUi.Style(ConsoleUi.LogoGradient[i], l))
                      .Append(new string(' ', rightPad))
                      .Append(ConsoleUi.Style(ConsoleUi.Cyan, "║")).Append("\x1b[K\n");
                    rowsUsed++;
                }
            }
            string rightVer = "v" + BuildContext.Version + "  ";
            string leftTitle = Truncate("  BASE11 // Windows 11 Native C# Builder", Math.Max(6, cardWidth - rightVer.Length - 1));
            int pad = Math.Max(1, cardWidth - leftTitle.Length - rightVer.Length);
            sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "║"))
              .Append(ConsoleUi.Style(ConsoleUi.White, leftTitle))
              .Append(new string(' ', pad))
              .Append(ConsoleUi.Style(ConsoleUi.Gray, rightVer))
              .Append(ConsoleUi.Style(ConsoleUi.Cyan, "║")).Append("\x1b[K\n");
            rowsUsed++;
            sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "╚" + new string('═', cardWidth) + "╝")).Append("\x1b[K\n");
            rowsUsed++;

            string badgeAdmin = isAdmin ? ConsoleUi.Style(ConsoleUi.Green, "● ADMIN") : ConsoleUi.Style(ConsoleUi.Yellow, "● STANDARD");
            string badgeAdk = hasAdk ? ConsoleUi.Style(ConsoleUi.Green, "● ADK READY") : ConsoleUi.Style(ConsoleUi.Red, "● NO ADK");
            sb.Append("   ").Append(badgeAdmin).Append("   ").Append(badgeAdk).Append("\x1b[K\n");
            rowsUsed++;

            string[] steps = cardWidth >= 62
                ? new[] { "ISO", "Edition", "Profile", "Packages", "Options", "Confirm" }
                : new[] { "ISO", "Ed", "Prof", "Pkg", "Opt", "Ok" };
            sb.Append("   ");
            for (int i = 0; i < steps.Length; i++)
            {
                int num = i + 1;
                if (i > 0) sb.Append(ConsoleUi.Style(ConsoleUi.Gray, " › "));
                if (num < step) sb.Append(ConsoleUi.Style(ConsoleUi.Green, "✓" + (cardWidth >= 62 ? " " + steps[i] : "")));
                else if (num == step) sb.Append(ConsoleUi.Style(ConsoleUi.Cyan + ConsoleUi.Bold, num + "." + steps[i]));
                else sb.Append(ConsoleUi.Style(ConsoleUi.Gray, cardWidth >= 62 ? num + "." + steps[i] : num.ToString()));
            }
            sb.Append(compactChrome ? "\x1b[K\n" : "\x1b[K\n\x1b[K\n");
            rowsUsed += compactChrome ? 1 : 2;
            return rowsUsed;
        }

        private static string BuildCardHeader(string title, string rightTag, int cardWidth)
        {
            string headRight = string.IsNullOrEmpty(rightTag) ? "─" : " " + rightTag + " ─";
            int maxLeft = Math.Max(4, cardWidth - headRight.Length - 4);
            string headLeft = "─ " + Truncate(title, maxLeft) + " ";
            int dash = Math.Max(1, cardWidth - headLeft.Length - headRight.Length);
            return "╭" + headLeft + new string('─', dash) + headRight + "╮";
        }

        private static void WriteFrame(StringBuilder sb)
        {
            if (ConsoleUi.AnsiEnabled)
            {
                Console.Write("\x1b[?2026h" + sb.ToString() + "\x1b[?2026l");
            }
            else
            {
                Console.Write(sb.ToString());
            }
        }

        private static ConsoleKeyInfo WaitKeyOrResize(ref int lastW, ref int lastH)
        {
            while (true)
            {
                if (Console.WindowWidth != lastW || Console.WindowHeight != lastH)
                {
                    Thread.Sleep(60);
                    lastW = Console.WindowWidth;
                    lastH = Console.WindowHeight;
                    return new ConsoleKeyInfo('\0', ConsoleKey.NoName, false, false, false);
                }
                if (Console.KeyAvailable)
                {
                    return Console.ReadKey(true);
                }
                Thread.Sleep(16);
            }
        }

        private static int SelectMenu(int step, string title, string[] labels, string[] descs, bool isAdmin, bool hasAdk, int initialSelected)
        {
            int selected = Math.Max(0, Math.Min(labels.Length - 1, initialSelected));
            int scrollOffset = 0;
            int lastW = Console.WindowWidth;
            int lastH = Console.WindowHeight;
            bool needChrome = true;
            int chromeRows = 0;

            while (true)
            {
                int cardW = GetCardWidth();
                var sb = new StringBuilder();
                if (needChrome)
                {
                    chromeRows = RenderChrome(sb, step, isAdmin, hasAdk, cardW);
                    needChrome = false;
                }
                else
                {
                    sb.AppendFormat("\x1b[{0};1H", chromeRows + 1);
                }

                int winH = 24;
                try { winH = Console.WindowHeight; } catch { }
                int maxBodyRows = Math.Max(1, winH - chromeRows - 3);
                int visibleCount = Math.Min(labels.Length, maxBodyRows);
                if (selected < scrollOffset) scrollOffset = selected;
                if (selected >= scrollOffset + visibleCount) scrollOffset = selected - visibleCount + 1;
                scrollOffset = Math.Max(0, Math.Min(labels.Length - visibleCount, scrollOffset));

                string scrollHint = labels.Length > visibleCount
                    ? string.Format(" [{0}-{1}/{2}]", scrollOffset + 1, scrollOffset + visibleCount, labels.Length)
                    : "";
                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, BuildCardHeader(title + scrollHint, string.Format("Step {0}/6", step), cardW))).Append("\x1b[K\n");

                bool showDesc = cardW >= 58;
                int col1 = showDesc ? Math.Min(36, cardW / 2 - 4) : Math.Max(10, cardW - 5);

                for (int i = scrollOffset; i < scrollOffset + visibleCount; i++)
                {
                    bool isSel = (i == selected);
                    string lbl = Truncate(labels[i] ?? "", col1);
                    string dsc = (showDesc && descs != null && i < descs.Length)
                        ? Truncate(descs[i] ?? "", Math.Max(0, cardW - col1 - 6))
                        : "";

                    string rowContent = showDesc
                        ? string.Format(" {0} {1}  {2}", isSel ? "▌" : " ", lbl.PadRight(col1), dsc)
                        : string.Format(" {0} {1}", isSel ? "▌" : " ", lbl);
                    int rem = Math.Max(0, cardW - rowContent.Length);
                    if (isSel)
                    {
                        sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "│"))
                          .Append(ConsoleUi.Style(ConsoleUi.AccentBg + ConsoleUi.White + ConsoleUi.Bold, rowContent + new string(' ', rem)))
                          .Append(ConsoleUi.Style(ConsoleUi.Cyan, "│")).Append("\x1b[K\n");
                    }
                    else
                    {
                        sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "│"))
                          .Append(ConsoleUi.Style(ConsoleUi.White, "   " + (showDesc ? lbl.PadRight(col1) : lbl)))
                          .Append(showDesc ? "  " + ConsoleUi.Style(ConsoleUi.Gray, dsc) : "")
                          .Append(new string(' ', rem))
                          .Append(ConsoleUi.Style(ConsoleUi.Cyan, "│")).Append("\x1b[K\n");
                    }
                }

                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "╰" + new string('─', cardW) + "╯")).Append("\x1b[K\n");
                string footer = step > 1
                    ? "↑/↓ Move • Enter Next • ← Back • Esc Quit"
                    : "↑/↓ Move • Enter Next • Esc Quit";
                sb.Append("   ").Append(ConsoleUi.Style(ConsoleUi.Gray, Truncate(footer, cardW))).Append("\x1b[K\x1b[J");
                WriteFrame(sb);

                ConsoleKeyInfo key = WaitKeyOrResize(ref lastW, ref lastH);
                if (key.Key == ConsoleKey.NoName) { needChrome = true; continue; }
                if (key.Key == ConsoleKey.UpArrow) selected = (selected - 1 + labels.Length) % labels.Length;
                else if (key.Key == ConsoleKey.DownArrow) selected = (selected + 1) % labels.Length;
                else if (key.Key == ConsoleKey.Enter) return selected;
                else if (key.Key == ConsoleKey.LeftArrow || key.Key == ConsoleKey.Backspace)
                {
                    if (step > 1) return MenuNavBack;
                }
                else if (key.Key == ConsoleKey.Escape) return MenuNavQuit;
            }
        }

        private static int SelectPackages(List<PackageItem> items, ref bool[] checkedArr, bool isAdmin, bool hasAdk)
        {
            if (items == null || items.Count == 0)
            {
                int ans = PromptYesNo(4, "Packages", new[] { "No packages configured for this profile." }, isAdmin, hasAdk,
                    "Enter / Y Next", "← Back • Esc Quit");
                if (ans == MenuNavBack) return MenuNavBack;
                return ans == 1 ? 0 : MenuNavQuit;
            }

            int cursor = 0;
            int scrollOffset = 0;
            int lastW = Console.WindowWidth;
            int lastH = Console.WindowHeight;
            bool needChrome = true;
            int chromeRows = 0;

            while (true)
            {
                int cardW = GetCardWidth();
                var sb = new StringBuilder();
                if (needChrome)
                {
                    chromeRows = RenderChrome(sb, 4, isAdmin, hasAdk, cardW);
                    needChrome = false;
                }
                else
                {
                    sb.AppendFormat("\x1b[{0};1H", chromeRows + 1);
                }

                int winH = 24;
                try { winH = Console.WindowHeight; } catch { }
                int maxBodyRows = Math.Max(1, winH - chromeRows - 3);
                int visibleCount = Math.Min(items.Count, maxBodyRows);
                if (cursor < scrollOffset) scrollOffset = cursor;
                if (cursor >= scrollOffset + visibleCount) scrollOffset = cursor - visibleCount + 1;
                scrollOffset = Math.Max(0, Math.Min(items.Count - visibleCount, scrollOffset));

                int checkedCount = checkedArr.Count(x => x);
                string scrollHint = items.Count > visibleCount
                    ? string.Format(" [{0}-{1}/{2}]", scrollOffset + 1, scrollOffset + visibleCount, items.Count)
                    : "";
                string countTag = string.Format(" ({0}/{1})", checkedCount, items.Count);
                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, BuildCardHeader("Packages" + countTag + scrollHint, "Step 4/6", cardW))).Append("\x1b[K\n");

                bool showTag = cardW >= 48;
                for (int i = scrollOffset; i < scrollOffset + visibleCount; i++)
                {
                    bool isSel = (i == cursor);
                    bool isChecked = checkedArr[i];
                    PackageItem it = items[i];
                    string mark = isChecked ? "[x]" : "[ ]";
                    string markColor = isChecked ? ConsoleUi.Green : ConsoleUi.Red;
                    string tag = showTag ? (it.Kind == "offline" ? " [OFFLINE]" : (it.Kind == "plugin" ? " [PLUGIN]" : " [ONLINE]")) : "";
                    string tagColor = it.Kind == "offline" ? ConsoleUi.Cyan : (it.Kind == "plugin" ? ConsoleUi.Yellow : ConsoleUi.Gray);

                    int maxName = Math.Max(6, cardW - 8 - tag.Length);
                    string pkgText = Truncate(it.DisplayName, maxName);
                    int plainLen = 3 + 3 + 1 + pkgText.Length + tag.Length;
                    int rem = Math.Max(0, cardW - plainLen);

                    sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "│"));
                    if (isSel)
                    {
                        sb.Append(ConsoleUi.Style(ConsoleUi.AccentBg + ConsoleUi.White + ConsoleUi.Bold, " ▌ "))
                          .Append(ConsoleUi.Style(ConsoleUi.AccentBg + markColor + ConsoleUi.Bold, mark))
                          .Append(ConsoleUi.Style(ConsoleUi.AccentBg + (isChecked ? ConsoleUi.White : ConsoleUi.Gray) + ConsoleUi.Bold, " " + pkgText))
                          .Append(showTag ? ConsoleUi.Style(ConsoleUi.AccentBg + tagColor, tag) : "")
                          .Append(ConsoleUi.Style(ConsoleUi.AccentBg, new string(' ', rem)));
                    }
                    else
                    {
                        sb.Append("   ")
                          .Append(ConsoleUi.Style(markColor + ConsoleUi.Bold, mark))
                          .Append(" ")
                          .Append(ConsoleUi.Style(isChecked ? ConsoleUi.White : ConsoleUi.Gray, pkgText))
                          .Append(showTag ? ConsoleUi.Style(tagColor, tag) : "")
                          .Append(new string(' ', rem));
                    }
                    sb.Append(ConsoleUi.Style(ConsoleUi.Cyan, "│")).Append("\x1b[K\n");
                }

                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "╰" + new string('─', cardW) + "╯")).Append("\x1b[K\n");
                string footer = "↑/↓ Move • Space Toggle • A All • Enter Next • ← Back • Esc Quit";
                sb.Append("   ").Append(ConsoleUi.Style(ConsoleUi.Gray, Truncate(footer, cardW))).Append("\x1b[K\x1b[J");
                WriteFrame(sb);

                ConsoleKeyInfo key = WaitKeyOrResize(ref lastW, ref lastH);
                if (key.Key == ConsoleKey.NoName) { needChrome = true; continue; }
                if (key.Key == ConsoleKey.UpArrow) cursor = (cursor - 1 + items.Count) % items.Count;
                else if (key.Key == ConsoleKey.DownArrow) cursor = (cursor + 1) % items.Count;
                else if (key.Key == ConsoleKey.PageUp) cursor = Math.Max(0, cursor - visibleCount);
                else if (key.Key == ConsoleKey.PageDown) cursor = Math.Min(items.Count - 1, cursor + visibleCount);
                else if (key.Key == ConsoleKey.Home) cursor = 0;
                else if (key.Key == ConsoleKey.End) cursor = items.Count - 1;
                else if (key.Key == ConsoleKey.Spacebar) checkedArr[cursor] = !checkedArr[cursor];
                else if (key.Key == ConsoleKey.A)
                {
                    bool setTo = checkedArr.Any(x => !x);
                    for (int i = 0; i < checkedArr.Length; i++) checkedArr[i] = setTo;
                }
                else if (key.Key == ConsoleKey.Enter) return 0;
                else if (key.Key == ConsoleKey.LeftArrow || key.Key == ConsoleKey.Backspace) return MenuNavBack;
                else if (key.Key == ConsoleKey.Escape) return MenuNavQuit;
            }
        }

        private static int PromptYesNo(int step, string title, string[] lines, bool isAdmin, bool hasAdk, string yesLabel, string noLabel)
        {
            int lastW = Console.WindowWidth;
            int lastH = Console.WindowHeight;
            while (true)
            {
                int cardW = GetCardWidth();
                var sb = new StringBuilder();
                RenderChrome(sb, step > 0 ? step : 1, isAdmin, hasAdk, cardW);

                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, BuildCardHeader(title, step > 0 ? string.Format("Step {0}/6", step) : "", cardW))).Append("\x1b[K\n");
                foreach (string raw in lines)
                {
                    string l = "  " + Truncate(raw ?? "", Math.Max(4, cardW - 2));
                    sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "│"))
                      .Append(l.PadRight(cardW))
                      .Append(ConsoleUi.Style(ConsoleUi.Cyan, "│")).Append("\x1b[K\n");
                }
                sb.Append("  ").Append(ConsoleUi.Style(ConsoleUi.Cyan, "╰" + new string('─', cardW) + "╯")).Append("\x1b[K\n");
                string footer = yesLabel + " • " + noLabel;
                sb.Append("   ").Append(ConsoleUi.Style(ConsoleUi.Gray, Truncate(footer, cardW))).Append("\x1b[K\x1b[J");
                WriteFrame(sb);

                ConsoleKeyInfo key = WaitKeyOrResize(ref lastW, ref lastH);
                if (key.Key == ConsoleKey.NoName) { continue; }
                if (key.Key == ConsoleKey.Y || key.Key == ConsoleKey.Enter) return 1;
                if (key.Key == ConsoleKey.N || key.Key == ConsoleKey.Escape) return 0;
                if (key.Key == ConsoleKey.LeftArrow || key.Key == ConsoleKey.Backspace)
                {
                    return step > 1 ? MenuNavBack : 0;
                }
            }
        }
    }
}
