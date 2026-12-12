"""WSL에서 공식 Codex·Antigravity 조회와 Claude의 로컬 사용량 캐시만 읽습니다."""
import json
import os
from pathlib import Path
import pty
import selectors
import shutil
import signal
import subprocess
import sys
import time

from quotas import claude_snapshot, codex_snapshot, gemini_snapshot

DATA = Path.home() / ".local/share/limitbar-tray"


def refresh_claude(workspace):
    """모델 요청 없이 공식 /usage 화면만 열어 앱의 사용량 캐시를 갱신합니다."""
    cli = shutil.which("claude") or "/usr/local/bin/claude"
    config_file = Path.home() / ".claude.json"
    config = json.loads(config_file.read_text())
    # 이미 사용자가 신뢰한 작업 폴더에서만 실행하며 추가 승인은 자동 응답하지 않습니다.
    if not (config.get("projects", {}).get(workspace) or {}).get("hasTrustDialogAccepted"):
        return
    before = (config.get("cachedUsageUtilization") or {}).get("fetchedAtMs", 0)
    master, slave = pty.openpty()
    process = subprocess.Popen([cli, "--permission-mode", "default", "--ax-screen-reader", "/usage"],
                               cwd=workspace, stdin=slave, stdout=slave, stderr=slave)
    os.close(slave)
    selector = selectors.DefaultSelector()
    selector.register(master, selectors.EVENT_READ)
    try:
        deadline = time.monotonic() + 35
        while process.poll() is None and time.monotonic() < deadline:
            if selector.select(.4):
                try:
                    os.read(master, 65536)  # 개인 화면 텍스트는 보관하지 않습니다.
                except OSError:
                    break
            try:
                latest = json.loads(config_file.read_text()).get("cachedUsageUtilization") or {}
                if latest.get("fetchedAtMs", 0) > before:
                    return
            except (OSError, ValueError):
                pass
    finally:
        selector.close()
        os.close(master)
        if process.poll() is None:
            process.terminate()
        try:
            process.wait(timeout=3)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()


