"""인증 자료 없이 사용량과 수신 시각만 검증하는 공통 함수."""
import math
import time
from datetime import datetime


def number(value):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        raise ValueError("invalid number")
    return value


def window(used, minutes, reset=None):
    used = number(used)
    if not 0 <= used <= 100:
        raise ValueError("invalid percentage")
    if isinstance(reset, str):
        reset = datetime.fromisoformat(reset.replace("Z", "+00:00")).timestamp()
    if reset is not None and not 0 < number(reset) <= 253402300799:
        raise ValueError("invalid reset")
    return dict(remaining=100 - used, minutes=minutes, resetsAt=reset)


def codex_snapshot(result, now=None):
    bucket = (result.get("rateLimitsByLimitId") or {}).get("codex")
    if bucket is None:
        bucket = result.get("rateLimits") or {}
        if bucket.get("limitId") not in (None, "codex"):
            raise ValueError("wrong quota bucket")
    output = dict(fetchedAt=now if now is not None else time.time(), short=None, weekly=None)
    for name in ("primary", "secondary"):
        item = bucket.get(name)
        if not item:
            continue
        minutes = number(item.get("windowDurationMins"))
        if minutes <= 0 or minutes != int(minutes):
            raise ValueError("invalid window")
        if minutes > 10080:
            continue
        value = window(item.get("usedPercent"), int(minutes), item.get("resetsAt"))
        if minutes == 10080:
            output["weekly"] = value
        elif output["short"] is None or minutes < output["short"]["minutes"]:
            output["short"] = value
    if not output["short"] and not output["weekly"]:
        raise ValueError("missing quotas")
    return output


def claude_snapshot(limits, fetched_at, cache=False):
    output = dict(fetchedAt=number(fetched_at), short=None, weekly=None)
    for name, target, minutes in (("five_hour", "short", 300), ("seven_day", "weekly", 10080)):
        item = limits.get(name)
        if item:
            output[target] = window(item.get("utilization" if cache else "used_percentage"), minutes, item.get("resets_at"))
    if not output["short"] and not output["weekly"]:
        raise ValueError("missing quotas")
    return output


def stale(snapshot, now=None):
    if not snapshot or not snapshot.get("fetchedAt"):
        return True
    now = time.time() if now is None else now
    age = now - snapshot["fetchedAt"]
    return age > 600 or age < -60 or any(
        item and item.get("resetsAt") is not None and item["resetsAt"] <= now
        for item in (snapshot.get("short"), snapshot.get("weekly"))
    )


def selected(snapshot):
    return (snapshot.get("short") or snapshot.get("weekly")) if snapshot else None


def percent(item):
    return f'{item["remaining"]:g}%' if item else "확인 불가"
