using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Base11.Common
{
    public static class ConsoleUi
    {
        private const int STD_OUTPUT_HANDLE = -11;
        private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;

        public const string Reset = "\x1b[0m";
        public const string Bold = "\x1b[1m";
        public const string Dim = "\x1b[2m";
        public const string Cyan = "\x1b[96m";
        public const string Green = "\x1b[92m";
        public const string Yellow = "\x1b[93m";
        public const string Red = "\x1b[91m";
        public const string White = "\x1b[97m";
        public const string Gray = "\x1b[90m";
        public const string AccentBg = "\x1b[48;2;23;37;58m";

        private static readonly char[] SpinnerFrames = { '⠋', '⠙', '⠹', '⠸', '⠼', '⠴', '⠦', '⠧', '⠇', '⠏' };
        private static int _spinnerIndex;

        public static bool AnsiEnabled { get; private set; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        public static readonly string[] LogoLines =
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

        public static readonly string[] LogoGradient =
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

        public static void Init(string title)
        {
            try { Console.Title = title; } catch { }
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            try
            {
                IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
                uint mode;
                if (GetConsoleMode(handle, out mode))
                {
                    AnsiEnabled = SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
                }
            }
            catch
            {
                AnsiEnabled = false;
            }
        }

        public static int GetWidth()
        {
            int w = 80;
            try { w = Console.WindowWidth; } catch { }
            return Math.Max(46, Math.Min(78, w - 4));
        }

        public static string Style(string ansi, string text)
        {
            return AnsiEnabled ? ansi + text + Reset : text;
        }

        public static string Fit(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return string.Empty;
            if (text.Length <= maxLen) return text;
            return maxLen <= 3 ? text.Substring(0, maxLen) : text.Substring(0, maxLen - 3) + "...";
        }

        public static void WriteHeaderPanel(string appName, string subtitle, string version, string[][] metaRows)
        {
            int width = GetWidth();
            string ver = "v" + version;
            Console.WriteLine();
            Console.WriteLine("  " + Style(Gray, "╭" + new string('─', width) + "╮"));

            string titlePlain = "  " + appName + "  ·  " + subtitle;
            int maxTitle = Math.Max(10, width - ver.Length - 4);
            if (titlePlain.Length > maxTitle) titlePlain = Fit(titlePlain, maxTitle);
            int gap = Math.Max(2, width - titlePlain.Length - ver.Length - 2);
            string titleLine = "  " + Style(Cyan + Bold, appName) + Style(Gray, "  ·  ") +
                               Style(White, Fit(subtitle, Math.Max(4, titlePlain.Length - appName.Length - 7)));
            // Compute exact visible length for right border alignment regardless of version length
            int titleVisLen = 2 + appName.Length + 5 + Fit(subtitle, Math.Max(4, titlePlain.Length - appName.Length - 7)).Length;
            int exactGap = Math.Max(1, width - titleVisLen - ver.Length - 2);
            Console.WriteLine("  " + Style(Gray, "│") + titleLine + new string(' ', exactGap) + Style(Gray, ver + "  ") + Style(Gray, "│"));

            if (metaRows != null && metaRows.Length > 0)
            {
                Console.WriteLine("  " + Style(Gray, "│") + new string(' ', width) + Style(Gray, "│"));
                foreach (string[] row in metaRows)
                {
                    if (row == null || row.Length < 2) continue;
                    string key = (row[0] ?? "").PadRight(9);
                    string val = Fit(row[1] ?? "", Math.Max(8, width - 14));
                    int rowGap = Math.Max(0, width - 2 - key.Length - 1 - val.Length);
                    Console.WriteLine("  " + Style(Gray, "│") + "  " + Style(Gray, key) + " " + Style(White, val) + new string(' ', rowGap) + Style(Gray, "│"));
                }
            }

            Console.WriteLine("  " + Style(Gray, "╰" + new string('─', width) + "╯"));
            Console.WriteLine();
        }

        public static void WriteStageHeader(int stage, int totalStages, string title, bool done = false, string rightMeta = null)
        {
            int width = GetWidth();
            string icon = done ? Style(Green, "✓") : Style(Cyan, "▸");
            string prefixPlain = string.Format("  {0}  {1}/{2}  {3}", done ? "✓" : "▸", stage, totalStages, title);
            string meta = rightMeta ?? string.Empty;
            int gap = Math.Max(2, width + 2 - prefixPlain.Length - meta.Length);
            Console.WriteLine("  " + icon + "  " + Style(done ? Green : Cyan, string.Format("{0}/{1}", stage, totalStages)) + "  " +
                              Style(done ? White : Bold + White, title) +
                              (string.IsNullOrEmpty(meta) ? "" : new string(' ', gap) + Style(Gray, meta)));
        }

        public static void WriteSubStep(string glyph, string glyphColor, string label, string rightMeta = null)
        {
            int width = GetWidth();
            string meta = rightMeta ?? string.Empty;
            // Align value neatly right after the label column (same left edge as progress bars) when it fits comfortably
            int valCol = 28;
            int maxLabel = Math.Max(12, width - 8 - meta.Length);
            string fitLabel = Fit(label ?? string.Empty, maxLabel);
            if (string.IsNullOrEmpty(meta))
            {
                Console.WriteLine("     " + Style(glyphColor, glyph) + "  " + Style(White, fitLabel));
                return;
            }
            string paddedLabel = fitLabel.Length < valCol ? fitLabel.PadRight(valCol) : fitLabel + "  ";
            Console.WriteLine("     " + Style(glyphColor, glyph) + "  " + Style(White, paddedLabel) + " " + Style(Gray, meta));
        }

        public static void WriteNote(string text)
        {
            int width = GetWidth();
            Console.WriteLine("     " + Style(Gray, "·  " + Fit(text, Math.Max(12, width - 8))));
        }

        public static void WriteProgressInline(string label, double percent, TimeSpan elapsed, bool done, string extra)
        {
            int pct = (int)Math.Max(0, Math.Min(100, Math.Round(percent)));
            int barWidth = 22;
            int filled = (int)Math.Round(barWidth * (pct / 100.0));
            string bar = Style(done ? Green : Cyan, new string('━', filled)) + Style(Gray, new string('─', barWidth - filled));
            string icon = done ? Style(Green, "✓") : Style(Cyan, SpinnerFrames[_spinnerIndex++ % SpinnerFrames.Length].ToString());
            string timeStr = string.Format("{0:00}:{1:00}", (int)elapsed.TotalMinutes, elapsed.Seconds);
            string fitLabel = Fit(label ?? string.Empty, 28).PadRight(28);
            string suffix = string.IsNullOrEmpty(extra) ? timeStr : extra + " · " + timeStr;
            string line = string.Format("\r     {0}  {1} {2} {3,3}%  {4}", icon, fitLabel, bar, pct, Style(Gray, suffix));
            if (AnsiEnabled) line += "\x1b[K";
            Console.Write(line);
            if (done) Console.WriteLine();
        }

        public static void DrawBoxCard(string title, string[] lines, string borderColor)
        {
            int width = GetWidth();
            string head = "─ " + Fit(title, Math.Max(8, width - 6)) + " ";
            int fill = Math.Max(2, width - head.Length);
            Console.WriteLine();
            Console.WriteLine("  " + Style(borderColor, "╭" + head + new string('─', fill) + "╮"));
            foreach (string raw in lines)
            {
                string line = Fit(raw ?? string.Empty, Math.Max(8, width - 2));
                Console.WriteLine("  " + Style(borderColor, "│ ") + line.PadRight(width - 2) + Style(borderColor, " │"));
            }
            Console.WriteLine("  " + Style(borderColor, "╰" + new string('─', width) + "╯"));
        }
    }
}
