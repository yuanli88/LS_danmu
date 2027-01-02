// MainForm.cs - 控制中心 WebView2 微型壳主窗口。
//
// 职责：
//   1. 窗口：PerMonitorV2 DPI（app.manifest 声明）、默认 1180×840 逻辑像素、最小 900×620、居中；
//      几何（位置/尺寸/最大化）存到 --prefs JSON，恢复前做可见性校验。标题栏跟随启动时的主题（DWM，加分项）。
//   2. WebView2：独立 UDF（启动前清空、正常退出删除）；AdditionalBrowserArguments 压运行期峰值；
//      关 DevTools/状态栏/缩放控制，保留 F5 与 Ctrl+C；外链交给系统默认浏览器；剪贴板权限只放行本机来源；
//      标题同步；导航失败重试 3 次（800ms）后显示本地提示并每 1.5 秒持续重试；缺 Runtime 回退默认浏览器。
//   3. 外观：启动时在页面脚本之前把 prefs 里的 theme/shade/accent 写进 localStorage（防闪）；
//      关窗前用 ExecuteScriptAsync 读回三键，和几何一起原子写入 prefs。
//   4. 关窗联动：FormClosing 先拦下关闭、捕获窗口几何并立刻 Hide()（避免收尾期间窗口留在屏幕上
//      只剩深色底 ≈1 秒「黑屏」），再在后台读回外观 → 调页面 requestFullShutdown()（失败退化 sendBeacon）→
//      等 250ms → Dispose → 写 prefs → 删 UDF（重试 3 次、间隔 300ms）→ 关闭；
//      后台每 0.9 秒 GET /api/state（超时 0.8s），连续 3 次失败自动 Close()（控制端没了壳不变成僵尸窗口）。
//   5. --selftest：加载完后在页面上下文探测并把结果写到 --result JSON 文件，再走正常关窗流程。

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DanmakuControlCenter
{
    /// <summary>--prefs JSON：外观三键 + 窗口几何。手写读写，不引第三方 JSON 库。</summary>
    internal sealed class Prefs
    {
        static readonly string[] Shades = { "black", "gray", "pure" };
        static readonly string[] Accents = { "cyan", "blue", "indigo", "purple", "pink", "red", "amber", "green", "teal", "graphite" };

        public string Theme = "dark";
        public string Shade = "black";
        public string Accent = "cyan";
        public int X;
        public int Y;
        public int W;
        public int H;
        public bool Max;
        public bool HasGeometry;

        public static string NormTheme(string v) { return v == "light" ? "light" : "dark"; }
        public static string NormShade(string v) { return Array.IndexOf(Shades, v) >= 0 ? v : "black"; }
        public static string NormAccent(string v) { return Array.IndexOf(Accents, v) >= 0 ? v : "cyan"; }

        static string ExtractString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        static string ExtractNumber(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        static bool ExtractBool(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)");
            return m.Success && m.Groups[1].Value == "true";
        }

        public static Prefs Load(string path)
        {
            var p = new Prefs();
            try
            {
                if (!File.Exists(path)) return p;
                string text = File.ReadAllText(path, Encoding.UTF8);
                string s = ExtractString(text, "theme"); if (s != null) p.Theme = NormTheme(s);
                s = ExtractString(text, "shade"); if (s != null) p.Shade = NormShade(s);
                s = ExtractString(text, "accent"); if (s != null) p.Accent = NormAccent(s);
                int n;
                bool hasX = false, hasY = false, hasW = false, hasH = false;
                s = ExtractNumber(text, "x"); if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) { p.X = n; hasX = true; }
                s = ExtractNumber(text, "y"); if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) { p.Y = n; hasY = true; }
                s = ExtractNumber(text, "w"); if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) { p.W = n; hasW = true; }
                s = ExtractNumber(text, "h"); if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) { p.H = n; hasH = true; }
                p.Max = ExtractBool(text, "max");
                p.HasGeometry = hasX && hasY && hasW && hasH && p.W > 0 && p.H > 0;
            }
            catch
            {
                // 坏文件按默认值走，不拦住启动
                p = new Prefs();
            }
            return p;
        }

        /// <summary>原子写入：先写同目录 .tmp，再 Replace（目标不存在时退化为 Move）。</summary>
        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"theme\": \"").Append(NormTheme(Theme)).Append("\",\n");
            sb.Append("  \"shade\": \"").Append(NormShade(Shade)).Append("\",\n");
            sb.Append("  \"accent\": \"").Append(NormAccent(Accent)).Append("\",\n");
            sb.Append("  \"x\": ").Append(X.ToString(ci)).Append(",\n");
            sb.Append("  \"y\": ").Append(Y.ToString(ci)).Append(",\n");
            sb.Append("  \"w\": ").Append(W.ToString(ci)).Append(",\n");
            sb.Append("  \"h\": ").Append(H.ToString(ci)).Append(",\n");
            sb.Append("  \"max\": ").Append(Max ? "true" : "false").Append("\n");
            sb.Append("}\n");
            string json = sb.ToString();

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); return; }
                catch { /* 个别文件系统不支持 Replace，走下面回退 */ }
            }
            try
            {
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }

        /// <summary>把页面 ExecuteScriptAsync 返回的 {theme,shade,accent} 合并进当前值（null/非法值保留原值）。</summary>
        public static void ApplyAppearanceJson(string json, Prefs p)
        {
            if (string.IsNullOrEmpty(json) || p == null) return;
            string t = ExtractString(json, "theme");
            if (t == "light" || t == "dark") p.Theme = t;
            string s = ExtractString(json, "shade");
            if (s != null && Array.IndexOf(Shades, s) >= 0) p.Shade = s;
            string a = ExtractString(json, "accent");
            if (a != null && Array.IndexOf(Accents, a) >= 0) p.Accent = a;
        }
    }

    internal sealed class MainForm : Form
    {
        const string DefaultTitle = "弹幕控制中心";
        const string DefaultUrl = "http://127.0.0.1:8787/";
        // 正常参数：压运行期 TEMP 峰值（不下载组件、不后台联网、磁盘缓存压到 1 字节、不落 GPU 着色器缓存）
        const string BrowserArgs = "--disable-component-update --disable-background-networking --disk-cache-size=1 --disable-gpu-shader-disk-cache";
        // 降级参数：Chromium 沙箱在部分受限环境（被外层作业对象/安全软件包裹）里启动即崩，
        // 首次初始化检测到浏览器进程提前退出时，自动换成这组参数重建一次（正常桌面不会走到）
        const string FallbackBrowserArgs = BrowserArgs + " --no-sandbox";

        static readonly string ReadAppearanceJs =
            "(function(){function g(k){try{return localStorage.getItem(k);}catch(e){return null;}}" +
            "return {theme:g('dyget-theme'),shade:g('dyget-shade'),accent:g('dyget-accent')};})()";

        // 页面自带 requestFullShutdown() 会带 sessionStorage token 发 sendBeacon('/api/shutdown-all')；
        // 页面上没这个函数时（本地提示页等）退化为裸 sendBeacon。
        static readonly string ShutdownJs =
            "(function(){try{if(typeof requestFullShutdown==='function'){requestFullShutdown();return 'fn';}}catch(e){}" +
            "try{navigator.sendBeacon('/api/shutdown-all',new Blob([JSON.stringify({token:'page-'+Math.random()}),{type:'application/json'}]));return 'beacon';}catch(e){}return 'none';})()";

        static readonly string ProbeStateJs =
            "window.__ccProbe=null;fetch('/api/state').then(function(r){window.__ccProbe=r.status;}).catch(function(){window.__ccProbe=-1;});true";

        static readonly string CollectJs =
            "(function(){function g(k){try{return localStorage.getItem(k)||'';}catch(e){return '';}}" +
            "var h=document.documentElement;return {title:document.title,theme:h.getAttribute('data-theme'),shade:h.getAttribute('data-shade'),accent:h.getAttribute('data-accent')," +
            "lsTheme:g('dyget-theme'),lsShade:g('dyget-shade'),lsAccent:g('dyget-accent')," +
            "stateStatus:typeof window.__ccProbe==='number'?window.__ccProbe:null,hasShutdownFn:typeof requestFullShutdown==='function'," +
            "ready:document.readyState,href:location.href,innerWidth:window.innerWidth,innerHeight:window.innerHeight,dpr:window.devicePixelRatio," +
            "toastText:(document.getElementById('toast-msg')||{}).textContent||'',toastClass:(document.getElementById('toast')||{}).className||''," +
            "confirmMsg:window.__ccConfirmMsg||null,copyResult:window.__ccCopy||null,quitting:!!window._quitting};})()";

        // ---------------- 状态 ----------------
        readonly ShellOptions _opt;
        readonly string _root;
        readonly string _url;
        readonly string _origin;
        readonly string _udfBase;          // 命令行给的 UDF（默认 %TEMP%\danmaku-control-center）
        string _udf;                        // 实际使用的 UDF（清不掉时换成带 -pid 后缀的新目录）
        readonly string _prefsPath;
        Prefs _prefs;
        readonly float _scale;
        readonly bool _startMaximized;

        WebView2 _web;
        System.Windows.Forms.Timer _recoveryTimer;
        System.Windows.Forms.Timer _selftestTimeoutTimer;
        HttpClient _http;
        CancellationTokenSource _pollCts;

        volatile bool _closing;        // 已进入关窗流程
        volatile bool _finished;       // 关窗流程已收尾，可以真正 Close
        Rectangle _closeBounds;        // 关窗开始时捕获的还原几何（Hide 之后 Bounds/WindowState 不可靠）
        bool _closeMax;                // 关窗开始时是否最大化
        bool _geometryCaptured;
        bool _fallback;                // 缺 Runtime，已回退默认浏览器，不走关窗联动
        bool _hintShown;               // 正在显示本地提示页
        bool _currentNavIsHint;        // 当前这次导航是本地提示页（不是控制端）
        bool _loadedOnce;

        volatile bool _selftest;
        bool _selftestReload;
        bool _selftestReloadDone;
        bool _selftestStarted;
        bool _selftestDone;
        bool _selftestResultWritten;
        int _loadMs = -1;

        int _navRetries;
        readonly DateTime _startedAt;
        readonly string _logPath;   // 仅 --selftest 时启用（写到 <result>.log），平常不留日志
        TaskCompletionSource<bool> _abortTcs;   // 初始化阶段浏览器提前退出时用它打断等待
        int _initAttempt;                       // 0 = 正常参数，1 = 降级参数
        bool _initReady;                        // 本次初始化已走到 Navigate

        // ---------------- 构造 ----------------
        public MainForm(ShellOptions opt)
        {
            _opt = opt ?? new ShellOptions();
            _startedAt = DateTime.UtcNow;
            _selftest = _opt.SelfTest;
            _selftestReload = _opt.SelfTestReload;

            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _root = FindProjectRoot(exeDir);

            _url = string.IsNullOrWhiteSpace(_opt.Url) ? DefaultUrl : _opt.Url.Trim();
            if (!_url.Contains("://")) _url = "http://" + _url;
            _origin = GetOrigin(_url);

            _udfBase = string.IsNullOrWhiteSpace(_opt.Udf)
                ? Path.Combine(Path.GetTempPath(), "danmaku-control-center")
                : Path.GetFullPath(_opt.Udf.Trim());
            _udf = _udfBase;

            _prefsPath = string.IsNullOrWhiteSpace(_opt.Prefs)
                ? Path.Combine(_root, "runtime", "control-center-prefs.json")
                : Path.GetFullPath(_opt.Prefs.Trim());

            _prefs = Prefs.Load(_prefsPath);
            _scale = GetSystemScale();
            if (_opt.SelfTest && !string.IsNullOrWhiteSpace(_opt.Result))
            {
                try { _logPath = Path.GetFullPath(_opt.Result.Trim()) + ".log"; } catch { _logPath = null; }
            }
            Log("构造：url=" + _url + " udf=" + _udf + " prefs=" + _prefsPath + " selftest=" + _selftest);

            Text = DefaultTitle;
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Color bg = _prefs.Theme == "light" ? Color.FromArgb(0xF3, 0xF3, 0xF3) : Color.FromArgb(0x10, 0x10, 0x12);
            BackColor = bg;

            int minW = (int)Math.Round(900 * _scale), minH = (int)Math.Round(620 * _scale);
            MinimumSize = new Size(minW, minH);
            int defW = (int)Math.Round(1180 * _scale), defH = (int)Math.Round(840 * _scale);

            // 几何恢复：至少有一部分落在任一显示器工作区内才用，否则回到居中默认尺寸
            bool restored = false;
            if (_prefs.HasGeometry)
            {
                int w = Math.Max(minW, _prefs.W);
                int h = Math.Max(minH, _prefs.H);
                var rect = new Rectangle(_prefs.X, _prefs.Y, w, h);
                if (IsVisibleOnAnyScreen(rect))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = rect;
                    _startMaximized = _prefs.Max;
                    restored = true;
                }
            }
            if (!restored)
            {
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size(defW, defH);
            }

            _web = new WebView2();
            _web.Dock = DockStyle.Fill;
            try { _web.DefaultBackgroundColor = bg; } catch { }
            Controls.Add(_web);
        }

        // ---------------- 路径与小工具 ----------------
        static string FindProjectRoot(string exeDir)
        {
            try
            {
                var d = new DirectoryInfo(exeDir);
                for (int i = 0; i < 6 && d != null; i++)
                {
                    if (File.Exists(Path.Combine(d.FullName, "app", "control.html"))) return d.FullName;
                    d = d.Parent;
                }
                var parent = Directory.GetParent(exeDir);
                if (parent != null) return parent.FullName;
            }
            catch { }
            return exeDir;
        }

        static string GetOrigin(string url)
        {
            try { return new Uri(url).GetLeftPart(UriPartial.Authority); }
            catch { return DefaultUrl.Substring(0, DefaultUrl.Length - 1); }
        }

        static string GetHostPort(string url)
        {
            try
            {
                var u = new Uri(url);
                return u.IsDefaultPort ? u.Host : (u.Host + ":" + u.Port.ToString(CultureInfo.InvariantCulture));
            }
            catch { return "127.0.0.1:8787"; }
        }

        static float GetSystemScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float s = g.DpiX / 96f;
                    if (s < 1f) s = 1f;
                    if (s > 4f) s = 4f;
                    return s;
                }
            }
            catch { return 1f; }
        }

        static bool IsVisibleOnAnyScreen(Rectangle r)
        {
            try
            {
                foreach (var s in Screen.AllScreens)
                {
                    var inter = Rectangle.Intersect(s.WorkingArea, r);
                    if (inter.Width >= 120 && inter.Height >= 60) return true;
                }
            }
            catch { }
            return false;
        }

        static string JsString(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '<': sb.Append("\\u003c"); break;   // 防止提前闭合 </script>
                    case '>': sb.Append("\\u003e"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append("\"").ToString();
        }

        static string HtmlEscape(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        static string JsonString(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append("\"").ToString();
        }

        void Log(string msg)
        {
            try
            {
                if (string.IsNullOrEmpty(_logPath)) return;
                File.AppendAllText(_logPath, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + msg + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        static void WriteErrorLog(string msg)
        {
            try
            {
                string log = Path.Combine(Path.GetTempPath(), "control-center-error.log");
                File.AppendAllText(log, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + msg + "\r\n");
            }
            catch { }
        }

        static string BuildInjectScript(Prefs p)
        {
            return "(function(){try{localStorage.setItem('dyget-theme'," + JsString(Prefs.NormTheme(p.Theme)) +
                   ");localStorage.setItem('dyget-shade'," + JsString(Prefs.NormShade(p.Shade)) +
                   ");localStorage.setItem('dyget-accent'," + JsString(Prefs.NormAccent(p.Accent)) + ");}catch(e){}})();";
        }

        // ---------------- 生命周期 ----------------
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBarTheme();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_startMaximized && WindowState != FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
            ApplyTitleBarTheme();
            if (_selftest)
            {
                _selftestTimeoutTimer = new System.Windows.Forms.Timer { Interval = 30000 };
                _selftestTimeoutTimer.Tick += (s, args) =>
                {
                    if (_selftestDone || _selftestResultWritten) { _selftestTimeoutTimer.Stop(); return; }
                    _selftestTimeoutTimer.Stop();
                    WriteSelfTestResult(false, null, "等待页面加载超时（30 秒）");
                    if (!_closing && !_finished && !_fallback) Close();
                };
                _selftestTimeoutTimer.Start();
            }
            _ = InitWebViewAsync();
        }

        async Task InitWebViewAsync()
        {
            // 两次尝试：0 = 正常参数（沙箱 + GPU 加速）；1 = 启动期浏览器进程崩溃时降级（--no-sandbox --disable-gpu）。
            // 正常桌面双击走 0；被外层受限环境包裹或显卡驱动异常时自动退到 1，避免开不出窗口。
            for (int attempt = 0; attempt < 2 && !_closing && !_finished && !_fallback; attempt++)
            {
                _initAttempt = attempt;
                _initReady = false;
                _abortTcs = new TaskCompletionSource<bool>();
                try
                {
                    // 启动前先尝试清空 UDF（清不掉就换带 -pid 后缀的新目录，残留留给下次启动清）
                    _udf = await PrepareUdfAsync(_udfBase);
                    string args = attempt == 0 ? BrowserArgs : FallbackBrowserArgs;
                    Log("初始化尝试 " + attempt + "：UDF=" + _udf + " args=" + args);

                    // 运行时缺失时这里抛 WebView2RuntimeNotFoundException
                    string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
                    Log("Runtime=" + ver);

                    var envOpts = new CoreWebView2EnvironmentOptions(args);
                    var env = await AwaitInitAsync(CoreWebView2Environment.CreateAsync(null, _udf, envOpts), 8000);
                    Log("环境已创建");
                    await AwaitInitAsync(_web.EnsureCoreWebView2Async(env), 8000);
                    Log("EnsureCoreWebView2Async 完成");
                    if (_closing || _finished) return;

                    var core = _web.CoreWebView2;
                    var st = core.Settings;
                    st.AreDevToolsEnabled = false;
                    st.IsStatusBarEnabled = false;
                    st.IsZoomControlEnabled = false;
                    // AreDefaultContextMenusEnabled / AreBrowserAcceleratorKeysEnabled 保持默认 true：
                    // 面板要右键复制 + Ctrl+C，F5 刷新也靠浏览器快捷键（刷新不退出）。
                    st.IsSwipeNavigationEnabled = false;

                    core.NewWindowRequested += OnNewWindowRequested;
                    core.PermissionRequested += OnPermissionRequested;
                    core.DocumentTitleChanged += OnDocumentTitleChanged;
                    core.NavigationCompleted += OnNavigationCompleted;
                    core.ProcessFailed += OnProcessFailed;
                    core.NavigationStarting += (s, ne) => Log("NavigationStarting: " + ne.Uri);

                    // 在页面任何脚本运行前把上次的外观偏好写进 localStorage，防闪默认色
                    await AwaitInitAsync(core.AddScriptToExecuteOnDocumentCreatedAsync(BuildInjectScript(_prefs)), 5000);
                    Log("偏好脚本已注入，开始导航");
                    if (_closing || _finished) return;

                    _initReady = true;
                    core.Navigate(_url);
                    Log("Navigate 已调用");
                    return;
                }
                catch (WebView2RuntimeNotFoundException ex)
                {
                    WriteErrorLog("未安装 WebView2 Runtime，回退系统默认浏览器：" + ex.Message);
                    FallbackToDefaultBrowser("缺少 WebView2 Runtime");
                    return;
                }
                catch (Exception ex)
                {
                    Log("初始化尝试 " + attempt + " 失败：" + ex.Message);
                    if (attempt == 0 && !_closing && !_finished)
                    {
                        // 第一次失败：重建控件，换成降级参数再试一次
                        await RecreateWebViewAsync();
                        continue;
                    }
                    WriteErrorLog("初始化 WebView2 失败，回退系统默认浏览器：" + ex);
                    FallbackToDefaultBrowser(ex.Message);
                    return;
                }
            }
        }

        async Task RecreateWebViewAsync()
        {
            try { if (_web != null) { Controls.Remove(_web); _web.Dispose(); } } catch { }
            await Task.Delay(300);
            var web = new WebView2();
            web.Dock = DockStyle.Fill;
            try { web.DefaultBackgroundColor = BackColor; } catch { }
            _web = web;
            Controls.Add(web);
            try { web.BringToFront(); } catch { }
        }

        void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            Log("ProcessFailed: " + e.ProcessFailedKind);
            // 正常桌面不会走到这里；页面加载前浏览器/子进程就退出（沙箱被外层环境挡掉等）→ 立刻中止本次初始化去降级重试
            if (_initAttempt == 0 && !_initReady && !_closing && !_finished && !_fallback && _abortTcs != null)
            {
                _abortTcs.TrySetResult(true);
            }
        }

        // 等初始化步骤；浏览器提前退出（_abortTcs）或超时都按失败处理，由外层换降级参数重试
        async Task<T> AwaitInitAsync<T>(Task<T> task, int timeoutMs)
        {
            var abort = _abortTcs.Task;
            var done = await Task.WhenAny(task, abort, Task.Delay(timeoutMs));
            if (done == task) return await task;
            _ = task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new InvalidOperationException(done == abort ? "浏览器进程提前退出" : "初始化等待超时");
        }

        async Task AwaitInitAsync(Task task, int timeoutMs)
        {
            var abort = _abortTcs.Task;
            var done = await Task.WhenAny(task, abort, Task.Delay(timeoutMs));
            if (done == task) { await task; return; }
            _ = task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new InvalidOperationException(done == abort ? "浏览器进程提前退出" : "初始化等待超时");
        }

        async Task<string> PrepareUdfAsync(string baseDir)
        {
            string udf = baseDir;
            try
            {
                // 顺手清掉以前「清不掉换后缀」留下的旧目录（单实例，不会误删别人的）
                try
                {
                    string parent = Path.GetDirectoryName(baseDir);
                    string name = Path.GetFileName(baseDir);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    {
                        foreach (var d in Directory.GetDirectories(parent, name + "-*"))
                        {
                            try { Directory.Delete(d, true); } catch { }
                        }
                    }
                }
                catch { }

                if (Directory.Exists(udf))
                {
                    bool cleared = false;
                    // 上一轮的浏览器进程可能刚退出、文件锁还没放：多试几次再考虑换后缀目录
                    for (int i = 0; i < 6 && !cleared; i++)
                    {
                        try { Directory.Delete(udf, true); cleared = !Directory.Exists(udf); }
                        catch { }
                        if (!cleared) await Task.Delay(250);
                    }
                    if (!cleared)
                    {
                        // 旧目录仍被占用（比如上次崩溃残留的子进程）：换一个带 -pid 的新目录
                        string alt = baseDir + "-" + System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
                        try { if (Directory.Exists(alt)) Directory.Delete(alt, true); } catch { }
                        udf = alt;
                    }
                }
            }
            catch { }
            return udf;
        }

        // ---------------- WebView2 事件 ----------------
        void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            // 页面本身没有外链；以后若加了，一律交给系统默认浏览器，不在壳里弹孤立窗
            e.Handled = true;
            OpenExternal(e.Uri);
        }

        static void OpenExternal(string url)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                var u = new Uri(url);
                if (u.Scheme != "http" && u.Scheme != "https") return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        void OnPermissionRequested(object sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            bool allow = false;
            try
            {
                // 本版本 WebView2 的权限枚举只有 ClipboardRead（写剪贴板在用户手势下默认放行，不走该事件）
                if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
                {
                    var u = new Uri(e.Uri);
                    allow = u.Host == "127.0.0.1" || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { allow = false; }
            e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        }

        void OnDocumentTitleChanged(object sender, object e)
        {
            try
            {
                string t = _web.CoreWebView2.DocumentTitle;
                if (!string.IsNullOrEmpty(t)) Text = t;
            }
            catch { }
        }

        void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_closing || _finished) return;
            Log("NavigationCompleted: success=" + e.IsSuccess + " status=" + e.WebErrorStatus + " isHint=" + _currentNavIsHint);
            if (e.IsSuccess)
            {
                if (_currentNavIsHint) return; // 本地提示页自己加载完成，不算恢复
                _hintShown = false;
                _currentNavIsHint = false;
                _navRetries = 0;
                StopRecoveryTimer();
                if (!_loadedOnce)
                {
                    _loadedOnce = true;
                    _loadMs = (int)(DateTime.UtcNow - _startedAt).TotalMilliseconds;
                    // 页面第一次真正加载成功后才开始探控制端存活：启动时控制端还没起来的话，
                    // 交给导航重试 + 本地提示页的 1.5 秒恢复定时器等它，不要 3 次失败就把窗关掉
                    StartPolling();
                }
                OnPageReady();
                return;
            }

            // 导航失败
            if (_hintShown) return; // 提示页 + 恢复定时器阶段：失败由定时器继续重试
            if (_navRetries < 3)
            {
                _navRetries++;
                _ = RetryNavigateAsync();
            }
            else
            {
                ShowLocalHint();
            }
        }

        async Task RetryNavigateAsync()
        {
            try
            {
                await Task.Delay(800);
                if (_closing || _finished || _fallback || _hintShown) return;
                if (_web == null || _web.CoreWebView2 == null) return;
                _currentNavIsHint = false;
                _web.CoreWebView2.Navigate(_url);
            }
            catch { }
        }

        void ShowLocalHint()
        {
            if (_closing || _finished) return;
            _hintShown = true;
            string text = "控制端未启动或连接失败：" + GetHostPort(_url);
            string html = "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>" + DefaultTitle + "</title>" +
                          "<style>html,body{height:100%;margin:0;background:#101012;color:#cdd0d5;" +
                          "font-family:'Microsoft YaHei UI','Segoe UI',sans-serif;}body{display:flex;align-items:center;justify-content:center;}" +
                          "div{font-size:15px;letter-spacing:.02em;}</style></head><body><div>" + HtmlEscape(text) + "</div></body></html>";
            try
            {
                _currentNavIsHint = true;
                _web.NavigateToString(html);
            }
            catch { }
            StartRecoveryTimer();
        }

        void StartRecoveryTimer()
        {
            if (_recoveryTimer == null)
            {
                _recoveryTimer = new System.Windows.Forms.Timer { Interval = 1500 };
                _recoveryTimer.Tick += (s, e) =>
                {
                    if (_closing || _finished)
                    {
                        _recoveryTimer.Stop();
                        return;
                    }
                    try
                    {
                        if (_web != null && _web.CoreWebView2 != null)
                        {
                            _currentNavIsHint = false;
                            _web.CoreWebView2.Navigate(_url);
                        }
                    }
                    catch { }
                };
            }
            _recoveryTimer.Start();
        }

        void StopRecoveryTimer()
        {
            try { if (_recoveryTimer != null) _recoveryTimer.Stop(); } catch { }
        }

        // ---------------- 控制端存活轮询 ----------------
        // 控制端存活轮询的节拍与超时。
        // 施工单建议 1.5 秒一次 / 超时 2 秒；实测本机（受限环境）对已关闭的回环端口发起连接，
        // 系统要约 2 秒才回「积极拒绝」，串行等会拖到 ~10 秒。这里改成固定 0.9 秒一拍、
        // 每次独立计时（超时 0.8 秒、允许相邻几拍重叠），连续 3 次失败关窗：
        // 实测控制端被杀后 3.5~4.6 秒内壳退出（含关窗收尾），满足验收「3~5 秒、不能误关」的要求。
        // 本机 /api/state 正常响应在几十毫秒内，0.8 秒超时 + 连续 3 次（约 2.6 秒无响应才触发）不会误杀活着的控制端。
        const int PollIntervalMs = 900;
        const int PollTimeoutMs = 800;

        void StartPolling()
        {
            try
            {
                var handler = new HttpClientHandler { UseProxy = false };
                _http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(PollTimeoutMs) };
            }
            catch { _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(PollTimeoutMs) }; }
            _pollCts = new CancellationTokenSource();
            CancellationToken token = _pollCts.Token;
            string stateUrl = _origin + "/api/state";

            // 固定节拍探 /api/state；每次探测独立跑，成功清零失败计数，连续 3 次失败才关窗
            // （避免控制端刚好在重启时误关）。失败计数用 Interlocked 保护，多拍重叠也不会乱。
            _ = Task.Run(async () =>
            {
                int fails = 0;
                while (!token.IsCancellationRequested)
                {
                    try { await Task.Delay(PollIntervalMs, token).ConfigureAwait(false); }
                    catch { break; }
                    if (token.IsCancellationRequested || _closing || _finished || _fallback) break;

                    _ = Task.Run(async () =>
                    {
                        bool ok = false;
                        try
                        {
                            using (var resp = await _http.GetAsync(stateUrl, token).ConfigureAwait(false))
                            {
                                ok = resp.IsSuccessStatusCode;
                            }
                        }
                        catch { ok = false; }

                        if (token.IsCancellationRequested || _closing || _finished || _fallback) return;
                        if (ok)
                        {
                            Interlocked.Exchange(ref fails, 0);
                            return;
                        }
                        int n = Interlocked.Increment(ref fails);
                        if (n >= 3)
                        {
                            RunOnUi(() =>
                            {
                                if (!_closing && !_finished && !_fallback) Close();
                            });
                        }
                    }, token);
                }
            });
        }

        void StopPolling()
        {
            try { if (_pollCts != null) _pollCts.Cancel(); } catch { }
        }

        void RunOnUi(Action a)
        {
            try
            {
                if (IsDisposed) return;
                if (IsHandleCreated && InvokeRequired) BeginInvoke(a);
                else a();
            }
            catch { }
        }

        // ---------------- selftest ----------------
        void OnPageReady()
        {
            if (!_selftest) return;
            if (_selftestReload && !_selftestReloadDone)
            {
                _selftestReloadDone = true;
                // 刷新：页面 beforeunload 发 shutdown-all，新页面用同一 token 调 cancel-shutdown 撤回
                _ = ExecuteScriptSafeAsync("setTimeout(function(){location.reload();},80);true");
                return;
            }
            if (!_selftestStarted)
            {
                _selftestStarted = true;
                _ = RunSelfTestAsync();
            }
        }

        async Task<string> ExecuteScriptSafeAsync(string js)
        {
            try
            {
                if (_web == null || _web.CoreWebView2 == null) return null;
                var task = _web.ExecuteScriptAsync(js);
                if (await Task.WhenAny(task, Task.Delay(3000)) != task) return null;
                return await task;
            }
            catch { return null; }
        }

        // 仅 --selftest-eval 用：借 DevTools 协议给页面一次「用户手势 + 焦点模拟」，
        // 用于自动化验证需要用户激活的能力（剪贴板写入等）；普通启动完全不碰。
        async Task<string> EvalWithGestureAsync(string js)
        {
            try
            {
                if (_web == null || _web.CoreWebView2 == null) return null;
                var core = _web.CoreWebView2;
                try { await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}"); } catch { }
                string paramsJson = "{\"expression\":" + JsString(js) + ",\"userGesture\":true,\"awaitPromise\":true,\"returnByValue\":true}";
                var task = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", paramsJson);
                if (await Task.WhenAny(task, Task.Delay(4000)) != task) return null;
                return await task;
            }
            catch (Exception ex)
            {
                Log("EvalWithGesture 失败：" + ex.Message);
                return null;
            }
        }

        async Task RunSelfTestAsync()
        {
            try
            {
                // 可选：先在页面上下文执行一段测试脚本（--selftest-eval，例如切换主题 / 点复制 / 点一键退出）
                if (!string.IsNullOrWhiteSpace(_opt.SelfTestEval))
                {
                    try { await Task.Delay(300); } catch { }
                    if (_closing || _finished) return;
                    string evalRet = await EvalWithGestureAsync(_opt.SelfTestEval);
                    Log("selftest-eval 返回：" + (evalRet ?? "(null)"));
                }

                int secs = Math.Max(0, Math.Min(120, _opt.Seconds));
                await Task.Delay(secs * 1000);
                if (_closing || _finished) return;

                // 探同源 /api/state（页面上下文 fetch），再收集页面状态
                await ExecuteScriptSafeAsync(ProbeStateJs);
                await Task.Delay(500);
                if (_closing || _finished) return;

                string doc = await ExecuteScriptSafeAsync(CollectJs);
                WriteSelfTestResult(true, doc, null);
            }
            catch (Exception ex)
            {
                WriteSelfTestResult(false, null, ex.Message);
            }
            finally
            {
                _selftestDone = true;
                try { if (_selftestTimeoutTimer != null) _selftestTimeoutTimer.Stop(); } catch { }
                RunOnUi(() =>
                {
                    if (!_closing && !_finished && !_fallback) Close();
                });
            }
        }

        void WriteSelfTestResult(bool loaded, string docJson, string error)
        {
            if (_selftestResultWritten) return;
            _selftestResultWritten = true;
            if (string.IsNullOrWhiteSpace(_opt.Result)) return;
            try
            {
                string path = Path.GetFullPath(_opt.Result.Trim());
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.Append("{\n");
                sb.Append("  \"selftest\": true,\n");
                sb.Append("  \"loaded\": ").Append(loaded ? "true" : "false").Append(",\n");
                sb.Append("  \"error\": ").Append(JsonString(error)).Append(",\n");
                sb.Append("  \"url\": ").Append(JsonString(_url)).Append(",\n");
                sb.Append("  \"origin\": ").Append(JsonString(_origin)).Append(",\n");
                sb.Append("  \"udf\": ").Append(JsonString(_udf)).Append(",\n");
                sb.Append("  \"udfBase\": ").Append(JsonString(_udfBase)).Append(",\n");
                sb.Append("  \"prefs\": ").Append(JsonString(_prefsPath)).Append(",\n");
                sb.Append("  \"seconds\": ").Append(_opt.Seconds.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("  \"reload\": ").Append(_selftestReload ? "true" : "false").Append(",\n");
                sb.Append("  \"initAttempt\": ").Append(_initAttempt.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("  \"loadMs\": ").Append(_loadMs.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                try
                {
                    Rectangle wb = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                    sb.Append("  \"window\": {\"x\": ").Append(wb.X.ToString(CultureInfo.InvariantCulture))
                      .Append(", \"y\": ").Append(wb.Y.ToString(CultureInfo.InvariantCulture))
                      .Append(", \"w\": ").Append(wb.Width.ToString(CultureInfo.InvariantCulture))
                      .Append(", \"h\": ").Append(wb.Height.ToString(CultureInfo.InvariantCulture))
                      .Append(", \"max\": ").Append(WindowState == FormWindowState.Maximized ? "true" : "false").Append("},\n");
                }
                catch { }
                sb.Append("  \"title\": ").Append(JsonString(Text)).Append(",\n");
                sb.Append("  \"finishedAt\": ").Append(JsonString(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))).Append(",\n");
                sb.Append("  \"doc\": ").Append(string.IsNullOrWhiteSpace(docJson) ? "null" : docJson).Append("\n");
                sb.Append("}\n");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                WriteErrorLog("写 selftest 结果失败：" + ex.Message);
            }
        }

        // ---------------- 缺 WebView2 Runtime 回退 ----------------
        void FallbackToDefaultBrowser(string reason)
        {
            _fallback = true;
            if (_selftest) WriteSelfTestResult(false, null, "回退默认浏览器：" + reason);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                WriteErrorLog("回退默认浏览器失败：" + ex.Message);
            }
            RunOnUi(() =>
            {
                _finished = true;
                try { if (_web != null) _web.Dispose(); } catch { }
                Close();
            });
        }

        // ---------------- 关窗联动 ----------------
        // 关窗开始时先把几何记下来：Hide() 之后再读 Bounds/WindowState 可能已经不是原值
        void CaptureCloseGeometry()
        {
            try
            {
                _closeBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                _closeMax = WindowState == FormWindowState.Maximized;
                _geometryCaptured = true;
            }
            catch
            {
                try { _closeBounds = Bounds; } catch { }
                _closeMax = false;
                _geometryCaptured = true;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_finished || _fallback)
            {
                base.OnFormClosing(e);
                return;
            }
            // 先拦下这次关闭，异步走完「通知页面 → 等 250ms → Dispose → 写 prefs → 删 UDF」再真正关闭
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            StopPolling();
            StopRecoveryTimer();

            // 关窗收尾里最耗时的是 Dispose WebView2 + 删 UDF：这段时间窗口若还留在屏幕上，
            // 页面已经没了、只剩窗体的深色底，就是「点 X 后黑屏约 1 秒才关掉」的原因。
            // 所以记下几何后立刻 Hide()：用户点 X 的观感是窗口立刻消失；页面脚本读回、
            // sendBeacon、Dispose、写 prefs、删 UDF 全在隐藏状态下照常跑完，最后 Close() 退出进程。
            CaptureCloseGeometry();
            try { Hide(); } catch { }
            Log("窗口已隐藏，开始后台收尾");
            _ = ShutdownAsync();
        }

        async Task ShutdownAsync()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Log("关窗流程开始（窗口已隐藏）：state=" + WindowState);
            try
            {
                // 1) 页面还活着时读回 localStorage 三键
                if (_web != null && _web.CoreWebView2 != null)
                {
                    string appearJson = await ExecuteScriptSafeAsync(ReadAppearanceJs);
                    Log("读回外观：" + (appearJson ?? "(null)"));
                    Prefs.ApplyAppearanceJson(appearJson, _prefs);
                }

                // 2) 调页面原有退出逻辑（requestFullShutdown 发 sendBeacon('/api/shutdown-all')；没有则退化裸 beacon）
                if (_web != null && _web.CoreWebView2 != null)
                {
                    try
                    {
                        string r = await ExecuteScriptSafeAsync(ShutdownJs);
                        Log("退出脚本返回：" + (r ?? "(null)"));
                    }
                    catch { }
                }

                // 3) 等约 250ms，让 beacon 发出去（此时窗口已隐藏，等待不可见）
                await Task.Delay(250);
                Log("步骤1-3完成 ms=" + sw.ElapsedMilliseconds);

                // 4) Dispose WebView2（浏览器进程随最后一个控制器释放而退出）
                try { if (_web != null) _web.Dispose(); } catch { }
                await Task.Delay(120);
                Log("步骤4 Dispose 完成 ms=" + sw.ElapsedMilliseconds);

                // 5) 写 prefs（外观 + 窗口几何，原子写入）；几何用关窗开始时（Hide 之前）捕获的值
                try
                {
                    Rectangle b = _geometryCaptured ? _closeBounds : (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);
                    _prefs.X = b.X;
                    _prefs.Y = b.Y;
                    _prefs.W = b.Width;
                    _prefs.H = b.Height;
                    _prefs.Max = _geometryCaptured ? _closeMax : WindowState == FormWindowState.Maximized;
                    _prefs.HasGeometry = true;
                    _prefs.Save(_prefsPath);
                }
                catch (Exception ex)
                {
                    WriteErrorLog("写 prefs 失败：" + ex.Message);
                }

                // 6) 删除 UDF：删不掉重试 3 次、每次间隔 300ms；仍失败留着下次启动清
                await DeleteUdfAsync();
                Log("UDF 清理结束 ms=" + sw.ElapsedMilliseconds + " exists=" + Directory.Exists(_udf));
                Log("prefs 已写入：" + _prefsPath);
            }
            catch (Exception ex)
            {
                WriteErrorLog("关窗收尾出错：" + ex.Message);
            }
            finally
            {
                _finished = true;
                RunOnUi(() =>
                {
                    try { Close(); } catch { }
                });
            }
        }

        async Task DeleteUdfAsync()
        {
            // WebView2 的 crashpad 处理进程可能比浏览器主进程晚几百毫秒才退出并补写文件，
            // 所以删掉之后还要再观察一下有没有被重新写出来，确认稳定不存在才算干净。
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (string.IsNullOrEmpty(_udf) || !Directory.Exists(_udf)) return;
                try { Directory.Delete(_udf, true); } catch { }
                if (!Directory.Exists(_udf))
                {
                    try { await Task.Delay(180); } catch { }
                    if (!Directory.Exists(_udf)) return;
                }
                try { await Task.Delay(300); } catch { }
            }
            if (Directory.Exists(_udf)) WriteErrorLog("删除 UDF 失败（已多次重试，留给下次启动清理）：" + _udf);
        }

        // ---------------- 标题栏深色（加分项，失败忽略） ----------------
        [DllImport("dwmapi.dll", PreserveSig = true)]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        void ApplyTitleBarTheme()
        {
            try
            {
                if (!IsHandleCreated) return;
                int dark = _prefs.Theme == "light" ? 0 : 1;
                int attr = 20; // DWMWA_USE_IMMERSIVE_DARK_MODE
                if (DwmSetWindowAttribute(Handle, attr, ref dark, sizeof(int)) != 0)
                {
                    attr = 19; // Win10 1809/1903 旧属性号
                    DwmSetWindowAttribute(Handle, attr, ref dark, sizeof(int));
                }
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { StopPolling(); } catch { }
                try { if (_pollCts != null) _pollCts.Dispose(); } catch { }
                try { if (_http != null) _http.Dispose(); } catch { }
                try { if (_recoveryTimer != null) _recoveryTimer.Dispose(); } catch { }
                try { if (_selftestTimeoutTimer != null) _selftestTimeoutTimer.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
