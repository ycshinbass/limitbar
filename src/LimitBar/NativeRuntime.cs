// C# 개발판용 공식 연결 구성요소 탐색과 다운로드.
// 설치된 실행 파일이 없으면 고정 버전/크기/해시를 확인한 공식 패키지를 준비합니다.
// 이 기능이 있어도 Codex 연결 구성요소 의존성과 최초 다운로드 비용은 남습니다.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LimitBar
{
    internal sealed class RuntimeCommand
    {
        internal string Executable, Arguments;
    }
    internal static class NativeRuntime
    {
        internal const string Release = "0.166.0";
        // 알려진 경로/PATH/패키지 등록을 탐색합니다. 설치본의 버전·서명 검증 강화는 향후 과제입니다.
        internal static RuntimeCommand FindInstalled()
        {
            foreach (string file in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\OpenAI\Codex\bin\codex.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\codex.exe") })
                if (File.Exists(file)) return new RuntimeCommand { Executable = file, Arguments = "app-server" };
            foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try { string file = Path.Combine(directory.Trim('"'), "codex.exe"); if (File.Exists(file)) return new RuntimeCommand { Executable = file, Arguments = "app-server" }; }
                catch (ArgumentException) { }
            }
            const string repository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view))
                    using (var packages = hive.OpenSubKey(repository))
                    {
                        if (packages == null) continue;
                        foreach (var name in packages.GetSubKeyNames().OrderByDescending(n => n))
                        {
                            if (!name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("OpenAI.ChatGPT_", StringComparison.OrdinalIgnoreCase)) continue;
                            using (var package = packages.OpenSubKey(name))
                            {
                                var root = package.GetValue("PackageRootFolder") as string;
                                if (String.IsNullOrEmpty(root)) continue;
                                string file = Path.Combine(root, @"app\resources\codex.exe");
                                if (File.Exists(file)) return new RuntimeCommand { Executable = file, Arguments = "app-server" };
                            }
                        }
                    }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
            }
            return null;
        }
        // 캐시는 완료 표식과 고정 해시가 맞을 때만 재사용합니다. 부분 설치를 정상 설치로 보지 않습니다.
        internal static async Task<RuntimeCommand> Ensure(string dataRoot, Action<string> progress, CancellationToken cancellation, bool useInstalled = true)
        {
            var installed = useInstalled ? FindInstalled() : null;
            if (installed != null) return installed;
            if (!Environment.Is64BitOperatingSystem) throw new NotSupportedException("64비트 Windows 10/11이 필요합니다.");
            bool arm = ((Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "") + (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? "")).IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0;
            string arch = arm ? "aarch64" : "x86_64";
            string expected = arm ? "c8d8cd06d1b91be81f92faf10f9a1c44ad54155fd96a377ce048b251b79fa256" : "2476ec968c64e9ae47f449446320e47a54d16f5436ce6eb95eec758584f12eb6";
            string folder = Path.Combine(dataRoot, "Runtime", Release + "-" + arch);
            var cached = FindExtracted(folder);
            if (cached != null && File.Exists(Path.Combine(folder, "complete.sha256")) && File.ReadAllText(Path.Combine(folder, "complete.sha256")).Trim() == expected) return cached;
            string parent = Path.GetDirectoryName(folder); Directory.CreateDirectory(parent);
            string archive = folder + ".download";
            bool complete = false;
            string url = "https://github.com/openai/codex/releases/download/rust-v" + Release + "/codex-app-server-package-" + arch + "-pc-windows-msvc.tar.gz";
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try
            {
                progress("OpenAI 연결 구성요소를 준비합니다 (최초 1회, 약 160MB).");
                long expectedSize = arm ? 153395534L : 165654104L;
                await DownloadArchive(url, archive, expectedSize, progress, cancellation);
                cancellation.ThrowIfCancellationRequested();
                progress("다운로드 파일의 무결성을 확인합니다.");
                string actual = await Task.Run(delegate { using (var hash = SHA256.Create()) using (var file = File.OpenRead(archive)) return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "").ToLowerInvariant(); });
                if (actual != expected) { File.Delete(archive); throw new InvalidDataException("구성요소 검증에 실패했습니다. 다운로드를 다시 시도해 주세요."); }
                string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
                if (!File.Exists(tar)) throw new NotSupportedException("Windows 업데이트가 필요합니다. Windows 10 1809 이상 또는 Windows 11을 사용해 주세요.");
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                Directory.CreateDirectory(folder);
                string listing = await Run(tar, "-tzf " + Quote(archive), cancellation);
                string prefix = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
                foreach (string name in listing.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string target = Path.GetFullPath(Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && target != Path.GetFullPath(folder)) throw new InvalidDataException("안전하지 않은 압축 경로입니다.");
                }
                progress("연결 구성요소의 설치를 마무리합니다.");
                await Run(tar, "--no-same-owner --no-same-permissions -xzf " + Quote(archive) + " -C " + Quote(folder), cancellation);
                if (FindExtracted(folder) == null) throw new InvalidDataException("연결 구성요소의 실행 파일을 찾지 못했습니다.");
                File.WriteAllText(Path.Combine(folder, "complete.sha256"), expected);
                complete = true;
                try { File.Delete(archive); } catch (IOException) { }
                return FindExtracted(folder);
            }
            finally
            {
                try { if (!complete && Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        private static RuntimeCommand FindExtracted(string folder)
        {
            if (!Directory.Exists(folder)) return null;
            foreach (var file in Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories))
                if (Path.GetFileName(file).StartsWith("codex-app-server", StringComparison.OrdinalIgnoreCase)) return new RuntimeCommand { Executable = file, Arguments = "--listen stdio://" };
            foreach (var file in Directory.EnumerateFiles(folder, "codex.exe", SearchOption.AllDirectories)) return new RuntimeCommand { Executable = file, Arguments = "app-server" };
            return null;
        }
        private static string Quote(string value) { return "\"" + value.TrimEnd('\\') + "\""; }
        private static async Task<string> Run(string file, string args, CancellationToken cancellation)
        {
            using (var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
                var output = p.StandardOutput.ReadToEndAsync(); var errors = p.StandardError.ReadToEndAsync();
                await Task.Run(delegate { while (!p.WaitForExit(250)) if (cancellation.IsCancellationRequested) { p.Kill(); cancellation.ThrowIfCancellationRequested(); } });
                string result = await output; string detail = await errors;
                if (p.ExitCode != 0) throw new IOException("연결 구성요소 압축을 풀지 못했습니다. " + detail.Trim());
                return result;
            }
        }
        // 완료한 8MiB 경계까지만 재사용합니다. 중간 실패는 해당 청크부터 다시 받아 손상 누적을 막습니다.
        private static async Task DownloadArchive(string url, string file, long length, Action<string> progress, CancellationToken cancellation)
        {
            const long chunk = 8L * 1024 * 1024;
            long offset = File.Exists(file) ? new FileInfo(file).Length : 0;
            if (offset != length) offset = Math.Min(length, offset / chunk * chunk);
            using (var output = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 65536, true))
            {
                output.SetLength(offset); output.Position = offset;
                int lastPercent = -1;
                while (offset < length)
                {
                    long end = Math.Min(offset + chunk, length) - 1;
                    for (int attempt = 0; ; attempt++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var request = (HttpWebRequest)WebRequest.Create(url);
                        request.UserAgent = "LimitBar/" + Program.Version;
                        request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                        request.AddRange(offset, end);
                        try
                        {
                            using (cancellation.Register(request.Abort))
                            {
                                var opening = request.GetResponseAsync();
                                if (await Task.WhenAny(opening, Task.Delay(20000, cancellation)).ConfigureAwait(false) != opening) { request.Abort(); throw new TimeoutException("연결 구성요소 다운로드 연결 시간이 초과되었습니다."); }
                                using (var response = (HttpWebResponse)await opening.ConfigureAwait(false))
                                {
                                    if (response.StatusCode != HttpStatusCode.PartialContent || response.ContentLength != end - offset + 1)
                                        throw new IOException("다운로드 서버의 이어받기 응답을 확인하지 못했습니다.");
                                    string expectedRange = "bytes " + offset + "-" + end + "/" + length;
                                    if (!String.Equals(response.Headers[HttpResponseHeader.ContentRange], expectedRange, StringComparison.OrdinalIgnoreCase)) throw new IOException("다운로드 범위가 일치하지 않습니다.");
                                    using (var input = response.GetResponseStream())
                                    {
                                        output.SetLength(offset); output.Position = offset;
                                        long received = 0; byte[] buffer = new byte[65536];
                                        while (received < end - offset + 1)
                                        {
                                            var reading = input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, end - offset + 1 - received), cancellation);
                                            if (await Task.WhenAny(reading, Task.Delay(20000, cancellation)).ConfigureAwait(false) != reading) { request.Abort(); throw new TimeoutException("다운로드가 멈추어 자동으로 다시 연결합니다."); }
                                            int count = await reading.ConfigureAwait(false);
                                            if (count == 0) throw new IOException("다운로드 연결이 중간에 종료되었습니다.");
                                            await output.WriteAsync(buffer, 0, count, cancellation).ConfigureAwait(false); received += count;
                                            int percent = (int)((offset + received) * 100 / length);
                                            if (percent > lastPercent) { lastPercent = percent; progress("OpenAI 연결 구성요소 다운로드 " + percent + "%"); }
                                        }
                                    }
                                }
                            }
                            offset = end + 1; break;
                        }
                        catch (Exception e)
                        {
                            request.Abort(); cancellation.ThrowIfCancellationRequested();
                            if (!(e is WebException || e is IOException || e is TimeoutException) || attempt >= 3) throw;
                            progress("다운로드를 다시 연결합니다. 완료한 부분은 유지됩니다.");
                        }
                        await Task.Delay(1000 * (attempt + 1), cancellation).ConfigureAwait(false);
                    }
                }
                await output.FlushAsync(cancellation).ConfigureAwait(false);
            }
        }
    }
}
