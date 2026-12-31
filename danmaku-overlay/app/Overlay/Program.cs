// Program.cs - 弹幕窗原生 exe 的入口：参数解析、路径解析、渲染器分发。
// 逐项复刻 app\danmaku-dib.ps1（param 块 + 路径规则 + [GpuOverlay]::Run / [DibOverlay]::Run 分发）。
// 渲染源码 ..\DibOverlay.cs / ..\GpuOverlay.cs 原样链接进本工程，不在这里改任何绘制逻辑。
//
// 参数（大小写不敏感；-Name value、-Name:value、-Name=value 都接受；名字可按 PowerShell 习惯唯一缩写；
//       开关 -Stats / -Demo 可裸写（= true），也可 -Stats:$true / -Stats:false / -Stats:1 / -Stats:0）：
//   -FontSize <int=30>   -Speed <double=180>   -MaxItems <int=0>   -Opacity <double=0.95>   -Margin <int=48>
//   -Region full|half|quarter (=full)
//   -Feed <path=''>      空 = root\runtime\danmaku.jsonl；相对路径按 root 解析；绝对路径直接用
//   -Stats               往 stdout 打统计行（win=... / fps=...）
//   -DemoInterval <int=900>   -Demo
//   -Renderer dib|gpu (=dib)   -Adapter auto|discrete|integrated (=auto，仅 gpu 生效)
//
// 路径规则（与 ps1 相同）：root = exe 所在目录的父目录（bin\danmaku-overlay.exe → 项目根）；
//   runtimeDir = feed 所在目录；stats = runtimeDir\overlay-stats.json；cfg = runtimeDir\overlay-config.json。
//
// 退出码：0 正常；
//   10 仅 GpuOverlay.Run 内部使用（GPU 初始化失败）：本入口捕获后打印「GPU 初始化失败，回退 DIB 渲染」，
//      改跑 DibOverlay.Run，最终返回 0（与 ps1 行为一致）；
//   1 参数错误 / 路径解析失败 / 未捕获异常（ps1 里 $ErrorActionPreference='Stop' 同样以非 0 退出）；
//   其余（2 EndDraw / 3 Present / 4 Commit）原样透传 GpuOverlay.Run 的退出码。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DanmakuOverlay
{
    internal static class Program
    {
        const int ExitError = 1;
        const int ExitGpuInitFailed = 10;

        static readonly string[] RegionValues = { "full", "half", "quarter" };
        static readonly string[] RendererValues = { "dib", "gpu" };
        static readonly string[] AdapterValues = { "auto", "discrete", "integrated" };

        // 与 ps1 的 param(...) 同名同序
        static readonly string[] ParamNames = {
            "FontSize", "Speed", "MaxItems", "Opacity", "Margin", "Region",
            "Feed", "Stats", "DemoInterval", "Demo", "Renderer", "Adapter"
        };

        sealed class Options
        {
            public int FontSize = 30;
            public double Speed = 180;
            public int MaxItems = 0;
            public double Opacity = 0.95;
            public int Margin = 48;
            public string Region = "full";
            public string Feed = "";
            public bool Stats = false;
            public int DemoInterval = 900;
            public bool Demo = false;
            public string Renderer = "dib";
            public string Adapter = "auto";
        }

        sealed class UsageException : Exception
        {
            public UsageException(string message) : base(message) { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            SetupConsole();

            Options o;
            try {
                o = ParseArgs(args);
            } catch (UsageException ex) {
                WriteError(ex.Message);
                return ExitError;
            }

            string feed, statsFile, cfgFile;
            try {
                ResolvePaths(o, out feed, out statsFile, out cfgFile);
            } catch (Exception ex) {
                WriteError("路径解析失败: " + ex.Message);
                return ExitError;
            }

            int code;
            try {
                if (o.Renderer == "gpu") {
                    // 两个引擎的 Run 参数顺序一致；GPU 初始化失败用退出码 10 表示，回退 DIB 重跑一次
                    code = GpuOverlay.Run(o.FontSize, o.Speed, o.MaxItems, o.Opacity, o.Margin, o.Region,
                        o.Demo, o.DemoInterval, o.Stats, feed, statsFile, cfgFile, o.Adapter);
                    if (code == ExitGpuInitFailed) {
                        Console.WriteLine("GPU 初始化失败，回退 DIB 渲染");
                        FlushOut();
                        DibOverlay.Run(o.FontSize, o.Speed, o.MaxItems, o.Opacity, o.Margin, o.Region,
                            o.Demo, o.DemoInterval, o.Stats, feed, statsFile, cfgFile);
                        code = 0;   // DibOverlay.Run 没有返回值，正常结束即 0
                    }
                } else {
                    DibOverlay.Run(o.FontSize, o.Speed, o.MaxItems, o.Opacity, o.Margin, o.Region,
                        o.Demo, o.DemoInterval, o.Stats, feed, statsFile, cfgFile);
                    code = 0;
                }
            } catch (Exception ex) {
                WriteError("运行失败: " + ex.GetType().Name + ": " + ex.Message);
                code = ExitError;
            }
            FlushOut();
            return code;
        }

        // ---------------- 控制台 ----------------
        // WinExe 不主动创建控制台：父进程（Node spawn pipe）重定向 stdout/stderr 时照常可写；
        // 没重定向时 Console 写入被丢弃，不报错。输出编码统一成 UTF-8（无 BOM），
        // 避免 Node 按 UTF-8 读 pipe 时中文日志/提示乱码；没有控制台时设置代码页可能抛异常，
        // 那种情况下若 stdout/stderr 已被重定向，就自己包一层 UTF-8 写入器兜底。
        static void SetupConsole()
        {
            try {
                Console.OutputEncoding = new UTF8Encoding(false);
            } catch {
                try {
                    if (Console.IsOutputRedirected)
                        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
                } catch { }
                try {
                    if (Console.IsErrorRedirected)
                        Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
                } catch { }
            }
        }

        static void FlushOut()
        {
            try { Console.Out.Flush(); } catch { }
        }

        static void WriteError(string msg)
        {
            try {
                Console.Error.WriteLine("danmaku-overlay: " + msg);
                Console.Error.Flush();
            } catch { }
        }

        // ---------------- 参数解析 ----------------
        static Options ParseArgs(string[] args)
        {
            Options o = new Options();
            if (args == null) return o;

            for (int i = 0; i < args.Length; i++) {
                string tok = args[i];
                if (tok == null) continue;
                if (tok.Length == 0) throw new UsageException("存在空参数");
                if (tok[0] != '-')
                    throw new UsageException("无法识别的参数 '" + tok + "'（本程序没有位置参数，参数都以 - 开头）");

                string body = tok.Substring(1);
                string inline = null;
                int sep = body.IndexOfAny(new char[] { ':', '=' });
                if (sep >= 0) {
                    inline = body.Substring(sep + 1);
                    body = body.Substring(0, sep);
                }
                if (body.Length == 0) throw new UsageException("无法识别的参数 '" + tok + "'");

                string name = ResolveName(body);

                // 开关：裸写 = true；带值必须能解析成布尔（-Stats:$true / -Stats:false / -Stats:1 / -Stats:0）
                if (name == "Stats" || name == "Demo") {
                    bool v = (inline == null) ? true : ParseSwitchValue(name, inline);
                    if (name == "Stats") o.Stats = v; else o.Demo = v;
                    continue;
                }

                string value = inline;
                if (value == null) {
                    if (i + 1 >= args.Length)
                        throw new UsageException("参数 -" + name + " 缺少取值");
                    value = args[++i];
                }
                value = value.Trim();

                switch (name) {
                    case "FontSize":     o.FontSize = ParseInt(name, value); break;
                    case "Speed":        o.Speed = ParseDouble(name, value); break;
                    case "MaxItems":     o.MaxItems = ParseInt(name, value); break;
                    case "Opacity":      o.Opacity = ParseDouble(name, value); break;
                    case "Margin":       o.Margin = ParseInt(name, value); break;
                    case "Region":       o.Region = ParseEnum(name, value, RegionValues); break;
                    case "Feed":         o.Feed = value; break;
                    case "DemoInterval": o.DemoInterval = ParseInt(name, value); break;
                    case "Renderer":     o.Renderer = ParseEnum(name, value, RendererValues); break;
                    case "Adapter":      o.Adapter = ParseEnum(name, value, AdapterValues); break;
                    default:             throw new UsageException("未知参数 '-" + body + "'");
                }
            }
            return o;
        }

        // 与 PowerShell 参数绑定一致：先精确匹配（大小写不敏感），再允许唯一前缀缩写；歧义/未知都报错
        static string ResolveName(string input)
        {
            for (int i = 0; i < ParamNames.Length; i++)
                if (string.Equals(ParamNames[i], input, StringComparison.OrdinalIgnoreCase)) return ParamNames[i];

            List<string> matches = new List<string>();
            for (int i = 0; i < ParamNames.Length; i++)
                if (ParamNames[i].StartsWith(input, StringComparison.OrdinalIgnoreCase)) matches.Add(ParamNames[i]);

            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
                throw new UsageException("参数 '-" + input + "' 有歧义，可能是: -" + string.Join(", -", matches.ToArray()));
            throw new UsageException("未知参数 '-" + input + "'（支持: -" + string.Join(", -", ParamNames) + "）");
        }

        static bool ParseSwitchValue(string name, string raw)
        {
            string s = raw.Trim().ToLowerInvariant();
            if (s == "true" || s == "$true" || s == "1" || s == "yes" || s == "on") return true;
            if (s == "false" || s == "$false" || s == "0" || s == "no" || s == "off") return false;
            throw new UsageException("开关 -" + name + " 的取值 '" + raw + "' 无效（应为 true/false 或 $true/$false）");
        }

        static int ParseInt(string name, string raw)
        {
            int v;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                throw new UsageException("参数 -" + name + " 的取值 '" + raw + "' 不是有效整数");
            return v;
        }

        static double ParseDouble(string name, string raw)
        {
            double v;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                || double.IsNaN(v) || double.IsInfinity(v))
                throw new UsageException("参数 -" + name + " 的取值 '" + raw + "' 不是有效数字");
            return v;
        }

        // 枚举值统一转小写规范形式再传给渲染器：ps1 的 ValidateSet 本身大小写不敏感，
        // 但两个 .cs 内部按小写比较（如 region == "half"），这里归一化后 -Region HALF 才能真正生效
        static string ParseEnum(string name, string raw, string[] allowed)
        {
            string s = raw.ToLowerInvariant();
            for (int i = 0; i < allowed.Length; i++)
                if (s == allowed[i]) return allowed[i];
            throw new UsageException("参数 -" + name + " 的取值 '" + raw + "' 无效（可选: " + string.Join(", ", allowed) + "）");
        }

        // ---------------- 路径 ----------------
        static string GetExeDir()
        {
            // AppDomain.BaseDirectory = exe 所在目录（带结尾分隔符）
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(dir)) {
                try { dir = Path.GetDirectoryName(typeof(Program).Assembly.Location); } catch { dir = null; }
            }
            if (string.IsNullOrEmpty(dir)) dir = ".";
            return TrimEndSeparators(Path.GetFullPath(dir));
        }

        static string TrimEndSeparators(string path)
        {
            string p = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (p.Length == 2 && p[1] == ':') p += Path.DirectorySeparatorChar;   // "C:" → "C:\"
            if (p.Length == 0) p = Path.DirectorySeparatorChar.ToString();
            return p;
        }

        // root = exe 所在目录的父目录：bin\danmaku-overlay.exe → 项目根（与 ps1 的 Split-Path -Parent $PSScriptRoot 对应）
        static string GetRoot()
        {
            string exeDir = GetExeDir();
            string parent = Path.GetDirectoryName(exeDir);
            if (string.IsNullOrEmpty(parent)) parent = exeDir;
            return TrimEndSeparators(Path.GetFullPath(parent));
        }

        static void ResolvePaths(Options o, out string feed, out string statsFile, out string cfgFile)
        {
            string root = GetRoot();
            string raw;
            if (string.IsNullOrWhiteSpace(o.Feed)) {
                raw = Path.Combine(Path.Combine(root, "runtime"), "danmaku.jsonl");
            } else if (Path.IsPathRooted(o.Feed)) {
                raw = o.Feed;   // 绝对路径直接用
            } else {
                raw = Path.Combine(root, o.Feed);   // 相对路径按项目根解析
            }
            feed = Path.GetFullPath(raw);

            // 统计 / 配置文件跟 feed 同目录：隔离实例（runtime/test-xxx）不会覆盖生产实例的 overlay-stats.json / overlay-config.json
            string runtimeDir = Path.GetDirectoryName(feed);
            if (string.IsNullOrWhiteSpace(runtimeDir))
                runtimeDir = Path.Combine(root, "runtime");
            statsFile = Path.GetFullPath(Path.Combine(runtimeDir, "overlay-stats.json"));
            cfgFile = Path.GetFullPath(Path.Combine(runtimeDir, "overlay-config.json"));
        }
    }
}
