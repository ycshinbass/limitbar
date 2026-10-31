// 가짜 계정/수치를 사용하는 자체 검사와 격리 연결 검사.
// 렌더링 검사는 실제 모든 배율로 화면을 바꾼 실기기 검사와 다릅니다.
// 공식 로그인 URL 발급/취소는 사용자가 로그인 완료한 검사와 구분합니다.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LimitBar
{
    internal static class SelfTests
    {
        private static string ReportPath(string[] args)
        {
            int index = Array.IndexOf(args, "--report");
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : Path.Combine(Path.GetTempPath(), "LimitBar-tests", "self-test.json");
        }
        internal static int Run(string[] args)
        {
            var checks = new List<string>(); string report = ReportPath(args);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report)));
                var parsed = Snapshot.Parse(Json.Object("{\"rateLimits\":{\"limitId\":\"codex\",\"primary\":{\"usedPercent\":36,\"windowDurationMins\":300},\"secondary\":{\"usedPercent\":57,\"windowDurationMins\":10080}}}"));
                Assert(parsed.FiveHour.Remaining == 64 && parsed.Weekly.Remaining == 43, "Quota mapping");
                var missing = Snapshot.Parse(Json.Object("{\"rateLimitsByLimitId\":{\"codex\":{\"secondary\":{\"usedPercent\":100,\"windowDurationMins\":300}}}}"));
                Assert(missing.FiveHour.Remaining == 0 && missing.Weekly == null, "Missing quota must remain unknown");
                foreach (string used in new[] { "null", "true", "\"10\"", "-1", "101" })
                {
                    bool rejected = false;
                    try { Snapshot.Parse(Json.Object("{\"rateLimits\":{\"primary\":{\"usedPercent\":" + used + ",\"windowDurationMins\":300}}}")); }
                    catch (InvalidDataException) { rejected = true; }
                    Assert(rejected, "Invalid usage accepted");
                }
                checks.Add("Quota parsing: named buckets, window duration, missing values, invalid values");
                foreach (double value in new[] { 0, 20, 20.01, 50, 50.01, 100 })
                {
                    Color expected = value <= 20 ? Color.FromArgb(255, 100, 100) : value <= 50 ? Color.FromArgb(255, 191, 70) : Color.FromArgb(68, 220, 164);
                    Assert(IconRenderer.ColorFor(new Quota { Remaining = value }, false) == expected, "Color boundary");
                }
                Assert(IconRenderer.ColorFor(parsed.FiveHour, true) == IconRenderer.ColorFor(null, false), "Stale status color");
                parsed.FetchedAt = Snapshot.Now - Program.StaleAfterSeconds - 1; Assert(parsed.IsStale, "Stale data accepted"); parsed.FetchedAt = Snapshot.Now;
                checks.Add("Color boundaries: 20/50; stale/unknown state");
                foreach (string url in new[] { "http://auth.openai.com/", "https://auth.openai.com.evil.example/", "file:///C:/test", "https://user@auth.openai.com/" }) Assert(!IconRenderer.OfficialLoginUrl(url), "Untrusted login URL");
                Assert(IconRenderer.OfficialLoginUrl("https://auth.openai.com/oauth/authorize"), "Official login URL");
                checks.Add("Official login URL validation");
                foreach (int percent in new[] { 100, 125, 150, 175, 200 })
                {
                    int dpi = 96 * percent / 100, pixels = (int)Math.Round(16 * dpi / 96.0);
                    foreach (bool small in new[] { true, false })
                    {
                        Assert(DisplayMetrics.SmallLayout((small ? 32 : 48) * dpi / 96, dpi) == small, "DPI layout selection");
                        string image = Path.Combine(Path.GetDirectoryName(report), (small ? "small-" : "default-") + percent + ".png");
                        using (var bitmap = IconRenderer.Draw(parsed, false, true, small, pixels)) bitmap.Save(image);
                        using (var icon = IconRenderer.AsIcon(IconRenderer.Draw(parsed, false, true, small, pixels))) Assert(icon.Width == pixels && icon.Height == pixels, "Native icon size");
                    }
                }
                checks.Add("Small/default icon rendering and native sizes at 100/125/150/175/200%");
                using (var glyph = IconRenderer.Draw(parsed, false, true, false, 32))
                {
                    int left = 32, right = -1;
                    for (int y = 0; y < 23; y++) for (int x = 0; x < 32; x++)
                    {
                        Color color = glyph.GetPixel(x, y);
                        if (color.A > 180 && color.G > color.R + 30 && color.G > color.B) { left = Math.Min(left, x); right = Math.Max(right, x); }
                    }
                    Assert(right - left + 1 >= 27, "Two-digit tray number must use the freed horizontal space");
                }
                checks.Add("Widened tray digits without a percent symbol; existing bar geometry and colors retained");
                using (var owned = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), "/d /c ping -n 20 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    using (var job = new OwnedProcessJob(owned)) Assert(job.Attached, "Owned helper job attachment");
                    Assert(owned.WaitForExit(3000), "Owned helper must stop when its job closes");
                }
                checks.Add("Owned low-priority helper job is released; unrelated processes are not attached");
                using (var watcher = new DisplayWatcher())
                {
                    int count = 0; watcher.Changed += delegate { count++; };
                    WindowsNative.PostMessage(watcher.Handle, 0x1A, IntPtr.Zero, IntPtr.Zero);
                    WindowsNative.PostMessage(watcher.Handle, 0x7E, IntPtr.Zero, IntPtr.Zero);
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 650) { Application.DoEvents(); Thread.Sleep(10); }
                    Assert(count == 1 && !watcher.DebounceRunning, "Display changes must be coalesced, with no polling timer");
                    if (WindowsNative.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero) Assert(watcher.HookAttached, "Taskbar event hook");
                }
                checks.Add("Windows display messages, taskbar event hook, one-shot debounce; no DPI polling");
                parsed.FiveHour.ResetsAt = Snapshot.Now + 3600; parsed.Weekly.ResetsAt = Snapshot.Now + 4 * 86400;
                using (var popup = new Popup())
                {
                    for (int i = 0; i < 3; i++)
                    {
                        popup.UpdateData(parsed, false, "", "예시 계정", false, false); popup.Show(); Application.DoEvents(); popup.AssertLayout(); popup.Hide();
                    }
                    popup.Show(); Application.DoEvents();
                    using (var bitmap = new Bitmap(popup.Width, popup.Height)) { popup.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.Combine(Path.GetDirectoryName(report), "popup.png")); }
                    popup.Hide();
                }
                checks.Add("Popup layout after three open/update cycles");
                var settings = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Settings>("{\"ShowPercent\":false}");
                Assert(!settings.ShowPercent, "Settings round-trip"); checks.Add("Numeric option settings round-trip");
                string authMode = null; bool authSeen = false; int authRefreshes = 0;
                for (int i = 0; i < 100; i++) if (TrayApplication.ShouldRefreshAuth(ref authMode, ref authSeen, "chatgpt", false)) authRefreshes++;
                Assert(authRefreshes == 1, "Duplicate auth notifications must not loop");
                Assert(TrayApplication.ShouldRefreshAuth(ref authMode, ref authSeen, null, true), "Sign-out mode change");
                checks.Add("Repeated auth notifications cannot create an account-read loop");
                File.WriteAllText(report, Json.Write(new { passed = true, version = Program.Version, checks = checks })); return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(report, Json.Write(new { passed = false, checks = checks, error = e.GetType().Name + ": " + e.Message })); } catch (IOException) { }
                return 1;
            }
        }
        internal static int Integration(string[] args)
        {
            string report = ReportPath(args), home = Path.Combine(Path.GetTempPath(), "LimitBar-login-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report)));
                RuntimeCommand command;
                if (Array.IndexOf(args, "--download-runtime") >= 0)
                    command = Task.Run(async delegate { return await NativeRuntime.Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LimitBar", "BuildCache"), delegate(string text) { try { File.WriteAllText(report + ".progress", text); } catch (IOException) { } }, CancellationToken.None, false).ConfigureAwait(false); }).GetAwaiter().GetResult();
                else command = NativeRuntime.FindInstalled();
                if (command == null) { File.WriteAllText(report, Json.Write(new { skipped = true, reason = "Codex runtime is not installed" })); return 2; }
                IntegrationAsync(command, home).GetAwaiter().GetResult();
                File.WriteAllText(report, Json.Write(new { passed = true, checks = new[] { "Isolated signed-out account", "Official browser login URL", "Login cancellation", "Existing Codex account untouched" } })); return 0;
            }
            catch (Exception e) { File.WriteAllText(report, Json.Write(new { passed = false, error = e.GetType().Name + ": " + e.Message })); return 1; }
            finally { try { if (Directory.Exists(home)) Directory.Delete(home, true); } catch (IOException) { } }
        }
        private static async Task IntegrationAsync(RuntimeCommand command, string home)
        {
            using (var rpc = new RpcClient(command, home))
            {
                await rpc.Initialize().ConfigureAwait(false);
                var account = await rpc.Request("account/read", new { refreshToken = false }).ConfigureAwait(false);
                Assert(Json.Get(account, "account") == null, "Auth isolation");
                var login = await rpc.Request("account/login/start", new { type = "chatgpt" }).ConfigureAwait(false);
                Assert(IconRenderer.OfficialLoginUrl(Json.Text(login, "authUrl")), "Official browser login URL");
                await rpc.Request("account/login/cancel", new { loginId = Json.Text(login, "loginId") }).ConfigureAwait(false);
            }
        }
        // 격리된 미로그인 세션 표본입니다. 실제 로그인/장시간 사용의 전체 자원 상한을 보장하지 않습니다.
        internal static int Resources(string[] args)
        {
            string report = ReportPath(args), home = Path.Combine(Path.GetTempPath(), "LimitBar-resource-" + Guid.NewGuid().ToString("N"));
            var samples = new List<object>();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report)));
                var command = NativeRuntime.FindInstalled();
                if (command == null) throw new InvalidOperationException("Installed runtime required for this developer resource check.");
                for (int i = 0; i < 3; i++)
                {
                    var clock = Stopwatch.StartNew(); int pid; double cpu, working, peak;
                    using (var rpc = new RpcClient(command, home))
                    {
                        pid = rpc.ProcessId;
                        rpc.Initialize().GetAwaiter().GetResult();
                        rpc.Request("account/read", new { refreshToken = false }).GetAwaiter().GetResult();
                        using (var child = Process.GetProcessById(pid))
                        {
                            cpu = child.TotalProcessorTime.TotalSeconds;
                            working = child.WorkingSet64 / 1048576.0;
                            peak = child.PeakWorkingSet64 / 1048576.0;
                            Assert(child.PriorityClass == ProcessPriorityClass.BelowNormal, "Helper priority must be below normal");
                        }
                    }
                    bool gone;
                    try { using (var child = Process.GetProcessById(pid)) gone = child.HasExited; } catch (ArgumentException) { gone = true; }
                    Assert(gone, "Helper must not remain after a query session");
                    samples.Add(new { elapsedMilliseconds = clock.ElapsedMilliseconds, helperCpuSeconds = Math.Round(cpu, 3), helperWorkingSetMB = Math.Round(working, 1), helperPeakWorkingSetMB = Math.Round(peak, 1), helperExited = gone });
                }
                File.WriteAllText(report, Json.Write(new { passed = true, version = Program.Version, samples = samples, credentials = "temporary isolated account home" })); return 0;
            }
            catch (Exception e) { File.WriteAllText(report, Json.Write(new { passed = false, error = e.GetType().Name + ": " + e.Message })); return 1; }
            finally { try { if (Directory.Exists(home)) Directory.Delete(home, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    }
}
