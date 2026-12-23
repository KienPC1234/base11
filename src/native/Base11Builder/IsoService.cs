using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Base11.Common;

namespace Base11.Builder
{
    public static class IsoService
    {
        public static string FindCsc()
        {
            string winDir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
            string[] candidates =
            {
                Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
                Path.Combine(winDir, @"Microsoft.NET\Framework\v4.0.30319\csc.exe")
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            throw new FileNotFoundException("Built-in .NET Framework 4.x csc.exe not found. Enable or install .NET Framework 4.8 from https://dotnet.microsoft.com/download/dotnet-framework/net48");
        }

        public static void CompileGuestTools(string repoRoot, string outputDir, bool includeAppInstaller)
        {
            string csc = FindCsc();
            string nativeDir = Path.Combine(repoRoot, @"src\native");
            string commonDir = Path.Combine(nativeDir, "Common");
            string manifest = Path.Combine(commonDir, "app.manifest");
            string iconPath = Path.Combine(repoRoot, @"assets\base11.ico");
            string modelsCs = Path.Combine(commonDir, "ManifestModels.cs");
            string procCs = Path.Combine(commonDir, "ProcessHelper.cs");
            string wallCs = Path.Combine(nativeDir, "Wallpaper.cs");

            Directory.CreateDirectory(outputDir);

            // 1. Base11Provisioner.exe (winexe -> zero console window in specialize)
            CompileTarget(csc, Path.Combine(outputDir, "Base11Provisioner.exe"), "winexe",
                new[] { modelsCs, procCs, Path.Combine(nativeDir, @"Base11Provisioner\Program.cs") },
                new[] { "System.dll", "System.Core.dll", "System.Runtime.Serialization.dll", "Microsoft.CSharp.dll" },
                null, iconPath);

            // 2. Base11AppInstaller.exe (only compiled & staged when online winget packages exist)
            if (includeAppInstaller)
            {
                CompileTarget(csc, Path.Combine(outputDir, "Base11AppInstaller.exe"), "exe",
                    new[] { modelsCs, procCs, wallCs, Path.Combine(nativeDir, @"Base11AppInstaller\Program.cs") },
                    new[] { "System.dll", "System.Core.dll", "System.Runtime.Serialization.dll" },
                    manifest, iconPath);
            }
            else
            {
                ConsoleUi.WriteSubStep("·", ConsoleUi.Gray, "Skipped Base11AppInstaller.exe", "no online packages");
            }
        }

        private static void CompileTarget(string csc, string outExe, string targetType, string[] sources, string[] refs, string manifest, string iconPath)
        {
            var sb = new StringBuilder();
            sb.Append("/nologo /utf8output /optimize+ /platform:x64 ");
            sb.AppendFormat("/target:{0} /out:\"{1}\" ", targetType, outExe);
            foreach (string r in refs) sb.AppendFormat("/reference:{0} ", r);
            if (!string.IsNullOrEmpty(manifest) && File.Exists(manifest))
            {
                sb.AppendFormat("/win32manifest:\"{0}\" ", manifest);
            }
            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                sb.AppendFormat("/win32icon:\"{0}\" ", iconPath);
            }
            foreach (string s in sources)
            {
                if (!File.Exists(s)) throw new FileNotFoundException("C# source missing: " + s);
                sb.AppendFormat("\"{0}\" ", s);
            }

            ProcessResult res = ProcessHelper.Run(csc, sb.ToString(), 60000);
            if (res.ExitCode != 0 || !File.Exists(outExe))
            {
                throw new InvalidOperationException("Failed to compile " + Path.GetFileName(outExe) + ": " + res.StdOut + " " + res.StdErr);
            }
            double kb = Math.Round(new FileInfo(outExe).Length / 1024.0, 1);
            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Compiled " + Path.GetFileName(outExe), string.Format("{0:0.0} KB ({1} x64)", kb, targetType));
        }

        public static string CompileCSharpPlugin(string repoRoot, string csFilePath, string outExePath, List<string> extraRefs = null)
        {
            string csc = FindCsc();
            Directory.CreateDirectory(Path.GetDirectoryName(outExePath));
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "System.dll",
                "System.Core.dll",
                "System.Xml.dll"
            };
            if (extraRefs != null)
            {
                foreach (string r in extraRefs)
                {
                    if (!string.IsNullOrWhiteSpace(r)) refs.Add(r.Trim());
                }
            }

