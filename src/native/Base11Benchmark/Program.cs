using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Base11.Common;

namespace Base11.Benchmark
{
    internal static class Program
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private sealed class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        private static int Main(string[] args)
        {
            ConsoleUi.Init("base11 // System Benchmark");
            Console.WriteLine("Collecting read-only system metrics (best run 2-3 minutes after idle logon)...");

            string caption = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", "Windows 11");
            string build = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "N/A");
            string ubr = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", "0");
            string oemMfr = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation", "Manufacturer", "N/A");
            string oemModel = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation", "Model", "N/A");

            string appsTheme = ReadReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", "") == "0" ? "Dark" : "Light";
            string sysTheme = ReadReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", "") == "0" ? "Dark" : "Light";

            var mem = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(mem);
            double totalRamGb = Math.Round(mem.ullTotalPhys / 1073741824.0, 2);
            double usedRamGb = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0, 2);

            Process[] procs = Process.GetProcesses();
            int procCount = procs.Length;
            int threadCount = 0;
            foreach (Process p in procs)
            {
                try { threadCount += p.Threads.Count; } catch { }
            }

            int runningServices = 0;
            try
            {
                runningServices = ServiceController.GetServices().Count(s => s.Status == ServiceControllerStatus.Running);
            }
            catch { }

            double diskUsedGb = 0;
            double diskTotalGb = 0;
            try
            {
                var cDrive = new DriveInfo("C");
                diskTotalGb = Math.Round(cDrive.TotalSize / 1073741824.0, 2);
                diskUsedGb = Math.Round((cDrive.TotalSize - cDrive.AvailableFreeSpace) / 1073741824.0, 2);
            }
            catch { }

            string longPaths = ReadReg(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", "0");
            string devMode = ReadReg(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowDevelopmentWithoutDevLicense", "0");
            string defender = GetServiceState("WinDefend");
            string spooler = GetServiceState("Spooler");
            string diagTrack = GetServiceState("DiagTrack");

            string installLog = @"C:\Base11\install.log";
            string logSummary = "Not present (`C:\\Base11\\install.log` not found).";
            if (File.Exists(installLog))
            {
                string text = File.ReadAllText(installLog, Encoding.UTF8);
                int ok = Regex.Matches(text, @"\[OK\]").Count;
                int fail = Regex.Matches(text, @"\[FAILED\]").Count;
                logSummary = string.Format("Found `{0}`: **[OK]** = {1}, **[FAILED]** = {2}", installLog, ok, fail);
            }

            var sb = new StringBuilder();
            sb.AppendLine("# base11 Benchmark Report");
            sb.AppendLine();
            sb.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            sb.AppendLine("## System Identity");
            sb.AppendLine();
            sb.AppendLine("| Field | Value |");
            sb.AppendLine("| :--- | :--- |");
            sb.AppendLine("| OS | " + caption + " (Build " + build + "." + ubr + ") |");
            sb.AppendLine("| OEM Manufacturer | " + oemMfr + " |");
            sb.AppendLine("| OEM Model | " + oemModel + " |");
            sb.AppendLine("| Theme | Apps=" + appsTheme + ", System=" + sysTheme + " |");
            sb.AppendLine();
            sb.AppendLine("## Resource Footprint");
            sb.AppendLine();
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("| :--- | :--- |");
            sb.AppendLine(string.Format("| RAM Used / Total | {0} GB / {1} GB ({2}%) |", usedRamGb, totalRamGb, mem.dwMemoryLoad));
            sb.AppendLine("| Running Processes | " + procCount + " |");
            sb.AppendLine("| Total Threads | " + threadCount + " |");
            sb.AppendLine("| Running Services | " + runningServices + " |");
            sb.AppendLine(string.Format("| Disk C: Used / Total | {0} GB / {1} GB |", diskUsedGb, diskTotalGb));
            sb.AppendLine();
            sb.AppendLine("## Core Feature & Service States");
            sb.AppendLine();
            sb.AppendLine("| Component | State |");
            sb.AppendLine("| :--- | :--- |");
            sb.AppendLine("| LongPathsEnabled | " + longPaths + " |");
            sb.AppendLine("| Developer Mode | " + devMode + " |");
            sb.AppendLine("| Windows Defender (`WinDefend`) | " + defender + " |");
            sb.AppendLine("| Print Spooler (`Spooler`) | " + spooler + " |");
            sb.AppendLine("| Telemetry (`DiagTrack`) | " + diagTrack + " |");
            sb.AppendLine();
            sb.AppendLine("## Provisioning Log");
            sb.AppendLine();
            sb.AppendLine(logSummary);

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string reportPath = Path.Combine(desktop, "base11_benchmark_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".md");
            File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);

            ConsoleUi.DrawBoxCard("Benchmark Complete", new[]
            {
                string.Format("RAM      : {0} / {1} GB ({2}%)   Processes: {3}   Services: {4}", usedRamGb, totalRamGb, mem.dwMemoryLoad, procCount, runningServices),
                string.Format("Disk C:  : {0} / {1} GB", diskUsedGb, diskTotalGb),
                "Report   : " + reportPath
            }, ConsoleUi.Green);

            if (args.Length == 0 || !args.Contains("--no-pause"))
            {
                Console.Write("\n  Press Enter to exit...");
                Console.ReadLine();
            }
            return 0;
        }

        private static string ReadReg(RegistryKey root, string subKey, string name, string fallback)
        {
            try
            {
                using (RegistryKey key = root.OpenSubKey(subKey, false))
                {
                    if (key == null) return fallback;
                    object val = key.GetValue(name);
                    return val == null ? fallback : Convert.ToString(val);
                }
            }
            catch
            {
                return fallback;
            }
        }

        private static string GetServiceState(string serviceName)
        {
            try
            {
                using (var sc = new ServiceController(serviceName))
                {
                    return sc.Status.ToString();
                }
            }
            catch
            {
                return "Not found";
            }
        }
    }
}
