"""공식 서명된 pythonw.exe와 Windows 기본 API만 사용하는 알림 영역 앱."""
import ctypes as c
from ctypes import wintypes as w
from datetime import datetime
import json
import math
import os
from pathlib import Path
import queue
import struct
import subprocess
import sys
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from quotas import percent, selected, stale

ROOT = Path(os.environ["LOCALAPPDATA"]) / "LimitBar"
DATA = ROOT / "PythonData"
DATA.mkdir(parents=True, exist_ok=True)
CONFIG = json.loads((Path(__file__).parent / "config.json").read_text(encoding="utf-8"))
user = c.WinDLL("user32", use_last_error=True)
shell = c.WinDLL("shell32", use_last_error=True)
gdi = c.WinDLL("gdi32", use_last_error=True)
kernel = c.WinDLL("kernel32", use_last_error=True)
LRESULT = c.c_ssize_t
WNDPROC = c.WINFUNCTYPE(LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)


class WNDCLASS(c.Structure):
    _fields_ = [("style", w.UINT), ("proc", WNDPROC), ("clsExtra", c.c_int), ("wndExtra", c.c_int),
                ("instance", w.HINSTANCE), ("icon", w.HICON), ("cursor", w.HANDLE),
                ("background", w.HBRUSH), ("menu", w.LPCWSTR), ("name", w.LPCWSTR)]


class GUID(c.Structure):
    _fields_ = [("data1", w.DWORD), ("data2", w.WORD), ("data3", w.WORD), ("data4", c.c_byte * 8)]


class NOTIFYICONDATA(c.Structure):
    _fields_ = [("size", w.DWORD), ("hwnd", w.HWND), ("id", w.UINT), ("flags", w.UINT),
                ("callback", w.UINT), ("icon", w.HICON), ("tip", w.WCHAR * 128),
                ("state", w.DWORD), ("stateMask", w.DWORD), ("info", w.WCHAR * 256),
                ("timeout", w.UINT), ("infoTitle", w.WCHAR * 64), ("infoFlags", w.DWORD),
                ("guid", GUID), ("balloonIcon", w.HICON)]


class ICONINFO(c.Structure):
    _fields_ = [("isIcon", w.BOOL), ("x", w.DWORD), ("y", w.DWORD),
                ("mask", w.HBITMAP), ("color", w.HBITMAP)]


class PAINTSTRUCT(c.Structure):
    _fields_ = [("dc", w.HDC), ("erase", w.BOOL), ("rect", w.RECT),
                ("restore", w.BOOL), ("update", w.BOOL), ("reserved", c.c_byte * 32)]


class DRAWITEMSTRUCT(c.Structure):
    _fields_ = [("type", w.UINT), ("id", w.UINT), ("itemId", w.UINT), ("action", w.UINT), ("state", w.UINT),
                ("hwnd", w.HWND), ("dc", w.HDC), ("rect", w.RECT), ("data", c.c_size_t)]


# 64비트 핸들의 잘림을 막기 위해 사용한 Windows API의 인수와 반환형을 명시합니다.
def api(dll, name, result, *args):
    fn = getattr(dll, name)
    fn.restype, fn.argtypes = result, list(args)
    return fn


