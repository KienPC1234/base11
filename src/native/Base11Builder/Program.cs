using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Base11.Common;

namespace Base11.Builder
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            ConsoleUi.Init("BASE11 // Windows 11 Offline ISO Builder");
            string repoRoot = FindRepoRoot();

            if (args.Length == 0 || (args.Length == 1 && args[0].Equals("--rebuild", StringComparison.OrdinalIgnoreCase)))
            {
                return TuiApp.Run(repoRoot);
            }

            var ctx = new BuildContext(repoRoot);
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--help", StringComparison.OrdinalIgnoreCase) || a.Equals("-h", StringComparison.OrdinalIgnoreCase))
                {
                    PrintUsage();
                    return 0;
                }
                else if (a.Equals("--iso", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.IsoPath = args[++i];
                else if (a.Equals("--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.Profile = args[++i];
                else if (a.Equals("--profile-path", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.ProfilePath = args[++i];
                else if (a.Equals("--edition", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.Edition = args[++i];
                else if (a.Equals("--output", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.OutputPath = args[++i];
                else if (a.Equals("--work-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.WorkDir = args[++i];
                else if (a.Equals("--username", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.DefaultUsername = args[++i];
                else if (a.Equals("--computer-name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.ComputerName = args[++i];
                else if (a.Equals("--timezone", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.TimeZone = args[++i];
                else if (a.Equals("--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ctx.UiLanguage = args[++i];
                else if (a.Equals("--packages-file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    PackagesManifest sel = JsonHelper.Load<PackagesManifest>(args[++i]);
                    if (sel != null)
                    {
                        ctx.CustomOfflineInstallers = sel.OfflineInstallers ?? new List<OfflineInstallerEntry>();
                        ctx.CustomWingetPackages = sel.WingetPackages ?? new List<string>();
                        ctx.CustomPlugins = sel.Plugins ?? new List<PluginEntry>();
                    }
                }
                else if (a.Equals("--offline", StringComparison.OrdinalIgnoreCase)) ctx.BundleOfflineApps = true;
                else if (a.Equals("--esd", StringComparison.OrdinalIgnoreCase)) ctx.UseEsd = true;
                else if (a.Equals("--keep-work", StringComparison.OrdinalIgnoreCase)) ctx.KeepWorkDir = true;
                else if (a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase)) ctx.DryRun = true;
                else if (a.Equals("--no-banner", StringComparison.OrdinalIgnoreCase)) ctx.NoBanner = true;
                else if (a.Equals("--pause", StringComparison.OrdinalIgnoreCase)) ctx.PauseOnExit = true;
            }

            if (string.IsNullOrWhiteSpace(ctx.IsoPath))
            {
                return TuiApp.Run(repoRoot);
            }

            ctx.InitializeDerivedPaths();
            return ExecuteBuildPipeline(ctx);
        }

        public static int ExecuteBuildPipeline(BuildContext ctx)
        {
            string logsDir = Path.Combine(ctx.RepoRoot, "logs");
            Directory.CreateDirectory(logsDir);
            ctx.LogFilePath = Path.Combine(logsDir, "build_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
            ctx.Logger = new FileLogger(ctx.LogFilePath);

            int exitCode = 0;
            try
            {
                if (!ctx.NoBanner)
                {
                    PrintBanner(ctx);
                }

                ConsoleUi.WriteStageHeader(1, 4, "Environment Check");
                bool envReady = EnvironmentService.ValidateEnvironment(ctx);

                string profileTarget = !string.IsNullOrWhiteSpace(ctx.ProfilePath) ? ctx.ProfilePath : ctx.Profile;
                MergedProfile merged = ProfileService.ResolveProfile(ctx.RepoRoot, profileTarget);

                if (ctx.DryRun)
                {
                    ConsoleUi.WriteNote("DryRun mode: skipping ISO mount, offline modifications, and ISO build.");
                    ConsoleUi.DrawBoxCard("DryRun Execution Plan", new[]
                    {
                        "Profile chain     : " + string.Join(" -> ", merged.Chain),
                        "Edition           : " + ctx.Edition,
                        "Auto Admin        : " + (string.IsNullOrWhiteSpace(ctx.DefaultUsername) ? "Off" : ctx.DefaultUsername + " (blank password, WSIM Base64)"),
                        string.Format("Remove Appx       : {0}   |   Disable Services: {1}   |   Registry Tweaks: {2}",
                            merged.RemoveAppx.Count, merged.DisableServices.Count, merged.RegistryTweaks.Count),
                        string.Format("Features          : Enable={0}, Disable={1}   |   Scheduled Tasks Off: {2}",
                            merged.EnableFeatures.Count, merged.DisableFeatures.Count, merged.DisableScheduledTasks.Count),
                        string.Format("Packages          : Offline={0} (bundle={1}) | Winget={2} | Plugins={3}",
                            merged.OfflineInstallers.Count, ctx.BundleOfflineApps, (ctx.CustomWingetPackages ?? merged.WingetPackages).Count,
                            merged.Plugins.Count(p => !p.Enabled.HasValue || p.Enabled.Value)),
                        "Compression       : " + (ctx.UseEsd ? "ESD (recovery)" : "WIM (standard)"),
                        "Environment ready : " + envReady
                    }, ConsoleUi.Cyan);
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "DryRun complete", "no changes made");
                    return 0;
                }

                // Sync offline installers & plugins BEFORE Stage 3 so WindowsTerminal.msixbundle and plugins are ready on fresh clones
                EnvironmentService.SyncOfflineInstallers(ctx, merged);
                EnvironmentService.SyncPlugins(ctx, merged);

                ImageService.ExtractAndMountImage(ctx);
                TweaksService.ApplyAllTweaks(ctx, merged);
                ImageService.CommitAndUnmountImage(ctx);
                IsoService.BuildIso(ctx, merged);

                if (!ctx.KeepWorkDir)
                {
                    ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Cleaning temporary work dirs");
                    if (Directory.Exists(ctx.ExtractDir)) try { Directory.Delete(ctx.ExtractDir, true); } catch { }
                    if (Directory.Exists(ctx.MountDir)) try { Directory.Delete(ctx.MountDir, true); } catch { }
                }

                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Build completed", "success");
            }
            catch (Exception ex)
            {
                exitCode = 1;
                ctx.Log("ERROR", ex.ToString());
                ConsoleUi.DrawBoxCard("Build Failed", new[]
                {
                    "Error : " + ex.Message,
                    "Log   : " + ctx.LogFilePath
                }, ConsoleUi.Red);
            }
            finally
            {
                ImageService.SafeCleanup(ctx);
                if (ctx.PauseOnExit)
                {
                    Console.Write("\n  Press Enter to exit...");
                    Console.ReadLine();
                }
            }

            return exitCode;
        }

        private static string FindRepoRoot()
        {
            string dir = Environment.CurrentDirectory;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                if (Directory.Exists(Path.Combine(dir, "profiles")) && Directory.Exists(Path.Combine(dir, "templates")))
                {
                    return dir;
                }
                dir = Path.GetDirectoryName(dir);
            }
            return Environment.CurrentDirectory;
        }

        private static void PrintBanner(BuildContext ctx)
        {
            string mode = ctx.DryRun ? "DryRun" : (ctx.UseEsd ? "Build ESD" : "Build WIM");
            string srcName = Path.GetFileName(ctx.IsoPath);
            if (File.Exists(ctx.IsoPath))
            {
                double gb = Math.Round(new FileInfo(ctx.IsoPath).Length / 1073741824.0, 2);
                srcName = string.Format("{0}  ({1:0.00} GB)", srcName, gb);
            }
            string outRel = ctx.OutputPath;
            if (!string.IsNullOrEmpty(ctx.RepoRoot) && outRel.StartsWith(ctx.RepoRoot, StringComparison.OrdinalIgnoreCase))
            {
                outRel = outRel.Substring(ctx.RepoRoot.Length).TrimStart('\\', '/');
            }

            ConsoleUi.WriteHeaderPanel(
                "BASE11",
                "Windows 11 Offline ISO Builder",
                BuildContext.Version,
                new[]
                {
                    new[] { "Profile", string.Format("{0}  ({1} · {2})", ctx.Profile, ctx.Edition, mode) },
                    new[] { "Source", srcName },
                    new[] { "Output", outRel }
                });
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Usage: tui.bat [options]   (run with no arguments to launch interactive TUI)");
            Console.WriteLine("  --iso <path>           Source Windows 11 ISO");
            Console.WriteLine("  --profile <name>       Profile name (base, dev, tech) [default: base]");
            Console.WriteLine("  --profile-path <path>  Path to custom profile JSON");
            Console.WriteLine("  --edition <name>       Target Windows edition [default: Windows 11 Pro]");
            Console.WriteLine("  --username <name>      Create Zero-OOBE local Admin account (blank password)");
            Console.WriteLine("  --computer-name <name> Set Windows ComputerName (max 15 chars, NetBIOS)");
            Console.WriteLine("  --timezone <tz>        Windows TimeZone ID, 'auto' (host TZ), or 'off' [default: auto]");
            Console.WriteLine("  --lang <locale>        Override UILanguage (auto-detected from ISO by default)");
            Console.WriteLine("  --offline              Download & bundle verified offline app installers");
            Console.WriteLine("  --esd                  Compress output install.wim to install.esd");
            Console.WriteLine("  --keep-work            Keep temporary work directories after build");
            Console.WriteLine("  --dry-run              Validate environment and show execution plan only");
        }
    }
}