            var sb = new StringBuilder();
            sb.AppendFormat("/nologo /utf8output /optimize+ /platform:x64 /target:exe /out:\"{0}\" ", outExePath);
            foreach (string r in refs) sb.AppendFormat("/reference:{0} ", r);

            string sdkPath = Path.Combine(repoRoot, @"src\native\Common\PluginSdk.cs");
            if (File.Exists(sdkPath)) sb.AppendFormat("\"{0}\" ", sdkPath);
            sb.AppendFormat("\"{0}\"", csFilePath);

            ProcessResult res = ProcessHelper.Run(csc, sb.ToString(), 60000);
            if (res.ExitCode != 0 || !File.Exists(outExePath))
            {
                throw new InvalidOperationException("Failed to compile C# plugin '" + Path.GetFileName(csFilePath) + "': " + res.StdOut + " " + res.StdErr);
            }
            return outExePath;
        }

        public static void BuildIso(BuildContext ctx, MergedProfile profile)
        {
            ConsoleUi.WriteNote("Staging autounattend.xml and compiling native C# tools");

            string oemBase11Dir = Path.Combine(ctx.ExtractDir, @"sources\$OEM$\$1\Base11");
            Directory.CreateDirectory(oemBase11Dir);

            List<OfflineInstallerEntry> stagedOffline = StageOfflineInstallers(ctx, profile, oemBase11Dir);
            List<PluginEntry> stagedPlugins = StagePlugins(ctx, profile, oemBase11Dir);

            List<string> pkgList = new List<string>(ctx.CustomWingetPackages ?? profile.WingetPackages);
            if (!ctx.BundleOfflineApps && profile.OfflineInstallers != null)
            {
                var stagedIds = new HashSet<string>(
                    stagedOffline.Where(x => !string.IsNullOrWhiteSpace(x.WingetId)).Select(x => x.WingetId),
                    StringComparer.OrdinalIgnoreCase);
                foreach (OfflineInstallerEntry item in profile.OfflineInstallers)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.WingetId)) continue;
                    if (!stagedIds.Contains(item.WingetId) && !pkgList.Any(p => p.Equals(item.WingetId, StringComparison.OrdinalIgnoreCase)))
                    {
                        pkgList.Add(item.WingetId);
                    }
                }
            }

            bool hasOnlineApps = pkgList.Count > 0;
            bool autoLaunchInstaller = hasOnlineApps && profile.AutoLaunchInstaller;
            StageAutounattendAndEiCfg(ctx, autoLaunchInstaller);

            CompileGuestTools(ctx.RepoRoot, oemBase11Dir, hasOnlineApps);
            var manifest = new PackagesManifest
            {
                Profile = profile.Name,
                GeneratedAt = DateTime.UtcNow.ToString("o"),
                OfflineInstallers = stagedOffline,
                WingetPackages = pkgList,
                DisableScheduledTasks = profile.DisableScheduledTasks,
                Plugins = stagedPlugins
            };
            JsonHelper.Save(Path.Combine(oemBase11Dir, "packages.json"), manifest);

            var rel = new ReleaseMetadata
            {
                Name = (profile.Branding != null && !string.IsNullOrWhiteSpace(profile.Branding.OemModel))
                    ? ctx.FormatVersionTemplate(profile.Branding.OemModel)
                    : ctx.FormatVersionTemplate("Base11 {VERSION}"),
                Profile = profile.Name,
                Edition = ctx.Edition,
                Base11Version = BuildContext.Version,
                BuiltAt = DateTime.UtcNow.ToString("o")
            };
            JsonHelper.Save(Path.Combine(oemBase11Dir, "release.json"), rel);

            // Trim unused clean-install clutter from ISO root (keep boot, efi, setup.exe, sources\sxs)
            TrimIsoExtractRoot(ctx.ExtractDir);

            // Build dual-boot ISO with oscdimg.exe
            string biosBoot = Path.Combine(ctx.ExtractDir, @"boot\etfsboot.com");
            string uefiBoot = Path.Combine(ctx.ExtractDir, @"efi\microsoft\boot\efisys.bin");
            if (!File.Exists(biosBoot) || !File.Exists(uefiBoot))
            {
                throw new FileNotFoundException("Boot sector files missing (etfsboot.com / efisys.bin).");
            }

            string outPath = Path.GetFullPath(ctx.OutputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            if (File.Exists(outPath)) File.Delete(outPath);

            string bootData = (biosBoot.Contains(" ") || uefiBoot.Contains(" "))
                ? string.Format("-bootdata:2#p0,e,b\"{0}\"#pEF,e,b\"{1}\"", biosBoot, uefiBoot)
                : string.Format("-bootdata:2#p0,e,b{0}#pEF,e,b{1}", biosBoot, uefiBoot);
            string oscArgs = string.Format("-m -o -u2 -udfver102 {0} \"{1}\" \"{2}\"", bootData, ctx.ExtractDir, outPath);

            RunOscdimgWithProgress(ctx.OscdimgPath, oscArgs);

            string sha256 = ComputeSha256WithProgress(outPath, "Computing SHA-256");
            string shaFile = outPath + ".sha256";
            File.WriteAllText(shaFile, string.Format("{0}  {1}{2}", sha256, Path.GetFileName(outPath), Environment.NewLine), Encoding.ASCII);

            double srcGb = Math.Round(new FileInfo(ctx.IsoPath).Length / 1073741824.0, 2);
            double outGb = Math.Round(new FileInfo(outPath).Length / 1073741824.0, 2);
            double delta = Math.Round(outGb - srcGb, 2);

            string outDisplay = outPath;
            if (!string.IsNullOrEmpty(ctx.RepoRoot) && outDisplay.StartsWith(ctx.RepoRoot, StringComparison.OrdinalIgnoreCase))
            {
                outDisplay = outDisplay.Substring(ctx.RepoRoot.Length).TrimStart('\\', '/');
            }
            ConsoleUi.DrawBoxCard("Build Summary", new[]
            {
                string.Format("Profile   : {0}   |   Edition: {1}", profile.Name, ctx.Edition),
                string.Format("Language  : {0}   |   AutoAdmin: {1}", ctx.UiLanguage ?? "en-US", string.IsNullOrWhiteSpace(ctx.DefaultUsername) ? "Off" : ctx.DefaultUsername),
                string.Format("Output    : {0} ({1} GB, delta {2:+0.00;-0.00;0.00} GB)", outDisplay, outGb, delta),
                string.Format("SHA-256   : {0}", sha256)
            }, ConsoleUi.Green);
        }

        private static void StageAutounattendAndEiCfg(BuildContext ctx, bool autoLaunchInstaller)
        {
            string templatePath = Path.Combine(ctx.RepoRoot, @"templates\autounattend.xml");
            if (!File.Exists(templatePath)) throw new FileNotFoundException("Missing template: " + templatePath);

            var doc = new XmlDocument();
            doc.Load(templatePath);
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("u", "urn:schemas-microsoft-com:unattend");
            const string uNs = "urn:schemas-microsoft-com:unattend";
            const string wcmNs = "http://schemas.microsoft.com/WMIConfig/2002/State";

            List<EditionEntry> editions = ProfileService.LoadEditions(ctx.RepoRoot);
            EditionEntry ed = editions.FirstOrDefault(x => x.Name.Equals(ctx.Edition, StringComparison.OrdinalIgnoreCase));
            string editionId = ed != null ? ed.EditionId : string.Empty;
            string genericKey = ed != null ? ed.GenericKey : string.Empty;

            XmlNode pkNode = doc.SelectSingleNode("//u:UserData/u:ProductKey", ns);
            if (pkNode != null)
            {
                if (string.IsNullOrWhiteSpace(genericKey))
                {
                    pkNode.ParentNode.RemoveChild(pkNode);
                }
                else
                {
                    XmlNode keyNode = pkNode.SelectSingleNode("u:Key", ns);
                    if (keyNode != null) keyNode.InnerText = genericKey;
                }
            }

            if (!string.IsNullOrWhiteSpace(ctx.DefaultUsername))
            {
                string[] reserved = { "Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount" };
                if (reserved.Any(r => r.Equals(ctx.DefaultUsername, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("DefaultUsername '" + ctx.DefaultUsername + "' is a reserved Windows built-in name.");
                }

                XmlNode shellSetup = doc.SelectSingleNode("//u:settings[@pass='oobeSystem']/u:component[@name='Microsoft-Windows-Shell-Setup']", ns);
                if (shellSetup != null)
                {
                    XmlElement userAccounts = doc.CreateElement("UserAccounts", uNs);
                    XmlElement localAccounts = doc.CreateElement("LocalAccounts", uNs);
                    XmlElement localAcct = doc.CreateElement("LocalAccount", uNs);
                    XmlAttribute actionAttr = doc.CreateAttribute("wcm", "action", wcmNs);
                    actionAttr.Value = "add";
                    localAcct.Attributes.Append(actionAttr);

                    AppendTextElement(doc, localAcct, uNs, "Name", ctx.DefaultUsername);
                    AppendTextElement(doc, localAcct, uNs, "DisplayName", ctx.DefaultUsername);
                    AppendTextElement(doc, localAcct, uNs, "Description", "Base11 Local Administrator");
                    AppendTextElement(doc, localAcct, uNs, "Group", "Administrators");

                    // WSIM canonical blank password encoding (UTF-16LE Base64 of "" + "Password")
                    // No <AutoLogon> block: avoids Win11 26H2 "Invalid credentials, delaying next attempt..." loop
                    XmlElement pwdEl = doc.CreateElement("Password", uNs);
                    AppendTextElement(doc, pwdEl, uNs, "Value", "UABhAHMAcwB3AG8AcgBkAA==");
                    AppendTextElement(doc, pwdEl, uNs, "PlainText", "false");
                    localAcct.AppendChild(pwdEl);

                    localAccounts.AppendChild(localAcct);
                    userAccounts.AppendChild(localAccounts);
                    shellSetup.AppendChild(userAccounts);

                    XmlNode oobeNode = shellSetup.SelectSingleNode("u:OOBE", ns);
                    if (oobeNode != null && oobeNode.SelectSingleNode("u:HideLocalAccountScreen", ns) == null)
                    {
                        AppendTextElement(doc, (XmlElement)oobeNode, uNs, "HideLocalAccountScreen", "true");
                    }
                }
            }

            // Optional TimeZone in oobeSystem (default: 'auto' uses host TimeZoneInfo.Local.Id; 'off' keeps Windows default)
            if (string.IsNullOrWhiteSpace(ctx.TimeZone) || !ctx.TimeZone.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                string tz = (string.IsNullOrWhiteSpace(ctx.TimeZone) || ctx.TimeZone.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    ? TimeZoneInfo.Local.Id
                    : ctx.TimeZone.Trim();
                XmlNode oobeShell = doc.SelectSingleNode("//u:settings[@pass='oobeSystem']/u:component[@name='Microsoft-Windows-Shell-Setup']", ns);
                if (oobeShell != null && !string.IsNullOrWhiteSpace(tz))
                {
                    XmlNode existingTz = oobeShell.SelectSingleNode("u:TimeZone", ns);
                    if (existingTz != null) existingTz.InnerText = tz;
                    else AppendTextElement(doc, (XmlElement)oobeShell, uNs, "TimeZone", tz);
                }
            }

            // Optional FirstLogonCommands to auto-launch Base11AppInstaller.exe (elevated, zero UAC prompt) when online packages exist
            if (autoLaunchInstaller)
            {
                XmlNode oobeShell = doc.SelectSingleNode("//u:settings[@pass='oobeSystem']/u:component[@name='Microsoft-Windows-Shell-Setup']", ns);
                if (oobeShell != null)
                {
                    XmlElement flc = doc.CreateElement("FirstLogonCommands", uNs);
                    XmlElement cmd = doc.CreateElement("SynchronousCommand", uNs);
                    XmlAttribute actionAttr = doc.CreateAttribute("wcm", "action", wcmNs);
                    actionAttr.Value = "add";
                    cmd.Attributes.Append(actionAttr);
                    AppendTextElement(doc, cmd, uNs, "Order", "1");
                    AppendTextElement(doc, cmd, uNs, "Description", "Launch Base11 App Installer on first logon");
                    AppendTextElement(doc, cmd, uNs, "CommandLine", @"C:\Base11\Base11AppInstaller.exe");
                    AppendTextElement(doc, cmd, uNs, "RequiresUserInput", "true");
                    flc.AppendChild(cmd);
                    oobeShell.AppendChild(flc);
                }
            }

            // Optional ComputerName in specialize pass (NetBIOS max 15 chars)
            if (!string.IsNullOrWhiteSpace(ctx.ComputerName))
            {
                string cn = Regex.Replace(ctx.ComputerName.Trim(), @"[^A-Za-z0-9\-]", "");
                if (cn.Length > 15) cn = cn.Substring(0, 15);
                if (!string.IsNullOrEmpty(cn))
                {
                    XmlNode specPass = doc.SelectSingleNode("//u:settings[@pass='specialize']", ns);
                    if (specPass != null)
                    {
                        XmlElement specShell = (XmlElement)specPass.SelectSingleNode("u:component[@name='Microsoft-Windows-Shell-Setup']", ns);
                        if (specShell == null)
                        {
                            specShell = doc.CreateElement("component", uNs);
                            specShell.SetAttribute("name", "Microsoft-Windows-Shell-Setup");
                            specShell.SetAttribute("processorArchitecture", "amd64");
                            specShell.SetAttribute("publicKeyToken", "31bf3856ad364e35");
                            specShell.SetAttribute("language", "neutral");
                            specShell.SetAttribute("versionScope", "nonSxS");
                            specPass.AppendChild(specShell);
                        }
                        XmlNode existingCn = specShell.SelectSingleNode("u:ComputerName", ns);
                        if (existingCn != null) existingCn.InnerText = cn;
                        else AppendTextElement(doc, specShell, uNs, "ComputerName", cn);
                    }
                }
            }

            string lang = string.IsNullOrWhiteSpace(ctx.UiLanguage) ? "en-US" : ctx.UiLanguage;
            foreach (string tag in new[] { "UILanguage", "InputLocale", "SystemLocale", "UserLocale" })
            {
                XmlNodeList nodes = doc.SelectNodes("//u:" + tag, ns);
                if (nodes != null)
                {
                    foreach (XmlNode n in nodes) n.InnerText = lang;
                }
            }

            doc.Save(Path.Combine(ctx.ExtractDir, "autounattend.xml"));

            if (!string.IsNullOrWhiteSpace(editionId))
            {
                string eiCfg = string.Format("[EditionID]\r\n{0}\r\n[Channel]\r\nRetail\r\n[VL]\r\n0\r\n", editionId);
                File.WriteAllText(Path.Combine(ctx.ExtractDir, @"sources\ei.cfg"), eiCfg, Encoding.ASCII);
            }
        }

        private static void AppendTextElement(XmlDocument doc, XmlElement parent, string nsUri, string name, string value)
        {
            XmlElement el = doc.CreateElement(name, nsUri);
            el.InnerText = value;
            parent.AppendChild(el);
        }

        private static List<OfflineInstallerEntry> StageOfflineInstallers(BuildContext ctx, MergedProfile profile, string oemBase11Dir)
        {
            var staged = new List<OfflineInstallerEntry>();
            List<OfflineInstallerEntry> allowed = ctx.CustomOfflineInstallers ?? profile.OfflineInstallers;
            if (!ctx.BundleOfflineApps || allowed == null || allowed.Count == 0) return staged;
            if (!Directory.Exists(ctx.InstallersPath)) return staged;

            var allowedNames = new HashSet<string>(
                allowed.Where(x => !string.IsNullOrWhiteSpace(x.Filename)).Select(x => x.Filename),
                StringComparer.OrdinalIgnoreCase);

            string[] bins = Directory.GetFiles(ctx.InstallersPath)
                .Where(f =>
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    string fn = Path.GetFileName(f);
                    return (ext == ".exe" || ext == ".msi") && allowedNames.Contains(fn) && EnvironmentService.TestValidInstallerBinary(f);
                })
                .ToArray();
            if (bins.Length == 0) return staged;

            string oemInstDir = Path.Combine(oemBase11Dir, "installers");
            Directory.CreateDirectory(oemInstDir);
            var shaLines = new List<string>();

            foreach (string bin in bins)
            {
                string fileName = Path.GetFileName(bin);
                string hash = ProcessHelper.ComputeSha256(bin);
                File.Copy(bin, Path.Combine(oemInstDir, fileName), true);
                shaLines.Add(hash + "  " + fileName);

                OfflineInstallerEntry meta = profile.OfflineInstallers.FirstOrDefault(x => x.Filename.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                staged.Add(new OfflineInstallerEntry
                {
                    Name = meta != null ? meta.Name : Path.GetFileNameWithoutExtension(fileName),
                    WingetId = meta != null ? meta.WingetId : string.Empty,
                    Filename = fileName,
                    Args = meta != null && !string.IsNullOrWhiteSpace(meta.Args)
                        ? meta.Args
                        : (fileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? "/qn /norestart" : "/S"),
                    Sha256 = hash
                });
            }

            File.WriteAllLines(Path.Combine(oemInstDir, "checksums.sha256"), shaLines.ToArray(), Encoding.ASCII);
            File.WriteAllLines(Path.Combine(ctx.InstallersPath, "checksums.sha256"), shaLines.ToArray(), Encoding.ASCII);
            ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Staged offline installers", string.Format("{0} verified + sha256", staged.Count));
            return staged;
        }

        private static List<PluginEntry> StagePlugins(BuildContext ctx, MergedProfile profile, string oemBase11Dir)
        {
            var staged = new List<PluginEntry>();
            List<PluginEntry> targets = ctx.CustomPlugins ?? profile.Plugins;
            if (targets == null || targets.Count == 0) return staged;

            string pluginsCacheRoot = Path.Combine(ctx.InstallersPath, "plugins");
            string oemPluginsRoot = Path.Combine(oemBase11Dir, "plugins");

            foreach (PluginEntry pl in targets)
            {
                if (pl == null || (pl.Enabled.HasValue && !pl.Enabled.Value)) continue;
                if (string.IsNullOrWhiteSpace(pl.Id) || string.IsNullOrWhiteSpace(pl.Filename)) continue;
                if (!string.IsNullOrWhiteSpace(pl.Stage) && pl.Stage.Equals("offline", StringComparison.OrdinalIgnoreCase)) continue;

                string safeId = pl.Id.Trim();
                string srcDir = Path.Combine(pluginsCacheRoot, safeId);
                string mainName = Path.GetFileName(pl.Filename);
                string mainSrc = Path.Combine(srcDir, mainName);
                if (!File.Exists(mainSrc)) continue;

                string dstDir = Path.Combine(oemPluginsRoot, safeId);
                Directory.CreateDirectory(dstDir);
                var shaLines = new List<string>();

                bool isCSharp = (!string.IsNullOrWhiteSpace(pl.Type) && pl.Type.Equals("cs", StringComparison.OrdinalIgnoreCase))
                    || mainName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

                string stagedName;
                string stagedType;
                string stagedMainPath;
                if (isCSharp)
                {
                    stagedName = Path.GetFileNameWithoutExtension(mainName) + ".exe";
                    stagedType = "exe";
                    stagedMainPath = Path.Combine(dstDir, stagedName);
                    CompileCSharpPlugin(ctx.RepoRoot, mainSrc, stagedMainPath, pl.References);
                    double kb = Math.Round(new FileInfo(stagedMainPath).Length / 1024.0, 1);
                    ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Compiled C# plugin " + safeId, string.Format("{0} ({1:0.0} KB)", stagedName, kb));
                }
                else
                {
                    stagedName = mainName;
                    stagedType = pl.Type;
                    stagedMainPath = Path.Combine(dstDir, mainName);
                    File.Copy(mainSrc, stagedMainPath, true);
                }

                string mainHash = ProcessHelper.ComputeSha256(stagedMainPath);
                shaLines.Add(mainHash + "  " + stagedName);

                var stagedDeps = new List<PluginFileEntry>();
                if (pl.Files != null)
                {
                    foreach (PluginFileEntry dep in pl.Files)
                    {
                        if (dep == null || string.IsNullOrWhiteSpace(dep.Filename)) continue;
                        string depName = Path.GetFileName(dep.Filename);
                        string depSrc = Path.Combine(srcDir, depName);
                        if (!File.Exists(depSrc)) continue;

                        string depHash = ProcessHelper.ComputeSha256(depSrc);
                        File.Copy(depSrc, Path.Combine(dstDir, depName), true);
                        shaLines.Add(depHash + "  " + depName);
                        stagedDeps.Add(new PluginFileEntry
                        {
                            Filename = depName,
                            Url = dep.Url,
                            Sha256 = depHash
                        });
                    }
                }

                File.WriteAllLines(Path.Combine(dstDir, "checksums.sha256"), shaLines.ToArray(), Encoding.ASCII);
                staged.Add(new PluginEntry
                {
                    Id = safeId,
                    Name = pl.Name ?? safeId,
                    Enabled = true,
                    Type = stagedType,
                    Filename = stagedName,
                    Args = pl.Args ?? string.Empty,
                    Sha256 = mainHash,
                    Verify = pl.Verify,
                    Files = stagedDeps
                });
            }

            if (staged.Count > 0)
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Staged script plugins", string.Format("{0} verified + sha256", staged.Count));
            }
            return staged;
        }

        private static void TrimIsoExtractRoot(string extractDir)
        {
            int removed = 0;
            string supportDir = Path.Combine(extractDir, "support");
            if (Directory.Exists(supportDir))
            {
                try { Directory.Delete(supportDir, true); removed++; } catch { }
            }
            string autorun = Path.Combine(extractDir, "autorun.inf");
            if (File.Exists(autorun))
            {
                try { File.Delete(autorun); removed++; } catch { }
            }
            if (removed > 0)
            {
                ConsoleUi.WriteSubStep("✓", ConsoleUi.Green, "Trimmed ISO root clutter", "support/, autorun.inf");
            }
        }

        private static void RunOscdimgWithProgress(string oscdimgPath, string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = oscdimgPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var sw = Stopwatch.StartNew();
            double lastPct = 0;
            var errBuf = new StringBuilder();

            using (var proc = new Process { StartInfo = psi })
            {
                DataReceivedEventHandler handler = (s, e) =>
                {
                    if (e.Data == null) return;
                    Match m = Regex.Match(e.Data, @"(\d{1,3})\s*%");
                    if (m.Success)
                    {
                        double pct;
                        if (double.TryParse(m.Groups[1].Value, out pct) && pct >= lastPct)
                        {
                            lastPct = pct;
                            ConsoleUi.WriteProgressInline("Building ISO", pct, sw.Elapsed, false, null);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        errBuf.AppendLine(e.Data);
                    }
                };
                proc.OutputDataReceived += handler;
                proc.ErrorDataReceived += handler;

                ConsoleUi.WriteProgressInline("Building ISO", 0, TimeSpan.Zero, false, null);
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                while (!proc.WaitForExit(300))
                {
                    ConsoleUi.WriteProgressInline("Building ISO", lastPct, sw.Elapsed, false, null);
                }
                proc.WaitForExit();
                sw.Stop();

                if (proc.ExitCode != 0)
                {
                    Console.WriteLine();
                    throw new InvalidOperationException("oscdimg.exe failed (exit " + proc.ExitCode + "): " + errBuf);
                }
                ConsoleUi.WriteProgressInline("Building ISO", 100, sw.Elapsed, true, null);
            }
        }

        private static string ComputeSha256WithProgress(string filePath, string label)
        {
            long total = new FileInfo(filePath).Length;
            if (total <= 0) total = 1;
            long done = 0;
            int finished = 0;
            byte[] buf = new byte[8 * 1024 * 1024]; // 8 MB sequential buffer
            var sw = Stopwatch.StartNew();

            Task uiTask = Task.Run(() =>
            {
                while (Volatile.Read(ref finished) == 0)
                {
                    long cur = Interlocked.Read(ref done);
                    ConsoleUi.WriteProgressInline(label, (cur * 100.0) / total, sw.Elapsed, false, null);
                    Thread.Sleep(150);
                }
            });

            using (var sha = SHA256.Create())
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length, FileOptions.SequentialScan))
            {
                try
                {
                    int read;
                    while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        sha.TransformBlock(buf, 0, read, null, 0);
                        Interlocked.Add(ref done, read);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                }
                finally
                {
                    Volatile.Write(ref finished, 1);
                    try { uiTask.Wait(500); } catch { }
                }
                sw.Stop();
                ConsoleUi.WriteProgressInline(label, 100, sw.Elapsed, true, null);

                var sb = new StringBuilder(64);
                foreach (byte b in sha.Hash) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }
    }
}
