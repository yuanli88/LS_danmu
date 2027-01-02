// Program.cs - 控制中心 WebView2 微型壳入口：参数解析、单实例互斥、启动主窗口。
//
// 命令行参数（大小写不敏感，--name value 与 --name=value 都接受）：
//   --url <地址>          默认 http://127.0.0.1:8787/
//   --udf <目录>          WebView2 用户数据目录，默认 %TEMP%\danmaku-control-center
//   --prefs <文件>        外观 + 窗口几何 JSON，默认 <项目根>\runtime\control-center-prefs.json
//   --selftest            自动验收模式：加载完页面后把探测结果写到 --result 指定的文件再正常关窗
//   --result <json>       selftest 结果输出路径（WinExe 没有 stdout，只能写文件）
//   --seconds <n>         selftest 加载完成后等待的秒数（默认 1）
//   --selftest-reload     selftest 扩展：先刷新一次页面（验证「刷新不退出」）再探测
//   --selftest-eval <js>  selftest 扩展：页面加载后先在页面上下文执行一段脚本（自动化验收用，例如切换主题）
//   说明：--selftest-* 只在 --selftest 模式下生效，普通启动忽略。
//
// 退出码：0 正常（含「已有实例在跑」直接退出、缺 WebView2 Runtime 回退默认浏览器）；
//         1 未捕获异常（详情写 %TEMP%\control-center-error.log）。

using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DanmakuControlCenter
{
    /// <summary>命令行参数。</summary>
    internal sealed class ShellOptions
    {
        public string Url = "http://127.0.0.1:8787/";
        public string Udf = "";
        public string Prefs = "";
        public bool SelfTest = false;
        public string Result = "";
        public int Seconds = 1;
        public bool SelfTestReload = false;
        public string SelfTestEval = "";

        public static ShellOptions Parse(string[] args)
        {
            var o = new ShellOptions();
            if (args == null) return o;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                string key = a, inlineVal = null;
                int eq = a.IndexOf('=');
                if (a.StartsWith("--", StringComparison.Ordinal) && eq > 0)
                {
                    key = a.Substring(0, eq);
                    inlineVal = a.Substring(eq + 1);
                }
                switch (key.ToLowerInvariant())
                {
                    case "--url": o.Url = inlineVal ?? NextValue(args, ref i, o.Url); break;
                    case "--udf": o.Udf = inlineVal ?? NextValue(args, ref i, o.Udf); break;
                    case "--prefs": o.Prefs = inlineVal ?? NextValue(args, ref i, o.Prefs); break;
                    case "--result": o.Result = inlineVal ?? NextValue(args, ref i, o.Result); break;
                    case "--seconds":
                    {
                        int n;
                        string v = inlineVal ?? NextValue(args, ref i, "");
                        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) o.Seconds = Math.Max(0, Math.Min(120, n));
                        break;
                    }
                    case "--selftest": o.SelfTest = true; break;
                    case "--selftest-reload": o.SelfTestReload = true; break;
                    case "--selftest-eval": o.SelfTestEval = inlineVal ?? NextValue(args, ref i, o.SelfTestEval); break;
                }
            }
            return o;
        }

        static string NextValue(string[] args, ref int i, string fallback)
        {
            if (i + 1 < args.Length)
            {
                string next = args[i + 1] ?? "";
                if (!next.StartsWith("--", StringComparison.Ordinal)) { i++; return next; }
            }
            return fallback;
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            ShellOptions opt;
            try { opt = ShellOptions.Parse(args); }
            catch { opt = new ShellOptions(); }

            // 单实例：已有壳在跑就直接退出 0（不弹第二个窗口、不弹错误框）。
            // 必须在「清空 UDF」之前拿锁，否则第二个实例会把第一个实例正在用的 UDF 删掉。
            bool createdNew = false;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(true, @"Local\DanmakuControlCenter", out createdNew);
            }
            catch
            {
                createdNew = true; // 互斥体本身创建失败时不要拦住正常启动
            }
            if (!createdNew)
            {
                try { if (mutex != null) mutex.Dispose(); } catch { }
                return 0;
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(opt));
                return 0;
            }
            catch (Exception ex)
            {
                // WinExe 没有控制台，未捕获异常写到 %TEMP% 方便排查
                try
                {
                    string log = Path.Combine(Path.GetTempPath(), "control-center-error.log");
                    File.AppendAllText(log,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " 未捕获异常：" + ex + "\r\n");
                }
                catch { }
                return 1;
            }
            finally
            {
                try { if (createdNew && mutex != null) mutex.ReleaseMutex(); } catch { }
                try { if (mutex != null) mutex.Dispose(); } catch { }
            }
        }
    }
}
