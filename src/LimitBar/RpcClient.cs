// 공식 app-server와 표준 입출력 JSONL로 통신하는 작은 클라이언트.
// 응답은 요청 ID로, 알림은 method로 분리합니다. UI 조작은 호출자가 UI 스레드로 넘깁니다.
// 모델 생성 요청이나 원문 인증 로그 보관은 하지 않습니다.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Text;
using System.Threading.Tasks;

namespace LimitBar
{
    internal sealed class RpcClient : IDisposable
    {
        private readonly Process process;
        private readonly OwnedProcessJob job;
        internal int ProcessId { get { return process.Id; } }
        private readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        private readonly SemaphoreSlim writer = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private int nextId;
        private bool disposed;
        internal event Action<string, Dictionary<string, object>> Notification;
        internal event Action Disconnected;

        internal RpcClient(RuntimeCommand command, string accountHome)
        {
            Directory.CreateDirectory(accountHome);
            var info = new ProcessStartInfo(command.Executable, command.Arguments)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            info.EnvironmentVariables["CODEX_HOME"] = accountHome;
            // API 키 환경 변수가 ChatGPT 계정 인증을 바꾸지 않도록 보조 프로세스에서만 제외합니다.
            info.EnvironmentVariables.Remove("OPENAI_API_KEY");
            info.EnvironmentVariables.Remove("CODEX_API_KEY");
            process = Process.Start(info);
            job = new OwnedProcessJob(process);
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            // stderr는 막히지 않게 읽되 인증 주소/계정/토큰이 섞인 원문은 보관하지 않습니다.
            DrainErrors(); ReadMessages();
        }
        private async void DrainErrors()
        {
            try { while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) != null) { } }
            catch (Exception) { }
        }
        private async void ReadMessages()
        {
            try
            {
                string line;
                while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    var message = Json.Object(line);
                    object idValue = Json.Get(message, "id");
                    if (idValue != null && !(idValue is string))
                    {
                        int id = Convert.ToInt32(idValue);
                        TaskCompletionSource<Dictionary<string, object>> completion;
                        lock (pending) { if (!pending.TryGetValue(id, out completion)) continue; pending.Remove(id); }
                        if (Json.Get(message, "error") != null) completion.TrySetException(new InvalidOperationException("OpenAI 요청에 실패했습니다. 네트워크 또는 로그인 상태를 확인해 주세요."));
                        else completion.TrySetResult(Json.Child(message, "result") ?? new Dictionary<string, object>());
                    }
                    else
                    {
                        var handler = Notification;
                        if (handler != null) handler(Json.Text(message, "method"), Json.Child(message, "params"));
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                lock (pending)
                {
                    foreach (var completion in pending.Values) completion.TrySetException(new IOException("사용량 연결이 종료되었습니다."));
                    pending.Clear();
                }
                if (!disposed) { var handler = Disconnected; if (handler != null) handler(); }
            }
        }
        // 동시에 요청할 수 있지만 ID별로 완료를 기다립니다. 최대 35초 후 요청만 실패시키고 정리합니다.
        internal async Task<Dictionary<string, object>> Request(string method, object parameters)
        {
            if (disposed) throw new ObjectDisposedException("RpcClient");
            int id = Interlocked.Increment(ref nextId);
            var completion = new TaskCompletionSource<Dictionary<string, object>>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (pending) pending.Add(id, completion);
            try
            {
                await Send(new { id = id, method = method, @params = parameters }).ConfigureAwait(false);
                var timeout = Task.Delay(TimeSpan.FromSeconds(35), lifetime.Token);
                if (await Task.WhenAny(completion.Task, timeout).ConfigureAwait(false) != completion.Task) throw new TimeoutException("서버 응답이 늦습니다. 다시 시도해 주세요.");
                return await completion.Task.ConfigureAwait(false);
            }
            finally { lock (pending) pending.Remove(id); }
        }
        internal Task Notify(string method, object parameters) { return Send(new { method = method, @params = parameters }); }
        // JSON 한 줄이 다른 요청의 쓰기와 섞이지 않도록 세마포어로 표준입력 쓰기를 직렬화합니다.
        private async Task Send(object value)
        {
            await writer.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try { await process.StandardInput.WriteLineAsync(Json.Write(value)).ConfigureAwait(false); await process.StandardInput.FlushAsync().ConfigureAwait(false); }
            finally { writer.Release(); }
        }
        internal async Task Initialize()
        {
            await Request("initialize", new { clientInfo = new { name = "limitbar", title = "LimitBar", version = Program.Version } }).ConfigureAwait(false);
            await Notify("initialized", new { }).ConfigureAwait(false);
        }
        // 표준입력을 닫아 정상 종료를 요청하고 제한 시간 뒤 자기 프로세스/Job만 정리합니다.
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; lifetime.Cancel();
            try { process.StandardInput.Close(); if (!process.WaitForExit(1500)) process.Kill(); } catch (InvalidOperationException) { }
            job.Dispose();
            process.Dispose();
            // 취소 중이던 비동기 작업이 끝나면서 세마포어를 해제합니다.
        }
    }
}