api(user, "DefWindowProcW", LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
api(user, "CreateWindowExW", w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD,
    c.c_int, c.c_int, c.c_int, c.c_int, w.HWND, w.HMENU, w.HINSTANCE, c.c_void_p)
api(user, "RegisterClassW", w.ATOM, c.POINTER(WNDCLASS))
api(user, "RegisterWindowMessageW", w.UINT, w.LPCWSTR)
api(user, "SendMessageW", LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
api(user, "PostMessageW", w.BOOL, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
api(user, "GetMessageW", w.BOOL, c.POINTER(w.MSG), w.HWND, w.UINT, w.UINT)
api(user, "DispatchMessageW", LRESULT, c.POINTER(w.MSG))
api(user, "TranslateMessage", w.BOOL, c.POINTER(w.MSG))
api(user, "ShowWindow", w.BOOL, w.HWND, c.c_int)
api(user, "SetForegroundWindow", w.BOOL, w.HWND)
api(user, "SetWindowTextW", w.BOOL, w.HWND, w.LPCWSTR)
api(user, "SetTimer", c.c_size_t, w.HWND, c.c_size_t, w.UINT, c.c_void_p)
api(user, "KillTimer", w.BOOL, w.HWND, c.c_size_t)
api(user, "GetDC", w.HDC, w.HWND)
api(user, "ReleaseDC", c.c_int, w.HWND, w.HDC)
api(user, "DestroyIcon", w.BOOL, w.HICON)
api(user, "CreateIconIndirect", w.HICON, c.POINTER(ICONINFO))
api(user, "DrawTextW", c.c_int, w.HDC, w.LPCWSTR, c.c_int, c.POINTER(w.RECT), w.UINT)
api(user, "FillRect", c.c_int, w.HDC, c.POINTER(w.RECT), w.HBRUSH)
api(user, "GetCursorPos", w.BOOL, c.POINTER(w.POINT))
api(user, "SetWindowPos", w.BOOL, w.HWND, w.HWND, c.c_int, c.c_int, c.c_int, c.c_int, w.UINT)
api(user, "SystemParametersInfoW", w.BOOL, w.UINT, w.UINT, c.c_void_p, w.UINT)
api(user, "CreatePopupMenu", w.HMENU)
api(user, "AppendMenuW", w.BOOL, w.HMENU, w.UINT, c.c_size_t, w.LPCWSTR)
api(user, "TrackPopupMenu", w.UINT, w.HMENU, w.UINT, c.c_int, c.c_int, c.c_int, w.HWND, c.c_void_p)
api(user, "DestroyMenu", w.BOOL, w.HMENU)
api(user, "DestroyWindow", w.BOOL, w.HWND)
api(user, "FindWindowW", w.HWND, w.LPCWSTR, w.LPCWSTR)
api(user, "PostQuitMessage", None, c.c_int)
api(user, "BeginPaint", w.HDC, w.HWND, c.POINTER(PAINTSTRUCT))
api(user, "EndPaint", w.BOOL, w.HWND, c.POINTER(PAINTSTRUCT))
api(user, "InvalidateRect", w.BOOL, w.HWND, c.c_void_p, w.BOOL)
api(user, "LoadImageW", w.HANDLE, w.HINSTANCE, w.LPCWSTR, w.UINT, c.c_int, c.c_int, w.UINT)
api(user, "DrawIconEx", w.BOOL, w.HDC, c.c_int, c.c_int, w.HICON, c.c_int, c.c_int, w.UINT, w.HBRUSH, w.UINT)
api(user, "MoveWindow", w.BOOL, w.HWND, c.c_int, c.c_int, c.c_int, c.c_int, w.BOOL)
api(user, "GetClientRect", w.BOOL, w.HWND, c.POINTER(w.RECT))
api(shell, "Shell_NotifyIconW", w.BOOL, w.DWORD, c.POINTER(NOTIFYICONDATA))
api(kernel, "GetModuleHandleW", w.HMODULE, w.LPCWSTR)
api(kernel, "CreateMutexW", w.HANDLE, c.c_void_p, w.BOOL, w.LPCWSTR)
api(kernel, "CloseHandle", w.BOOL, w.HANDLE)
api(gdi, "CreateCompatibleDC", w.HDC, w.HDC)
api(gdi, "CreateCompatibleBitmap", w.HBITMAP, w.HDC, c.c_int, c.c_int)
api(gdi, "CreateDIBSection", w.HBITMAP, w.HDC, c.c_void_p, w.UINT, c.POINTER(c.c_void_p), w.HANDLE, w.DWORD)
api(gdi, "CreateBitmap", w.HBITMAP, c.c_int, c.c_int, w.UINT, w.UINT, c.c_void_p)
api(gdi, "CreateSolidBrush", w.HBRUSH, w.COLORREF)
api(gdi, "SelectObject", w.HANDLE, w.HDC, w.HANDLE)
api(gdi, "DeleteObject", w.BOOL, w.HANDLE)
api(gdi, "DeleteDC", w.BOOL, w.HDC)
api(gdi, "SetBkMode", c.c_int, w.HDC, c.c_int)
api(gdi, "SetTextColor", w.COLORREF, w.HDC, w.COLORREF)
api(gdi, "SetBkColor", w.COLORREF, w.HDC, w.COLORREF)
api(gdi, "GetStockObject", w.HANDLE, c.c_int)
api(gdi, "RoundRect", w.BOOL, w.HDC, c.c_int, c.c_int, c.c_int, c.c_int, c.c_int, c.c_int)
api(gdi, "GetTextExtentPoint32W", w.BOOL, w.HDC, w.LPCWSTR, c.c_int, c.POINTER(w.SIZE))
api(gdi, "CreateFontW", w.HFONT, c.c_int, c.c_int, c.c_int, c.c_int, c.c_int,
    w.DWORD, w.DWORD, w.DWORD, w.DWORD, w.DWORD, w.DWORD, w.DWORD, w.DWORD, w.LPCWSTR)


def rgb(r, green, b):
    return r | green << 8 | b << 16


def color(item, old):
    if old or not item:
        return rgb(145, 155, 168)
    return rgb(255, 100, 100) if item["remaining"] <= 20 else rgb(255, 191, 70) if item["remaining"] <= 50 else rgb(68, 220, 164)


def font(height, weight=400):
    return gdi.CreateFontW(-height, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI")


SURFACE = rgb(17, 19, 24)
CARD = rgb(30, 32, 37)
WHITE = rgb(255, 255, 255)
INK = rgb(227, 227, 227)
MUTED = rgb(176, 180, 189)
BLUE = rgb(138, 180, 248)
BRAND_ICONS = {}
# 트레이 아이콘 ID·표시 이름·공식 마크 파일·아이콘 배경·숫자 색을 한 곳에서 관리합니다.
PROVIDERS = {
    "codex": dict(ident=1, label="Codex", file="openai.ico", background=rgb(24, 30, 40), ink=WHITE),
    "claude": dict(ident=2, label="Claude", file="claude.ico", background=rgb(249, 242, 233), ink=rgb(154, 66, 37)),
    "gemini": dict(ident=3, label="Gemini", file="gemini.ico", background=rgb(24, 30, 40), ink=WHITE),
}
VERSION = "2.5.0"
# 상세창은 서비스당 압축 카드 한 장입니다. 카드 3장이어도 기존(600)보다 낮게 유지합니다.
CARD_TOP, CARD_HEIGHT, CARD_STEP = 56, 140, 150
HEIGHT = CARD_TOP + len(PROVIDERS) * CARD_STEP + 56
FOOTER = "3분마다 자동 갱신\n회색은 확인이 필요한 값입니다"


def brand_icon(provider, pixels):
    key = provider, pixels
    if key not in BRAND_ICONS:
        filename = PROVIDERS[provider]["file"]
        image = user.LoadImageW(None, str(Path(__file__).parent / "assets" / filename), 1, pixels, pixels, 0x10)
        if not image:
            raise c.WinError(c.get_last_error())
        BRAND_ICONS[key] = image
    return BRAND_ICONS[key]


def roundbox(dc, bounds, fill, radius):
    brush = gdi.CreateSolidBrush(fill)
    old_brush = gdi.SelectObject(dc, brush)
    old_pen = gdi.SelectObject(dc, gdi.GetStockObject(8))
    gdi.RoundRect(dc, *bounds, radius * 2, radius * 2)
    gdi.SelectObject(dc, old_pen)
    gdi.SelectObject(dc, old_brush)
    gdi.DeleteObject(brush)


def icon(snapshot, provider, pixels, mode="branded"):
    screen = user.GetDC(None)
    dc = gdi.CreateCompatibleDC(screen)
    bits = c.c_void_p()
    header = c.create_string_buffer(struct.pack("<IiiHHIIiiII", 40, pixels, -pixels, 1, 32, 0, pixels * pixels * 4, 0, 0, 0, 0))
    bitmap = gdi.CreateDIBSection(screen, header, 0, c.byref(bits), None, 0)
    user.ReleaseDC(None, screen)
    previous = gdi.SelectObject(dc, bitmap)

    def rect(x, y, width, height, fill):
        bounds = w.RECT(round(x * pixels / 32), round(y * pixels / 32),
                        round((x + width) * pixels / 32), round((y + height) * pixels / 32))
        brush = gdi.CreateSolidBrush(fill)
        user.FillRect(dc, c.byref(bounds), brush)
        gdi.DeleteObject(brush)

    rect(0, 0, 32, 32, PROVIDERS[provider]["background"])
    old = stale(snapshot) or bool(snapshot.get("error"))
    choice = selected(snapshot)
    text = str(round(choice["remaining"])) if choice else "--"
    logo_size = max(6, round(pixels * (.78 if mode == "logo" else .40)))
    logo_x = (pixels - logo_size) // 2 if mode == "logo" else 0
    logo_y = max(0, (round(pixels * .77) - logo_size) // 2)
    user.DrawIconEx(dc, logo_x, logo_y, brand_icon(provider, logo_size), logo_size, logo_size, 0, None, 3)
    face = font(round(pixels * .64), 700)
    old_font = gdi.SelectObject(dc, face)
    gdi.SetBkMode(dc, 1)
    gdi.SetTextColor(dc, rgb(145, 155, 168) if old else PROVIDERS[provider]["ink"])
    bounds = w.RECT(logo_size, 0, pixels, round(pixels * .77))
    # 작은 알림 영역에서도 세 자리 수가 잘리지 않도록 실제 글자 폭을 확인합니다.
    extent = w.SIZE()
    height = round(pixels * .64)
    while height > 5:
        gdi.GetTextExtentPoint32W(dc, text, len(text), c.byref(extent))
        if extent.cx <= bounds.right - bounds.left:
            break
        height -= 1
        gdi.SelectObject(dc, old_font)
        gdi.DeleteObject(face)
        face = font(height, 700)
        gdi.SelectObject(dc, face)
    if mode != "logo":
        user.DrawTextW(dc, text, -1, c.byref(bounds), 0x1 | 0x4 | 0x20)
    gdi.SelectObject(dc, old_font)
    gdi.DeleteObject(face)
    for name, y in (("short", 23), ("weekly", 27)):
        item = snapshot.get(name)
        rect(0, y, 32, 3, rgb(65, 73, 86))
        if item:
            rect(0, y, 32 * item["remaining"] / 100, 3, color(item, old))
    # 로고의 알파와 GDI 글자의 알파가 섞여 글자만 투명해지는 것을 방지합니다.
    pixels_rgba = (c.c_ubyte * (pixels * pixels * 4)).from_address(bits.value)
    for offset in range(3, len(pixels_rgba), 4):
        pixels_rgba[offset] = 255
    mask = gdi.CreateBitmap(pixels, pixels, 1, 1, c.create_string_buffer(((pixels + 15) // 16 * 2) * pixels))
    info = ICONINFO(True, 0, 0, mask, bitmap)
    result = user.CreateIconIndirect(c.byref(info))
    gdi.SelectObject(dc, previous)
    gdi.DeleteObject(mask)
    gdi.DeleteObject(bitmap)
    gdi.DeleteDC(dc)
    if not result:
        raise c.WinError(c.get_last_error())
    return result


class Tray:
    def __init__(self):
        self.results = queue.Queue()
        self.state = {name: {} for name in PROVIDERS}
        self.icons = {}
        self.busy = False
        self.last_refresh = 0
        self.closed = False
        self.process = None
        self.controls = []
        self.control_colors = {}
        self.texts = {}
        self.brushes = {value: gdi.CreateSolidBrush(value) for value in
                        (SURFACE, CARD, rgb(32, 48, 71), rgb(25, 56, 42), rgb(68, 53, 26))}
        try:
            self.icon_mode = json.loads((DATA / "settings.json").read_text()).get("iconMode", "branded")
        except (OSError, ValueError):
            self.icon_mode = "branded"
        self.instance = kernel.GetModuleHandleW(None)
        self.callback = WNDPROC(self.dispatch)
        self.cls = WNDCLASS(0, self.callback, 0, 0, self.instance, None, None,
                            None, None, "LimitBar.PythonTray")
        if not user.RegisterClassW(c.byref(self.cls)):
            raise c.WinError(c.get_last_error())
        self.taskbar_created = user.RegisterWindowMessageW("TaskbarCreated")
        self.scale = user.GetDpiForSystem() / 96 if hasattr(user, "GetDpiForSystem") else 1
        area = w.RECT()
        user.SystemParametersInfoW(0x30, 0, c.byref(area), 0)
        self.scale = min(self.scale, (area.bottom - area.top - 36) / HEIGHT)
        size = w.RECT(0, 0, self.px(464), self.px(HEIGHT))
        api(user, "AdjustWindowRectExForDpi", w.BOOL, c.POINTER(w.RECT), w.DWORD, w.BOOL, w.DWORD, w.UINT)(
            c.byref(size), 0x00C80000, False, 0x80, round(96 * self.scale))
        self.outer_width, self.outer_height = size.right - size.left, size.bottom - size.top
        self.hwnd = user.CreateWindowExW(0x80, self.cls.name, "LimitBar · 사용량", 0x02C80000,
                                          100, 100, self.outer_width, self.outer_height, None, None, self.instance, None)
        if not self.hwnd:
            raise c.WinError(c.get_last_error())
        # 숨김 자동 시작의 STARTUPINFO를 첫 호출에서 소비해 첫 클릭부터 창을 엽니다.
        user.ShowWindow(self.hwnd, 0)
        # Windows 설정을 바꾸지 않고 이 창의 제목 표시줄만 어두운 색으로 맞춥니다.
        dwm = c.WinDLL("dwmapi")
        set_attribute = api(dwm, "DwmSetWindowAttribute", c.c_long, w.HWND, w.DWORD, c.c_void_p, w.DWORD)
        for attribute, value in ((20, 1), (35, SURFACE), (36, INK)):
            setting = w.DWORD(value)
            set_attribute(self.hwnd, attribute, c.byref(setting), c.sizeof(setting))
        self.fonts = [font(self.px(size), weight) for size, weight in
                      ((22, 600), (13, 400), (17, 600), (11, 400), (12, 500), (28, 600), (14, 600))]
        self.labels = {}
        self.add("STATIC", "사용량 한눈에", 24, 14, 300, 32, face=0)
        for index, provider in enumerate(PROVIDERS):
            y = CARD_TOP + index * CARD_STEP
            fields = self.labels[provider] = {}
            self.add("STATIC", PROVIDERS[provider]["label"], 68, y + 13, 92, 24, face=2, background=CARD)
            fields["checked"] = self.add("STATIC", "", 164, y + 18, 170, 17,
                face=3, foreground=MUTED, background=CARD)
            fields["status"] = self.add("STATIC", "연결 중", 354, y + 18, 64, 18,
                face=3, foreground=BLUE, background=rgb(32, 48, 71), centered=True)
            for name, x, label in (("short", 36, "5시간"), ("weekly", 244, "주간")):
                fields[name + "_title"] = self.add("STATIC", label, x, y + 48, 196, 18, face=4, foreground=MUTED, background=CARD)
                fields[name] = self.add("STATIC", "—", x, y + 64, 196, 36, face=5, background=CARD)
                fields[name + "_reset"] = self.add("STATIC", "확인 중", x, y + 114, 196, 17,
                    face=3, foreground=MUTED, background=CARD)
        bottom = CARD_TOP + len(PROVIDERS) * CARD_STEP
        self.footer = self.add("STATIC", FOOTER, 24, bottom + 4, 244, 38, face=3, foreground=MUTED)
        self.button = self.add("BUTTON", "새로고침", 282, bottom + 2, 162, 40, ident=101, face=6)
        self.paint()
        user.SetTimer(self.hwnd, 1, 1000, None)
        self.refresh()

    def px(self, value):
        return round(value * self.scale)

    def add(self, cls, text, x, y, width, height, ident=0, face=1, foreground=INK,
            background=SURFACE, centered=False):
        style = 0x50000000 | (0x1000B if cls == "BUTTON" else (1 if centered else 0))
        handle = user.CreateWindowExW(0, cls, text, style,
                                      self.px(x), self.px(y), self.px(width), self.px(height),
                                      self.hwnd, ident, self.instance, None)
        self.controls.append((handle, x, y, width, height, face))
        self.control_colors[handle] = foreground, background
        self.texts[handle] = text
        user.SendMessageW(handle, 0x30, self.fonts[face], 1)
        return handle

    def text(self, handle, text):
        if self.texts.get(handle) != text:
            self.texts[handle] = text
            user.SetWindowTextW(handle, text)

    def update_details(self):
        for name, fields in self.labels.items():
            value = self.state[name]
            old = stale(value) or bool(value.get("error"))
            fetched = value.get("fetchedAt")
            checked = datetime.fromtimestamp(fetched).strftime("%H:%M") if fetched else None
            self.text(fields["checked"], checked + " 확인" if checked else "불러오는 중")
            self.text(fields["status"], "확인 중" if self.busy else "확인 필요" if old else "연결됨")
            status_bg = rgb(32, 48, 71) if self.busy else rgb(68, 53, 26) if old else rgb(25, 56, 42)
            status_fg = BLUE if self.busy else rgb(255, 217, 155) if old else rgb(151, 215, 172)
            self.control_colors[fields["status"]] = status_fg, status_bg
            for quota in ("short", "weekly"):
                item = value.get(quota)
                if quota == "short":
                    minutes = item["minutes"] if item else 300
                    self.text(fields["short_title"], f"{minutes / 60:g}시간" if minutes % 60 == 0 else f"{minutes}분")
                self.text(fields[quota], percent(item) if item else "—")
                self.control_colors[fields[quota]] = (MUTED if old or not item else INK), CARD
                reset = item.get("resetsAt") if item else None
                if reset and reset > time.time():
                    minutes = max(1, math.ceil((reset - time.time()) / 60))
                    days, hours, mins = minutes // 1440, minutes % 1440 // 60, minutes % 60
                    relative = f"{days}일 {hours}시간" if days else f"{hours}시간 {mins}분" if hours else f"{mins}분"
                    stamp = datetime.fromtimestamp(math.ceil(reset))
                    clock = stamp.strftime("%H:%M" if stamp.date() == datetime.now().date() else "%m/%d %H:%M")
                    self.text(fields[quota + "_reset"], f"{relative} 후 · {clock}")
                elif item and item["remaining"] >= 100 and not old:
                    self.text(fields[quota + "_reset"], "사용 전 · 가득 참")
                else:
                    self.text(fields[quota + "_reset"], "확인 중" if not fetched else "초기화 확인 필요" if item else "값 미제공")
        errors = [value["error"] for value in self.state.values() if value.get("error")]
        self.text(self.footer, errors[0] if errors else FOOTER)
        self.text(self.button, "확인 중…" if self.busy else "새로고침")
        for handle in self.control_colors:
            user.InvalidateRect(handle, None, False)
        user.InvalidateRect(self.hwnd, None, False)

    def draw_surface(self, dc):
        bounds = w.RECT()
        user.GetClientRect(self.hwnd, c.byref(bounds))
        user.FillRect(dc, c.byref(bounds), self.brushes[SURFACE])
        def box(x, top, width, height, fill, radius):
            roundbox(dc, (self.px(x), self.px(top), self.px(x + width), self.px(top + height)), fill, self.px(radius))
        for index, name in enumerate(PROVIDERS):
            y = CARD_TOP + index * CARD_STEP
            box(20, y, 424, CARD_HEIGHT, CARD, 18)
            status_bg = self.control_colors[self.labels[name]["status"]][1]
            box(346, y + 12, 80, 30, status_bg, 15)
            size = self.px(24)
            user.DrawIconEx(dc, self.px(36), self.px(y + 13), brand_icon(name, size), size, size, 0, None, 3)
            value = self.state[name]
            old = stale(value) or bool(value.get("error"))
            for quota, x in (("short", 36), ("weekly", 244)):
                item = value.get(quota)
                box(x, y + 104, 184, 6, rgb(59, 62, 69), 3)
                if item and item["remaining"] > 0:
                    fill = rgb(154, 160, 166) if old else rgb(242, 184, 181) if item["remaining"] <= 20 else rgb(255, 221, 165) if item["remaining"] <= 50 else BLUE
                    box(x, y + 104, 184 * item["remaining"] / 100, 6, fill, 3)

    def draw_button(self, item):
        dc, rect = item.dc, item.rect
        user.FillRect(dc, c.byref(rect), self.brushes[SURFACE])
        pressed = bool(item.state & 1)
        roundbox(dc, (rect.left, rect.top, rect.right, rect.bottom), rgb(180, 204, 255) if pressed else BLUE, self.px(20))
        previous = gdi.SelectObject(dc, self.fonts[6])
        gdi.SetBkMode(dc, 1)
        gdi.SetTextColor(dc, rgb(6, 46, 111))
        user.DrawTextW(dc, "확인 중…" if self.busy else "새로고침", -1, c.byref(rect), 0x1 | 0x4 | 0x20)
        gdi.SelectObject(dc, previous)

    def refresh(self):
        if self.busy or self.closed:
            return
        self.busy = True
        self.last_refresh = time.monotonic()
        self.update_details()
        self.save()

        def worker():
            try:
                cmd = [str(Path(os.environ["WINDIR"]) / "System32/wsl.exe"),
                       "--distribution", CONFIG["distribution"], "--user", CONFIG["user"],
                       "--exec", "/usr/bin/python3", CONFIG["collector"], "--refresh-claude", CONFIG["workspace"]]
                if self.closed:
                    return
                process = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                           creationflags=subprocess.CREATE_NO_WINDOW)
                self.process = process
                if self.closed:
                    process.terminate()
                try:
                    output, _ = process.communicate(timeout=100)
                except subprocess.TimeoutExpired:
                    process.terminate()
                    process.communicate(timeout=5)
                    raise
                finally:
                    self.process = None
                if process.returncode:
                    raise ValueError("collector failed")
                value = json.loads(output.decode("utf-8"))
                if not isinstance(value, dict) or not isinstance(value.get("codex"), dict) or not isinstance(value.get("claude"), dict):
                    raise ValueError("invalid result")
                if not isinstance(value.get("gemini"), dict):
                    # WSL 쪽 수집기가 아직 2.4.x이면 Gemini만 확인 필요로 둡니다.
                    value["gemini"] = dict(error="Gemini: WSL 수집기(collect.py) 갱신이 필요합니다.")
                self.results.put({name: value[name] for name in PROVIDERS})
            except (OSError, ValueError, subprocess.TimeoutExpired):
                self.results.put({name: dict(error="연결 확인 필요 · 3분 뒤 재시도합니다.") for name in PROVIDERS})
        threading.Thread(target=worker, daemon=True).start()

    def paint(self, force=False):
        pixels = max(16, self.px(16))
        for name, spec in PROVIDERS.items():
            ident, label = spec["ident"], spec["label"]
            value = self.state[name]
            old = stale(value) or bool(value.get("error"))
            short, week = value.get("short"), value.get("weekly")
            short_name = "5시간" if not short or short["minutes"] == 300 else f'{short["minutes"] / 60:g}시간'
            tip = f"{label} · {short_name} {percent(short)} / 주간 {percent(week)}" + (" · 확인 필요" if old else "")
            image = icon(value, name, pixels, self.icon_mode)
            data = NOTIFYICONDATA()
            data.size, data.hwnd, data.id = c.sizeof(data), self.hwnd, ident
            data.flags, data.callback, data.icon, data.tip = 7, 0x8001, image, tip[:127]
            was_present = ident in self.icons
            if not shell.Shell_NotifyIconW(1 if was_present and not force else 0, c.byref(data)):
                if not shell.Shell_NotifyIconW(0, c.byref(data)):
                    user.DestroyIcon(image)
                    raise OSError("tray registration failed")
            if was_present:
                user.DestroyIcon(self.icons[ident])
            self.icons[ident] = image
        self.update_details()
        self.save()

    def save(self):
        # 인증과 계정 식별자는 수집하지 않습니다. 로컬 사용량만 진단에 보관합니다.
        (DATA / "status.json").write_text(json.dumps(dict(pid=os.getpid(), version=VERSION,
            icons=len(PROVIDERS), iconMode=self.icon_mode, busy=self.busy, providers=self.state), ensure_ascii=False), encoding="utf-8")

    def popup(self):
        area = w.RECT()
        user.SystemParametersInfoW(0x30, 0, c.byref(area), 0)
        user.SetWindowPos(self.hwnd, c.c_void_p(-1), max(area.left, area.right - self.outer_width - self.px(12)),
                          max(area.top, area.bottom - self.outer_height - self.px(12)), 0, 0, 1)
        user.ShowWindow(self.hwnd, 5)
        user.SetForegroundWindow(self.hwnd)

    def menu(self):
        menu = user.CreatePopupMenu()
        user.AppendMenuW(menu, 0, 103, " · ".join(spec["label"] for spec in PROVIDERS.values()) + " 잔여량")
        user.AppendMenuW(menu, 0, 101, "지금 새로고침")
        user.AppendMenuW(menu, 0x800, 0, "3분마다 자동 갱신")
        user.AppendMenuW(menu, 8 if self.icon_mode == "branded" else 0, 105, "트레이: 회사 마크 + 잔여 숫자")
        user.AppendMenuW(menu, 8 if self.icon_mode == "logo" else 0, 106, "트레이: 회사 마크 크게")
        user.AppendMenuW(menu, 0x800, 0, "숫자: 단기 잔여량 · 위/아래: 단기/주간")
        user.AppendMenuW(menu, 0, 104, "종료")
        point = w.POINT()
        user.GetCursorPos(c.byref(point))
        user.SetForegroundWindow(self.hwnd)
        command = user.TrackPopupMenu(menu, 0x100 | 0x2, point.x, point.y, 0, self.hwnd, None)
        user.DestroyMenu(menu)
        self.command(command)
        user.PostMessageW(self.hwnd, 0, 0, 0)

    def command(self, command):
        if command == 101:
            self.refresh()
        elif command == 102:
            user.ShowWindow(self.hwnd, 0)
        elif command == 103:
            self.popup()
        elif command in (105, 106):
            self.icon_mode = "branded" if command == 105 else "logo"
            (DATA / "settings.json").write_text(json.dumps(dict(iconMode=self.icon_mode)))
            self.paint()
        elif command == 104:
            self.closed = True
            if self.process and self.process.poll() is None:
                self.process.terminate()
            user.DestroyWindow(self.hwnd)

    def dispatch(self, hwnd, message, wp, lp):
        try:
            if message == 0x14:
                return 1
            if message == 0x138 and hasattr(self, "fonts"):
                foreground, background = self.control_colors.get(lp, (INK, SURFACE))
                gdi.SetTextColor(wp, foreground)
                gdi.SetBkColor(wp, background)
                gdi.SetBkMode(wp, 1)
                return self.brushes.get(background, self.brushes[SURFACE])
            if message == 0xF and hasattr(self, "labels"):
                paint = PAINTSTRUCT()
                dc = user.BeginPaint(hwnd, c.byref(paint))
                try:
                    self.draw_surface(dc)
                finally:
                    user.EndPaint(hwnd, c.byref(paint))
                return 0
            if message == 0x2B and wp == 101:
                self.draw_button(c.cast(lp, c.POINTER(DRAWITEMSTRUCT)).contents)
                return 1
            if message == 0x8001:
                event = lp & 0xFFFF
                if event in (0x202, 0x203, 0x400, 0x401):
                    self.popup()
                elif event in (0x205, 0x7B):
                    self.menu()
                return 0
            if message == 0x8002:
                self.popup()
                return 0
            if message == 0x113:
                repaint = False
                try:
                    value = self.results.get_nowait()
                    for name, item in value.items():
                        if item.get("error"):
                            self.state[name]["error"] = item["error"]
                        else:
                            self.state[name] = item
                    self.busy = False
                    repaint = True
                except queue.Empty:
                    pass
                if repaint or int(time.monotonic()) % 30 == 0:
                    self.paint()
                if time.monotonic() - self.last_refresh >= 180:
                    self.refresh()
                return 0
            if message == self.taskbar_created:
                self.paint(force=True)
                return 0
            if message in (0x7E, 0x2E0):
                self.scale = user.GetDpiForSystem() / 96
                if hasattr(self, "labels"):
                    self.paint()
            if message == 0x111:
                self.command(wp & 0xFFFF)
                return 0
            if message == 0x10:
                user.ShowWindow(hwnd, 0)
                return 0
            if message == 0x2:
                user.KillTimer(hwnd, 1)
                for ident, image in self.icons.items():
                    data = NOTIFYICONDATA()
                    data.size, data.hwnd, data.id = c.sizeof(data), hwnd, ident
                    shell.Shell_NotifyIconW(2, c.byref(data))
                    user.DestroyIcon(image)
                for item in self.fonts:
                    gdi.DeleteObject(item)
                for brush in self.brushes.values():
                    gdi.DeleteObject(brush)
                for image in BRAND_ICONS.values():
                    user.DestroyIcon(image)
                user.PostQuitMessage(0)
                return 0
        except Exception as error:
            # 원문 응답과 예외 내용 대신 종류만 보관합니다.
            (DATA / "error.txt").write_text(type(error).__name__, encoding="utf-8")
        return user.DefWindowProcW(hwnd, message, wp, lp)

    def run(self):
        message = w.MSG()
        while user.GetMessageW(c.byref(message), None, 0, 0) > 0:
            user.TranslateMessage(c.byref(message))
            user.DispatchMessageW(c.byref(message))


if __name__ == "__main__":
    try:
        if hasattr(user, "SetProcessDpiAwarenessContext"):
            api(user, "SetProcessDpiAwarenessContext", w.BOOL, c.c_void_p)(c.c_void_p(-4))
        if "--exit" in sys.argv or "--refresh" in sys.argv:
            hwnd = user.FindWindowW("LimitBar.PythonTray", None)
            if hwnd:
                user.PostMessageW(hwnd, 0x111, 104 if "--exit" in sys.argv else 101, 0)
            sys.exit(0)
        if "--self-test" in sys.argv:
            assert c.sizeof(NOTIFYICONDATA) == 976
            assert c.sizeof(DRAWITEMSTRUCT) == 64
            resources = api(user, "GetGuiResources", w.DWORD, w.HANDLE, w.DWORD)
            current = api(kernel, "GetCurrentProcess", w.HANDLE)()
            # Windows가 처음 사용하는 글꼴·그리기 자원을 캐시한 뒤 누수량을 비교합니다.
            def render_checks():
                for provider in PROVIDERS:
                    for mode in ("branded", "logo"):
                        for pixels in (16, 20, 24, 28, 32):
                            for remaining in (0, 20, 50, 79, 100):
                                sample = dict(fetchedAt=time.time(), short=dict(remaining=remaining), weekly=None)
                                image = icon(sample, provider, pixels, mode)
                                assert image and user.DestroyIcon(image)
            render_checks()
            before = resources(current, 0)
            render_checks()
            assert resources(current, 0) <= before + 2
            print(f"PASS: Win64 tray ABI, {len(PROVIDERS) * 50} provider/mode/DPI/percentage icons, GDI handle cleanup")
            sys.exit(0)
        mutex = kernel.CreateMutexW(None, False, "Local\\LimitBar.PythonTray.Main")
        if c.get_last_error() == 183:
            hwnd = user.FindWindowW("LimitBar.PythonTray", None)
            user.PostMessageW(hwnd, 0x8002, 0, 0)
        else:
            app = Tray()
            if "--show" in sys.argv:
                app.popup()
            app.run()
        kernel.CloseHandle(mutex)
    except Exception as error:
        (DATA / "error.txt").write_text(type(error).__name__, encoding="utf-8")
        raise
