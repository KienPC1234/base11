using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Base11.PluginSdk
{
    public sealed class PluginProcResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
    }

    public sealed class PluginLog
    {
        public void Ok(string message) { Console.WriteLine("[OK] " + message); }
        public void Info(string message) { Console.WriteLine("[INFO] " + message); }
        public void Warn(string message) { Console.WriteLine("[WARN] " + message); }
        public void Error(string message) { Console.WriteLine("[ERROR] " + message); }
    }

    public sealed class PluginContext
    {
        public string PluginDir { get; private set; }
        public string MountDir { get; private set; }
        public bool IsOffline { get; private set; }
        public string[] Args { get; private set; }
        public PluginLog Log { get; private set; }

        public PluginContext(bool isOffline, string mountDir, string[] args)
        {
            PluginDir = AppDomain.CurrentDomain.BaseDirectory;
            IsOffline = isOffline;
            MountDir = mountDir ?? string.Empty;
            Args = args ?? new string[0];
            Log = new PluginLog();
        }

        public string PluginFile(string relativeName)
        {
            return Path.Combine(PluginDir, relativeName);
        }

        public string MountPath(string relativeWindowsPath)
        {
            return Path.Combine(MountDir, relativeWindowsPath.TrimStart('\\', '/'));
        }

        public PluginProcResult Run(string exe, string arguments, int timeoutMs = 300000, string workDir = null)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            string dir = !string.IsNullOrEmpty(workDir) ? workDir : PluginDir;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                psi.WorkingDirectory = dir;
            }

            using (var proc = Process.Start(psi))
            {
                if (proc == null) return new PluginProcResult { ExitCode = -1, StdOut = "", StdErr = "Failed to start process." };
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                    return new PluginProcResult { ExitCode = -2, StdOut = stdout, StdErr = "Process timed out." };
                }
                return new PluginProcResult { ExitCode = proc.ExitCode, StdOut = stdout, StdErr = stderr };
            }
        }

        /// <summary>
        /// Safely patches a TrustedInstaller-protected text file by backing up its ACL,
        /// granting temporary Administrators write access, applying transform(), and restoring
        /// NT SERVICE\TrustedInstaller ownership and original ACL in finally.
        /// </summary>
        public bool PatchProtectedFile(string filePath, Func<string, string> transform)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

            string aclBackup = Path.Combine(Path.GetTempPath(), "base11_acl_" + Guid.NewGuid().ToString("N") + ".acl");
            bool tookOwnership = false;
            try
            {
                Run("icacls.exe", string.Format("\"{0}\" /save \"{1}\" /Q", filePath, aclBackup), 15000);
                PluginProcResult own = Run("takeown.exe", string.Format("/F \"{0}\" /A", filePath), 15000);
                PluginProcResult acl = Run("icacls.exe", string.Format("\"{0}\" /grant *S-1-5-32-544:F /Q", filePath), 15000);
                tookOwnership = (own.ExitCode == 0 || acl.ExitCode == 0);

                string original = File.ReadAllText(filePath, Encoding.UTF8);
                string updated = transform(original);
                if (!string.Equals(original, updated, StringComparison.Ordinal))
                {
                    File.WriteAllText(filePath, updated, new UTF8Encoding(false));
                    return true;
                }
                return false;
            }
            finally
            {
                if (tookOwnership)
                {
                    try
                    {
                        Run("icacls.exe", string.Format("\"{0}\" /setowner \"NT SERVICE\\TrustedInstaller\" /Q", filePath), 15000);
                        if (File.Exists(aclBackup))
                        {
                            Run("icacls.exe", string.Format("\"{0}\" /restore \"{1}\" /Q", Path.GetDirectoryName(filePath), aclBackup), 15000);
                        }
                    }
                    catch { }
                }
                if (File.Exists(aclBackup)) { try { File.Delete(aclBackup); } catch { } }
            }
        }

        public bool PathExists(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return false;
            string expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
            if (expanded.IndexOf('*') < 0 && expanded.IndexOf('?') < 0)
            {
                return File.Exists(expanded) || Directory.Exists(expanded);
            }

            string[] parts = expanded.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            string pattern = parts[parts.Length - 1];
            int wildIdx = -1;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].IndexOf('*') >= 0 || parts[i].IndexOf('?') >= 0) { wildIdx = i; break; }
            }
            string root = string.Join("\\", parts, 0, wildIdx);
            if (root.EndsWith(":")) root += "\\";
            if (!Directory.Exists(root)) return false;
            try
            {
                return Directory.GetFiles(root, pattern, SearchOption.AllDirectories).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public bool AssertFileAbsent(string path, string okMessage, string warnMessage)
        {
            if (!PathExists(path)) { Log.Ok(okMessage); return true; }
            Log.Warn(warnMessage);
            return false;
        }

        public bool AssertFilePresent(string pathOrWildcard, string okMessage, string warnMessage)
        {
            if (PathExists(pathOrWildcard)) { Log.Ok(okMessage); return true; }
            Log.Warn(warnMessage);
            return false;
        }

        public string GetRegString(RegistryKey root, string subKey, string valueName)
        {
            using (RegistryKey key = root.OpenSubKey(subKey, false))
            {
                return key == null ? null : Convert.ToString(key.GetValue(valueName));
            }
        }

        public void SetRegDWord(RegistryKey root, string subKey, string valueName, int value)
        {
            using (RegistryKey key = root.CreateSubKey(subKey))
            {
                if (key != null) key.SetValue(valueName, value, RegistryValueKind.DWord);
            }
        }

        public void SetRegString(RegistryKey root, string subKey, string valueName, string value)
        {
            using (RegistryKey key = root.CreateSubKey(subKey))
            {
                if (key != null) key.SetValue(valueName, value ?? string.Empty, RegistryValueKind.String);
            }
        }
    }

    public abstract class Base11Plugin
    {
        public virtual int OnOffline(PluginContext ctx) { return 0; }
        public virtual int OnSpecialize(PluginContext ctx) { return 0; }
        public virtual int OnVerify(PluginContext ctx) { return 0; }
    }

    public static class PluginRunner
    {
        public static int Run(Base11Plugin plugin, string[] args)
        {
            try
            {
                if (args != null && args.Length >= 2 && args[0].Equals("--offline", StringComparison.OrdinalIgnoreCase))
                {
                    string mountDir = args[1];
                    string[] rest = args.Skip(2).ToArray();
                    var offCtx = new PluginContext(true, mountDir, rest);
                    return plugin.OnOffline(offCtx);
                }

                var ctx = new PluginContext(false, null, args);
                int rc = plugin.OnSpecialize(ctx);
                int vrc = plugin.OnVerify(ctx);
                return rc != 0 ? rc : vrc;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Unhandled plugin exception: " + ex.Message);
                return 1;
            }
        }
    }
}