def codex():
    executable = shutil.which("codex") or str(Path.home() / ".local/bin/codex")
    env = os.environ.copy()
    for name in ("OPENAI_API_KEY", "CODEX_API_KEY"):
        env.pop(name, None)
    proc = subprocess.Popen([executable, "app-server"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            stderr=subprocess.DEVNULL, env=env, bufsize=0)
    selector = selectors.DefaultSelector()
    selector.register(proc.stdout, selectors.EVENT_READ)
    buffer = b""

    def send(value):
        proc.stdin.write((json.dumps(value) + "\n").encode())
        proc.stdin.flush()

    def request(ident, method, params):
        nonlocal buffer
        send(dict(id=ident, method=method, params=params))
        deadline = time.monotonic() + 25
        while time.monotonic() < deadline:
            while b"\n" in buffer:
                line, buffer = buffer.split(b"\n", 1)
                message = json.loads(line)
                if message.get("id") != ident:
                    continue
                if "error" in message:
                    raise ValueError("request failed")
                return message.get("result") or {}
            if not selector.select(max(0, deadline - time.monotonic())):
                break
            chunk = os.read(proc.stdout.fileno(), 65536)
            if not chunk:
                raise OSError("connection closed")
            buffer += chunk
        raise TimeoutError("request timed out")

    try:
        request(1, "initialize", dict(clientInfo=dict(name="limitbar", title="LimitBar", version="2.5.0")))
        send(dict(method="initialized", params={}))
        account = request(2, "account/read", dict(refreshToken=False)).get("account") or {}
        if account.get("type") != "chatgpt":
            return dict(error="Codex에서 ChatGPT 계정 로그인이 필요합니다.")
        return codex_snapshot(request(3, "account/rateLimits/read", None))
    finally:
        selector.close()
        proc.stdin.close()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            proc.terminate()
            try:
                proc.wait(timeout=2)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()


def claude():
    candidates = []
    try:
        bridge = json.loads((DATA / "claude-status.json").read_text())
        candidates.append(claude_snapshot(bridge["rate_limits"], bridge["fetchedAt"]))
    except (OSError, ValueError, KeyError, TypeError):
        pass
    try:
        # 토큰·계정 필드를 반환하거나 복사하지 않고 사용량 필드만 선택합니다.
        cache = json.loads((Path.home() / ".claude.json").read_text()).get("cachedUsageUtilization") or {}
        candidates.append(claude_snapshot(cache["utilization"], cache["fetchedAtMs"] / 1000, cache=True))
    except (OSError, ValueError, KeyError, TypeError):
        pass
    return max(candidates, key=lambda item: item["fetchedAt"]) if candidates else dict(error="Claude Code에서 /usage로 사용량을 확인해 주세요.")


def gemini():
    """Antigravity CLI의 공식 `usage` 하위명령만 실행합니다. 모델 요청·로그인 시도는 하지 않습니다."""
    executable = shutil.which("agy") or str(Path.home() / ".local/bin/agy")
    if not os.path.exists(executable):
        return dict(error="Gemini: agy(Antigravity CLI) 설치를 확인해 주세요.")
    # 새 프로세스 그룹으로 시작해 시간 초과 때 이 조회가 만든 프로세스만 함께 정리합니다.
    process = subprocess.Popen([executable, "usage", "--json"], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                               stderr=subprocess.DEVNULL, cwd=str(Path.home()), start_new_session=True)
    try:
        output, _ = process.communicate(timeout=25)
    except subprocess.TimeoutExpired:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        process.communicate()
        return dict(error="Gemini 연결을 확인해 주세요. 3분 뒤 재시도합니다.")
    try:
        usage = json.loads(output)
    except ValueError:
        usage = None
    if process.returncode or not isinstance(usage, dict) or usage.get("status") != "SUCCESS":
        return dict(error="Gemini: 터미널에서 agy login 상태를 확인해 주세요.")
    try:
        # 버킷 id·계정 설명은 버리고 잔여율·창·초기화 시각만 사용합니다.
        return gemini_snapshot(usage)
    except (KeyError, TypeError, ValueError):
        return dict(error="Gemini 사용량 형식을 확인할 수 없습니다. agy 업데이트를 확인해 주세요.")


def bridge():
    raw = json.load(sys.stdin)
    limits = raw.get("rate_limits") or {}
    if not limits:
        print("Claude · 사용량 수신 대기")
        return
    snapshot = claude_snapshot(limits, time.time())
    # 상태 표시줄 입력에는 개인 작업 정보도 있으므로 한도 두 개만 저장합니다.
    safe = {name: {key: limits[name].get(key) for key in ("used_percentage", "resets_at")}
            for name in ("five_hour", "seven_day") if limits.get(name)}
    DATA.mkdir(parents=True, exist_ok=True)
    temp = DATA / f"claude-status.{os.getpid()}.tmp"
    temp.write_text(json.dumps(dict(rate_limits=safe, fetchedAt=snapshot["fetchedAt"])))
    temp.replace(DATA / "claude-status.json")
    values = [f'{snapshot[name]["remaining"]:g}%' for name in ("short", "weekly") if snapshot[name]]
    print("Claude 남음 · " + " / ".join(values))


if __name__ == "__main__":
    if "--statusline" in sys.argv:
        try:
            bridge()
        except (OSError, ValueError, KeyError, TypeError):
            print("Claude · 사용량 확인 필요")
    else:
        if "--refresh-claude" in sys.argv:
            try:
                refresh_claude(sys.argv[sys.argv.index("--refresh-claude") + 1])
            except (OSError, ValueError, IndexError):
                pass
        try:
            gemini_result = gemini()
        except OSError:
            gemini_result = dict(error="Gemini 연결을 확인해 주세요. 3분 뒤 재시도합니다.")
        result = dict(claude=claude(), gemini=gemini_result)
        try:
            result["codex"] = codex()
        except (OSError, ValueError, TypeError, TimeoutError):
            result["codex"] = dict(error="Codex 연결을 확인해 주세요. 3분 뒤 재시도합니다.")
        print(json.dumps(result, ensure_ascii=False))
