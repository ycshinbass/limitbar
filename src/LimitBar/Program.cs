// 실행 진입점과 트레이 수명 관리.
// C# 개발판은 3분 조회/전용 인증 홈을 사용합니다. 스크립트 설치형의 동작과 구분하세요.
// 비밀 자료를 로그에 남기지 않고 Windows 보안 정책을 변경하지 않습니다.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]
[assembly: AssemblyTitle("LimitBar — ChatGPT 사용량 트레이")]
[assembly: AssemblyProduct("LimitBar")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]
[assembly: AssemblyCopyright("Copyright (c) 2026 LimitBar contributors")]

namespace LimitBar
{
    internal static class Program
    {
        internal const string Version = "2.1.0";
        internal const int RefreshIntervalMilliseconds = 180000;
        internal const int StaleAfterSeconds = 600;
        internal static bool Background;
        internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LimitBar");
        internal static readonly string Data = Path.Combine(Root, "NativeData");
        internal static readonly string AccountHome = Path.Combine(Root, "Account");
        // 전용 인증을 우선합니다. 없을 때만 기본 Codex 홈의 존재를 확인하며 파일 내용은 복사하지 않습니다.
        internal static string ReadAccountHome
        {
            get
            {
                if (File.Exists(Path.Combine(AccountHome, "auth.json"))) return AccountHome;
                string existing = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                return File.Exists(Path.Combine(existing, "auth.json")) ? existing : AccountHome;
            }
        }
        internal static Icon AppIcon()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LimitBar.Icon"))
                if (stream != null) using (var icon = new Icon(stream)) return (Icon)icon.Clone();
            return (Icon)SystemIcons.Application.Clone();
        }
        [STAThread]
        // 검사 모드와 일반 GUI를 분리합니다. 뮤텍스가 있으면 새 트레이를 만들지 않고 기존 창만 알립니다.
        private static void Main(string[] args)
        {
            Background = Array.IndexOf(args, "--background") >= 0;
            WindowsNative.EnableDpi(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (Array.IndexOf(args, "--exit") >= 0) { try { using (var stop = EventWaitHandle.OpenExisting(@"Local\LimitBar.Native.Stop")) stop.Set(); } catch (WaitHandleCannotBeOpenedException) { } return; }
            if (Array.IndexOf(args, "--self-test") >= 0) { Environment.ExitCode = SelfTests.Run(args); return; }
            if (Array.IndexOf(args, "--resource-test") >= 0) { Environment.ExitCode = SelfTests.Resources(args); return; }
            if (Array.IndexOf(args, "--integration-test") >= 0) { Environment.ExitCode = SelfTests.Integration(args); return; }
            bool created;
            using (var mutex = new Mutex(true, @"Local\LimitBar.Native.Main", out created))
            {
                if (!created) { try { using (var show = EventWaitHandle.OpenExisting(@"Local\LimitBar.Native.Show")) show.Set(); } catch (WaitHandleCannotBeOpenedException) { } return; }
                try { Directory.CreateDirectory(Data); using (var app = new TrayApplication()) Application.Run(app); }
                catch (Exception e) { Log("startup", e); if (!Background) MessageBox.Show("LimitBar를 시작하지 못했습니다.\n" + e.Message + "\n\n진단 기록: " + Path.Combine(Data, "startup-error.txt"), "LimitBar", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }
        internal static void Log(string category, Exception error)
        {
            try
            {
                Directory.CreateDirectory(Data);
                // 원문 RPC·OAuth URL·계정 주소·토큰은 기록하지 않습니다.
                File.WriteAllText(Path.Combine(Data, "startup-error.txt"), DateTime.UtcNow.ToString("o") + "\n" + category + "\n" + error.GetType().FullName + "\nHResult=" + error.HResult);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class Settings
    {
        public bool ShowPercent { get; set; }
        public Settings() { ShowPercent = true; }
        internal static Settings Load()
        {
            try { return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Path.Combine(Program.Data, "settings.json"))) ?? new Settings(); }
            catch (Exception) { return new Settings(); }
        }
        internal void Save() { File.WriteAllText(Path.Combine(Program.Data, "settings.json"), Json.Write(this)); }
    }

    internal sealed class TrayApplication : ApplicationContext
    {
        private readonly Popup popup = new Popup();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Settings settings = Settings.Load();
        private readonly DisplayWatcher display = new DisplayWatcher();
        private readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = Program.RefreshIntervalMilliseconds };
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LimitBar.Native.Show");
        private readonly RegisteredWaitHandle showWait;
        private readonly EventWaitHandle stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LimitBar.Native.Stop");
        private readonly RegisteredWaitHandle stopWait;
        private DisplayMetrics metrics = WindowsNative.Metrics();
        private RpcClient client;
        private Snapshot usage;
        private bool authenticated, busy, closing, prompted;
        private string message = "연결 준비 중", account = "로그인 상태 확인 중", loginId, loginUrl, notifiedAuthMode;
        private bool sawAuthNotification;
        private string lastIconKey;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        internal TrayApplication()
        {
            IntPtr handle = popup.Handle;
            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate { Ui(delegate { OpenPopup(); }); }, null, Timeout.Infinite, false);
            stopWait = ThreadPool.RegisterWaitForSingleObject(stopEvent, delegate { Ui(delegate { ExitThread(); }); }, null, Timeout.Infinite, false);
            var menu = new ContextMenuStrip();
            menu.Items.Add("사용량 자세히", null, delegate { OpenPopup(); });
            menu.Items.Add("지금 새로고침", null, async delegate { await Refresh(); });
            var numbers = new ToolStripMenuItem("아이콘에 5시간 잔여량 숫자 표시") { Checked = settings.ShowPercent, CheckOnClick = true };
            numbers.CheckedChanged += delegate { settings.ShowPercent = numbers.Checked; try { settings.Save(); } catch (IOException) { message = "설정을 저장하지 못했습니다."; } Paint(); };
            menu.Items.Add(numbers);
            menu.Items.Add("ChatGPT 로그인 / 계정 변경", null, async delegate { await Login(); });
            var startup = new ToolStripMenuItem("Windows 시작 시 실행") { Checked = StartupEnabled() };
            startup.Click += delegate { try { SetStartup(!startup.Checked); } catch (Exception e) { Program.Log("startup-setting", e); MessageBox.Show("자동 실행 설정을 변경하지 못했습니다.", "LimitBar"); } startup.Checked = StartupEnabled(); };
            menu.Items.Add(startup);
            menu.Items.Add("바탕화면 바로가기 만들기", null, delegate { try { CreateShortcut(); } catch (Exception e) { Program.Log("shortcut", e); MessageBox.Show("바로가기를 만들지 못했습니다. EXE 파일을 직접 실행할 수 있습니다.", "LimitBar"); } });
            menu.Items.Add("실행 진단 정보 저장", null, delegate { SaveDiagnostics(); });
            menu.Items.Add("오픈소스 라이선스", null, delegate { ShowLicenses(); });
            menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("종료", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { if (popup.Visible) popup.Hide(); else OpenPopup(); } };
            popup.LoginRequested += async delegate { await Login(); };
            popup.RefreshRequested += async delegate { await Refresh(); };
            display.Changed += delegate { var next = WindowsNative.Metrics(); if (next.Dpi != metrics.Dpi || next.Small != metrics.Small) { metrics = next; Paint(); } };
            refreshTimer.Tick += async delegate { await Refresh(); };
            Paint(); tray.Visible = true; refreshTimer.Start();
            var begin = new System.Windows.Forms.Timer { Interval = 150 };
            begin.Tick += async delegate { begin.Stop(); begin.Dispose(); await Refresh(); };
            begin.Start();
        }
        private void Ui(Action action)
        {
            if (closing) return;
            try { popup.BeginInvoke(action); } catch (InvalidOperationException) { }
        }
        private bool Stale { get { return usage == null || usage.IsStale || !String.IsNullOrEmpty(message); } }
        // 표시값/배율/상태가 같으면 네이티브 아이콘 재생성을 생략합니다. 숨긴 상세창도 갱신하지 않습니다.
        private void Paint()
        {
            if (closing) return;
            string key = (usage == null ? "unknown" : IconRenderer.Percent(usage.FiveHour) + "|" + IconRenderer.Percent(usage.Weekly)) + "|" + Stale + "|" + settings.ShowPercent + "|" + metrics.Small + "|" + metrics.Pixels;
            if (key != lastIconKey)
            {
                var icon = IconRenderer.AsIcon(IconRenderer.Draw(usage, Stale, settings.ShowPercent, metrics.Small, metrics.Pixels));
                var old = tray.Icon; tray.Icon = icon; if (old != null) old.Dispose(); lastIconKey = key;
                string tip = "LimitBar · " + (metrics.Small ? "작은형" : "기본형") + (Stale ? " (확인 필요)" : "") + "\n5시간 " + IconRenderer.Percent(usage == null ? null : usage.FiveHour) + " · 주간 " + IconRenderer.Percent(usage == null ? null : usage.Weekly);
                tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            if (popup.Visible) UpdatePopup();
        }
        private void UpdatePopup() { popup.UpdateData(usage, Stale, message, account, authenticated, busy); }
        private void OpenPopup() { UpdatePopup(); popup.OpenNearTaskbar(); }
        // 먼저 필드를 비워 종료 알림을 무시하게 한 뒤, 프로세스 종료 대기를 UI 밖으로 옮깁니다.
        private async Task ReleaseClient()
        {
            var rpc = client; client = null;
            if (rpc != null) await Task.Run(delegate { rpc.Dispose(); });
        }
        private async Task Connect(bool forLogin = false)
        {
            var runtime = await NativeRuntime.Ensure(Program.Root, delegate(string text) { Ui(delegate { message = text; Paint(); if (!Program.Background && !prompted) { prompted = true; OpenPopup(); } }); }, lifetime.Token);
            if (closing) return;
            var rpc = new RpcClient(runtime, forLogin ? Program.AccountHome : Program.ReadAccountHome); client = rpc;
            rpc.Notification += delegate(string method, Dictionary<string, object> parameters) { Ui(async delegate { await Notification(method, parameters); }); };
            rpc.Disconnected += delegate { Ui(delegate { if (client != rpc) return; client = null; loginId = null; loginUrl = null; Task.Run(delegate { rpc.Dispose(); }); message = "연결이 종료되었습니다. 다시 연결합니다."; Paint(); }); };
            await rpc.Initialize();
        }
        // 조회 중복과 로그인 중 조회를 막습니다. 미로그인이면 타이머를 멈추고 사용자의 로그인을 기다립니다.
        private async Task Refresh()
        {
            if (busy || closing || loginId != null) return;
            if (!authenticated && !File.Exists(Path.Combine(Program.ReadAccountHome, "auth.json")))
            {
                refreshTimer.Stop(); usage = null; account = "로그인 필요";
                message = "본인 ChatGPT 계정으로 로그인해 주세요."; Paint();
                if (!Program.Background && !prompted) { prompted = true; OpenPopup(); }
                return;
            }
            busy = true; Paint();
            try
            {
                if (client == null) await Connect();
                if (closing || client == null) return;
                var result = await client.Request("account/read", new { refreshToken = false });
                var user = Json.Child(result, "account"); authenticated = Json.Text(user, "type") == "chatgpt";
                if (!authenticated)
                {
                    refreshTimer.Stop(); usage = null; account = "로그인 필요"; message = "본인 ChatGPT 계정으로 로그인해 주세요.";
                    if (!Program.Background && !prompted) { prompted = true; OpenPopup(); }
                }
                else
                {
                    account = Json.Text(user, "email") ?? "ChatGPT 계정 연결됨";
                    usage = Snapshot.Parse(await client.Request("account/rateLimits/read", null)); message = ""; refreshTimer.Start();
                }
            }
            catch (Exception e) { if (!closing) { Program.Log("connection", e); message = e is System.Net.WebException ? "다운로드 또는 네트워크 연결을 확인해 주세요." : e.Message; } }
            finally { busy = false; Paint(); }
            if (loginId == null) await ReleaseClient();
        }
        // 계정 변경은 전용 홈에서만 수행해 기존 Codex 계정 변경을 피합니다. 비밀번호를 받지 않습니다.
        private async Task Login()
        {
            if (busy || closing) return;
            if (loginId != null && IconRenderer.OfficialLoginUrl(loginUrl)) { Process.Start(loginUrl); return; }
            busy = true; message = "공식 로그인 화면을 여는 중"; Paint();
            try
            {
                await ReleaseClient(); await Connect(true);
                if (closing || client == null) return;
                var result = await client.Request("account/login/start", new { type = "chatgpt" });
                string url = Json.Text(result, "authUrl"); if (!IconRenderer.OfficialLoginUrl(url)) throw new InvalidDataException("공식 로그인 주소를 확인하지 못했습니다.");
                loginId = Json.Text(result, "loginId"); loginUrl = url; usage = null;
                message = "브라우저에서 로그인하면 자동 연결됩니다.";
                Process.Start(url);
            }
            catch (Exception e) { if (!closing) { Program.Log("login", e); message = "로그인 화면을 열지 못했습니다. 다시 시도해 주세요."; } }
            finally { busy = false; Paint(); }
            if (loginId == null) await ReleaseClient();
        }
        private async Task Notification(string method, Dictionary<string, object> parameters)
        {
            try
            {
                if (method == "account/login/completed")
                {
                    loginId = null; loginUrl = null;
                    if (Object.Equals(Json.Get(parameters, "success"), true)) await Refresh();
                    else { message = "로그인이 완료되지 않았습니다. 다시 시도해 주세요."; Paint(); await ReleaseClient(); }
                }
                else if (method == "account/updated")
                {
                    // 일부 런타임은 account/read 뒤 동일 인증 알림을 다시 보냅니다.
                    // 실제 인증 모드가 바뀔 때만 다시 조회합니다.
                    if (ShouldRefreshAuth(ref notifiedAuthMode, ref sawAuthNotification, Json.Text(parameters, "authMode"), authenticated)) await Refresh();
                }
                else if (method == "account/rateLimits/updated" && authenticated) { usage = Snapshot.Parse(parameters); message = ""; Paint(); }
            }
            catch (Exception e) { Program.Log("notification", e); message = "사용량 정보를 다시 확인해 주세요."; Paint(); }
        }
        // 일부 런타임은 계정 읽기 뒤 같은 알림을 반복합니다. 인증 모드 변화만 재조회하여 루프를 막습니다.
        internal static bool ShouldRefreshAuth(ref string previous, ref bool seen, string mode, bool signedIn)
        {
            if (seen && String.Equals(previous, mode, StringComparison.Ordinal)) return false;
            previous = mode; seen = true;
            return (mode == "chatgpt") != signedIn;
        }
        private static bool StartupEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string value = key == null ? null : key.GetValue("LimitBar") as string;
                return String.Equals(value, "\"" + InstalledExecutable + "\" --background", StringComparison.OrdinalIgnoreCase) || String.Equals(value, "\"" + InstalledExecutable + "\"", StringComparison.OrdinalIgnoreCase) || String.Equals(value, "\"" + Application.ExecutablePath + "\"", StringComparison.OrdinalIgnoreCase);
            }
        }
        private static void SetStartup(bool enabled)
        {
            string executable = enabled ? CopyExecutable() : InstalledExecutable;
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) { if (enabled) key.SetValue("LimitBar", "\"" + executable + "\" --background"); else key.DeleteValue("LimitBar", false); }
        }
        private static string InstalledExecutable { get { return Path.Combine(Program.Root, "NativeApp", "LimitBar.exe"); } }
        private static string CopyExecutable()
        {
            string target = InstalledExecutable;
            if (!String.Equals(Path.GetFullPath(target), Path.GetFullPath(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(Application.ExecutablePath, target, true);
            }
            return target;
        }
        private static void CreateShortcut()
        {
            string target = CopyExecutable();
            Type shellType = Type.GetTypeFromProgID("WScript.Shell", true);
            object shell = Activator.CreateInstance(shellType), link = null;
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LimitBar EXE.lnk");
                link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                Type type = link.GetType();
                type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { target + ",0" });
                type.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "LimitBar — ChatGPT 사용량 트레이" });
                type.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally { if (link != null) Marshal.FinalReleaseComObject(link); Marshal.FinalReleaseComObject(shell); }
        }
        // 운영체제/배율/연결 여부만 내보냅니다. 계정 주소·토큰·OAuth URL은 넣지 않습니다.
        private void SaveDiagnostics()
        {
            using (var dialog = new SaveFileDialog { FileName = "LimitBar-diagnostics.txt", Filter = "텍스트 파일|*.txt" })
            {
                if (dialog.ShowDialog(popup) != DialogResult.OK) return;
                string text = "LimitBar " + Program.Version + "\r\nWindows: " + Environment.OSVersion.VersionString + "\r\n.NET: " + Environment.Version +
                    "\r\n64-bit OS/process: " + Environment.Is64BitOperatingSystem + "/" + Environment.Is64BitProcess +
                    "\r\nDisplay: " + Json.Write(metrics) + "\r\nDisplay detection: Windows events\r\nTaskbar hook: " + display.HookAttached +
                    "\r\nAccount connected: " + authenticated + "\r\nOpenAI runtime found: " + (NativeRuntime.FindInstalled() != null) +
                    "\r\nNo account addresses, tokens or login URLs are included.\r\n";
                File.WriteAllText(dialog.FileName, text);
            }
        }
        private static void ShowLicenses()
        {
            string folder = Path.Combine(Program.Data, "Licenses"); Directory.CreateDirectory(folder);
            foreach (var name in new[] { "LimitBar.License", "Codex.License", "Codex.Notice" })
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                    if (stream != null) using (var file = File.Create(Path.Combine(folder, name + ".txt"))) stream.CopyTo(file);
            Process.Start(folder);
        }
        protected override void ExitThreadCore() { closing = true; lifetime.Cancel(); tray.Visible = false; base.ExitThreadCore(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true; lifetime.Cancel(); refreshTimer.Dispose(); display.Dispose(); showWait.Unregister(null); showEvent.Dispose(); stopWait.Unregister(null); stopEvent.Dispose();
                if (client != null) client.Dispose(); Icon icon = tray.Icon; tray.Dispose(); if (icon != null) icon.Dispose(); popup.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
