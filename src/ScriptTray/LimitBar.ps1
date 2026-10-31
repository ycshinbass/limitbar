<#
스크립트 설치형의 UI·아이콘·Windows 이벤트·자체 검사입니다.
C# 개발판과 달리 1분 조회/상주 연결을 유지합니다.
설치된 사용자 계정과 상태 자료를 공개 파일로 복사하지 마세요.
#>
param([switch]$SelfTest, [string]$SelfTestDirectory)
$ErrorActionPreference = 'Stop'

# 기존 PowerShell 실행 정책을 그대로 따르며 신뢰/정책 설정을 변경하지 않습니다.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies 'System.Windows.Forms.dll' -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LimitBarNative {
 [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
 [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls,string title);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp);
}
public sealed class LimitBarDisplayWatcher : System.Windows.Forms.NativeWindow, IDisposable {
 private delegate void WinEventProc(IntPtr hook,uint ev,IntPtr hwnd,int obj,int child,uint thread,uint time);
 [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min,uint max,IntPtr module,WinEventProc proc,uint pid,uint thread,uint flags);
 [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
 [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
 private IntPtr hook,taskbar;
 private readonly WinEventProc callback;
 private readonly uint taskbarCreated;
 public event EventHandler Changed;
 public bool HookAttached { get { return hook != IntPtr.Zero; } }
 public LimitBarDisplayWatcher() {
  callback = OnWinEvent;
  taskbarCreated = RegisterWindowMessage("TaskbarCreated");
  CreateHandle(new System.Windows.Forms.CreateParams { Caption="LimitBar.DisplayEvents", Style=unchecked((int)0x80000000) });
  AttachTaskbar();
 }
 private void AttachTaskbar() {
  if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook=IntPtr.Zero; }
  taskbar=LimitBarNative.FindWindow("Shell_TrayWnd",null);
  if (taskbar != IntPtr.Zero) {
   uint pid; GetWindowThreadProcessId(taskbar,out pid);
   hook=SetWinEventHook(0x800B,0x800B,IntPtr.Zero,callback,pid,0,0);
  }
 }
 private void SignalChange() { var handler=Changed; if(handler != null) handler(this,EventArgs.Empty); }
 private void OnWinEvent(IntPtr h,uint ev,IntPtr hwnd,int obj,int child,uint thread,uint time) {
  if(hwnd == taskbar && obj == 0 && child == 0) SignalChange();
 }
 protected override void WndProc(ref System.Windows.Forms.Message m) {
  base.WndProc(ref m);
  if((uint)m.Msg == taskbarCreated && taskbarCreated != 0) { AttachTaskbar(); SignalChange(); }
  else if(m.Msg == 0x1A || m.Msg == 0x7E || m.Msg == 0x2E0) SignalChange();
 }
 public void Dispose() {
  if(hook != IntPtr.Zero) { UnhookWinEvent(hook); hook=IntPtr.Zero; }
  DestroyHandle();
 }
}
'@
try { [void][LimitBarNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) }
catch { [void][LimitBarNative]::SetProcessDPIAware() }
[Windows.Forms.Application]::EnableVisualStyles()

$programDir = $PSScriptRoot
$appDir = if ($SelfTest -and $SelfTestDirectory) { $SelfTestDirectory } else { Join-Path $env:LOCALAPPDATA 'LimitBar\Data' }
[void][IO.Directory]::CreateDirectory($appDir)
$runPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'LimitBar'
$script:usage = $null
$script:lastError = '서버 확인 중'
$script:backend = $null
$script:nextPoll = [DateTime]::UtcNow
$script:stale = $true
$script:icon = $null
$script:showPercent = $true
try {
    $saved = Get-Content (Join-Path $appDir 'settings.json') -Raw -ErrorAction Stop | ConvertFrom-Json
    if ($saved.showPercent -is [bool]) { $script:showPercent = $saved.showPercent }
} catch { }
$script:closing = $false
$created = $false
$mutexName = if ($SelfTest) { 'Local\LimitBar.Test' } else { 'Local\LimitBar.Main' }
$mutex = [Threading.Mutex]::new($true, $mutexName, [ref]$created)
if (!$created) { $mutex.Dispose(); exit }
$quitEvent = [Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::AutoReset,'Local\LimitBar.Stop')

function Get-IconLayout([double]$height,[double]$dpi) {
    if ($height -gt 0 -and $dpi -gt 0 -and ($height*96.0/$dpi) -lt 40) { return 'small' }
    return 'default'
}
# 실제 DPI/작업표시줄 크기는 시작 시 또는 Windows 변경 알림 후에만 읽습니다.
function Get-TaskbarMetrics {
    $hwnd = [LimitBarNative]::FindWindow('Shell_TrayWnd',$null)
    $dpi = if ($hwnd -ne [IntPtr]::Zero) { [double][LimitBarNative]::GetDpiForWindow($hwnd) } else { 0 }
    if ($dpi -le 0) {
        $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero)
        try { $dpi = [double]$g.DpiX } finally { $g.Dispose() }
    }
    $rect = [LimitBarNative+Rect]::new()
    $height = 0
    if ($hwnd -ne [IntPtr]::Zero -and [LimitBarNative]::GetWindowRect($hwnd,[ref]$rect)) {
        $height = [Math]::Min(($rect.Right-$rect.Left),($rect.Bottom-$rect.Top))
    }
    $pixels = [Math]::Max(16,[Math]::Min(128,[int][Math]::Round(16*$dpi/96)))
    return [pscustomobject]@{dpi=$dpi; pixels=$pixels; layout=(Get-IconLayout $height $dpi); taskbarPixels=$height}
}
$script:iconMetrics = Get-TaskbarMetrics

function Get-Now { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
function Get-Percent($quota) {
    if ($null -eq $quota) { return '확인 불가' }
    return ([double]$quota.remaining).ToString('0.#', [Globalization.CultureInfo]::InvariantCulture) + '%'
}
function Get-QuotaColor($quota, [bool]$old) {
    if ($null -eq $quota -or $old) { return [Drawing.Color]::FromArgb(145,155,168) }
    if ($quota.remaining -le 20) { return [Drawing.Color]::FromArgb(255,100,100) }
    if ($quota.remaining -le 50) { return [Drawing.Color]::FromArgb(255,191,70) }
    return [Drawing.Color]::FromArgb(68,220,164)
}
function Test-Usage($value) {
    if ($null -eq $value -or $value.ok -ne $true -or $value.fetchedAt -le 0 -or
        $value.fetchedAt -gt ((Get-Now) + 60) -or ($null -eq $value.fiveHour -and $null -eq $value.weekly)) { return $false }
    foreach ($q in @($value.fiveHour, $value.weekly)) {
        if ($null -ne $q -and ($null -eq $q.remaining -or [double]::IsNaN([double]$q.remaining) -or
            [double]::IsInfinity([double]$q.remaining) -or $q.remaining -lt 0 -or $q.remaining -gt 100)) { return $false }
    }
    return $true
}
# 캐시가 있다고 현재 값은 아닙니다. 오류/180초 경과/초기화 시각 경과를 확인합니다.
function Test-Stale {
    if ($null -eq $script:usage -or $script:lastError -or ((Get-Now) - $script:usage.fetchedAt) -gt 180) { return $true }
    foreach ($q in @($script:usage.fiveHour, $script:usage.weekly)) {
        if ($null -ne $q -and $null -ne $q.resetsAt -and $q.resetsAt -le (Get-Now)) { return $true }
    }
    return $false
}
function New-QuotaBitmap([int]$size) {
    $bitmap = if ($script:showPercent) { New-PercentBitmap $size } else { [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb) }
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.ScaleTransform($size / 32.0, $size / 32.0)
        $track = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(75,84,98))
        try {
            $quotas = @($script:usage.fiveHour,$script:usage.weekly)
            for ($i = 0; $i -lt 2; $i++) {
                $y = if (!$script:showPercent) { @(2,19)[$i] } elseif ($script:iconMetrics.layout -eq 'default') { @(23,28)[$i] } else { @(20,27)[$i] }
                $height = if (!$script:showPercent) { 11 } elseif ($script:iconMetrics.layout -eq 'default') { 4 } else { 5 }
                $graphics.FillRectangle($track,0,$y,29,$height)
                $graphics.FillRectangle($track,29,($y+1),3,($height-2))
                $fill = [Drawing.SolidBrush]::new((Get-QuotaColor $quotas[$i] $script:stale))
                try {
                    if ($null -eq $quotas[$i]) { $graphics.FillRectangle($fill,8,($y+2),12,1) }
                    else { $graphics.FillRectangle($fill,[single]1,[single]($y+1),[single](27*$quotas[$i].remaining/100),[single]($height-2)) }
                } finally { $fill.Dispose() }
            }
            if ($script:stale) {
                $warning = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255,191,70))
                try { $graphics.FillRectangle($warning,27,15,4,4) } finally { $warning.Dispose() }
            }
        } finally { $track.Dispose() }
    } finally { $graphics.Dispose() }
    return $bitmap
}
# 트레이 전용 문자열입니다. 상세창 Get-Percent의 %는 제거하지 않습니다.
function Get-PercentIconText($quota) {
    if ($null -eq $quota) { return '--' }
    return ([double]$quota.remaining).ToString('0', [Globalization.CultureInfo]::InvariantCulture)
}
# 논리 32픽셀에서 숫자 경로를 비율 유지해 그립니다. % 공간을 숫자에 돌려주고 막대는 별도 함수에서 유지합니다.
function New-PercentBitmap([int]$size) {
    $bitmap = [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $family = [Drawing.FontFamily]::new('Arial')
    $transform = [Drawing.Drawing2D.Matrix]::new()
    $outline = [Drawing.Pen]::new([Drawing.Color]::FromArgb(230,20,24,30),1.5)
    $fill = [Drawing.SolidBrush]::new((Get-QuotaColor $script:usage.fiveHour $script:stale))
    try {
        $graphics.ScaleTransform($size / 32.0, $size / 32.0)
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $large = $script:iconMetrics.layout -eq 'default'
        $text = Get-PercentIconText $script:usage.fiveHour
        $path.AddString($text,$family,[int][Drawing.FontStyle]::Bold,[single]24,[Drawing.PointF]::new(0,0),[Drawing.StringFormat]::GenericTypographic)
        $bounds = $path.GetBounds()
        $maxWidth = 31.0
        $maxHeight = if ($large) { 22.0 } else { 18.5 }
        $scale = [Math]::Min($maxWidth/$bounds.Width,$maxHeight/$bounds.Height)
        $transform.Translate(-$bounds.X,-$bounds.Y)
        $path.Transform($transform)
        $transform.Reset(); $transform.Scale($scale,$scale)
        $path.Transform($transform)
        $areaHeight = if ($large) { 23.0 } else { 19.5 }
        $offsetX = (32-$bounds.Width*$scale)/2
        $transform.Reset(); $transform.Translate([single]$offsetX,[single](($areaHeight-$bounds.Height*$scale)/2))
        $path.Transform($transform)
        $graphics.DrawPath($outline,$path)
        $graphics.FillPath($fill,$path)
    } finally {
        $fill.Dispose(); $outline.Dispose(); $transform.Dispose()
        $family.Dispose(); $path.Dispose(); $graphics.Dispose()
    }
    return $bitmap
}
function ConvertTo-TrayIcon([Drawing.Bitmap]$bitmap) {
    # ICO 스트림을 만들어 Icon이 자신의 네이티브 핸들을 소유/해제하도록 합니다.
    $png = [IO.MemoryStream]::new()
    $ico = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($ico)
    try {
        $bitmap.Save($png,[Drawing.Imaging.ImageFormat]::Png)
        $bytes = $png.ToArray()
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]1)
        $writer.Write([byte]$bitmap.Width); $writer.Write([byte]$bitmap.Height); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$bytes.Length); $writer.Write([uint32]22); $writer.Write($bytes)
        $writer.Flush(); $ico.Position = 0
        $loaded = [Drawing.Icon]::new($ico,[Drawing.Size]::new($bitmap.Width,$bitmap.Height))
        try { return $loaded.Clone() } finally { $loaded.Dispose() }
    } finally { $bitmap.Dispose(); $png.Dispose(); $writer.Dispose(); $ico.Dispose() }
}
function Get-StartupEnabled {
    try {
        $values = Get-ItemProperty -Path $runPath -ErrorAction Stop
        return $null -ne $values.PSObject.Properties[$runName]
    } catch { return $false }
}

$form = [Windows.Forms.Form]::new()
$form.SuspendLayout()
$form.AutoScaleDimensions = [Drawing.SizeF]::new(96,96)
$form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::Dpi
$form.Text = 'LimitBar · ChatGPT 사용량'
if (Test-Path (Join-Path $programDir 'LimitBar.ico')) { $form.Icon = [Drawing.Icon]::new((Join-Path $programDir 'LimitBar.ico')) }
$form.Font = [Drawing.Font]::new('Malgun Gothic',10)
$form.BackColor = [Drawing.Color]::FromArgb(24,30,40)
$form.ForeColor = [Drawing.Color]::FromArgb(235,241,248)
$form.FormBorderStyle = 'FixedToolWindow'
$form.ShowInTaskbar = $false
$form.TopMost = $true
$form.StartPosition = 'Manual'
$form.ClientSize = [Drawing.Size]::new(364,380)
$grid = [Windows.Forms.TableLayoutPanel]::new()
$grid.Dock = 'Fill'
$grid.Padding = [Windows.Forms.Padding]::new(20)
$grid.Margin = [Windows.Forms.Padding]::new(0)
$grid.ColumnCount = 2
$grid.RowCount = 15
[void]$grid.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new([Windows.Forms.SizeType]::Percent,66))
[void]$grid.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new([Windows.Forms.SizeType]::Percent,34))
foreach ($height in @(36,24,6,28,10,24,12,28,10,24,10,24,38,32,28)) {
    [void]$grid.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Absolute,$height))
}
function New-PopupLabel([string]$text,[single]$points=10) {
    $label = [Windows.Forms.Label]::new()
    $label.Text = $text
    $label.Dock = 'Fill'
    $label.Margin = [Windows.Forms.Padding]::new(0)
    $label.AutoSize = $false
    $label.AutoEllipsis = $true
    $label.TextAlign = 'MiddleLeft'
    $label.Font = [Drawing.Font]::new('Malgun Gothic',$points)
    return $label
}
function Add-PopupCell($control,[int]$row,[int]$column=0,[int]$span=1) {
    $grid.Controls.Add($control,$column,$row)
    if ($span -gt 1) { $grid.SetColumnSpan($control,$span) }
}
$title = New-PopupLabel 'LimitBar' 18
$title.Font = [Drawing.Font]::new('Segoe UI',18,[Drawing.FontStyle]::Bold)
Add-PopupCell $title 0 0 2
$subtitle = New-PopupLabel 'ChatGPT 사용량 트레이' 9
$subtitle.ForeColor = [Drawing.Color]::FromArgb(161,174,193)
Add-PopupCell $subtitle 1 0 2
$numbers = @(); $bars = @(); $resets = @()
for ($i=0; $i -lt 2; $i++) {
    $row = @(3,7)[$i]
    $label = New-PopupLabel @('5시간 한도','주간 한도')[$i]
    Add-PopupCell $label $row
    $number = New-PopupLabel '' 13
    $number.Font = [Drawing.Font]::new('Malgun Gothic',13,[Drawing.FontStyle]::Bold)
    $number.TextAlign = 'MiddleRight'
    Add-PopupCell $number $row 1
    $bar = [Windows.Forms.Panel]::new()
    $bar.Dock = 'Fill'
    $bar.Margin = [Windows.Forms.Padding]::new(0)
    $bar.BackColor = [Drawing.Color]::FromArgb(55,64,80)
    $bar.Tag = $i
    $bar.Add_Paint({
        param($sender,$e)
        $quota = @($script:usage.fiveHour,$script:usage.weekly)[[int]$sender.Tag]
        if ($null -ne $quota) {
            $brush = [Drawing.SolidBrush]::new((Get-QuotaColor $quota $script:stale))
            try { $e.Graphics.FillRectangle($brush,[single]0,[single]0,[single]($sender.Width*$quota.remaining/100),[single]$sender.Height) }
            finally { $brush.Dispose() }
        }
    })
    Add-PopupCell $bar ($row+1) 0 2
    $reset = New-PopupLabel '' 9
    $reset.ForeColor = [Drawing.Color]::FromArgb(161,174,193)
    Add-PopupCell $reset ($row+2) 0 2
    $numbers += $number; $bars += $bar; $resets += $reset
}
$accountLabel = New-PopupLabel '로그인 상태 확인 중' 9
$accountLabel.ForeColor = [Drawing.Color]::FromArgb(161,174,193)
Add-PopupCell $accountLabel 11 0 2
$status = New-PopupLabel '' 8.5
Add-PopupCell $status 12 0 2
$loginButton = [Windows.Forms.Button]::new()
$loginButton.Dock = 'Fill'
$loginButton.Margin = [Windows.Forms.Padding]::new(0,0,8,0)
$loginButton.FlatStyle = 'Flat'
$loginButton.BackColor = [Drawing.Color]::FromArgb(34,91,76)
$loginButton.Text = 'ChatGPT 로그인'
$loginButton.Font = [Drawing.Font]::new('Malgun Gothic',9)
$loginButton.Add_Click({ Start-ChatGPTLogin })
Add-PopupCell $loginButton 13
$refresh = [Windows.Forms.Button]::new()
$refresh.Dock = 'Fill'
$refresh.Margin = [Windows.Forms.Padding]::new(0)
$refresh.FlatStyle = 'Flat'
$refresh.BackColor = [Drawing.Color]::FromArgb(43,54,69)
$refresh.Text = '새로고침'
$refresh.Font = [Drawing.Font]::new('Malgun Gothic',9)
$refresh.Add_Click({ Start-UsagePoll })
Add-PopupCell $refresh 13 1
$hint = New-PopupLabel '숫자: 5시간 / 위 막대: 5시간 / 아래 막대: 주간' 8
$hint.ForeColor = [Drawing.Color]::FromArgb(161,174,193)
Add-PopupCell $hint 14 0 2
$form.Controls.Add($grid)
$form.Add_Deactivate({ $form.Hide() })
$form.Add_FormClosing({ param($sender,$e)
    if ($e.CloseReason -eq [Windows.Forms.CloseReason]::UserClosing) { $e.Cancel = $true; $form.Hide() }
})
$form.ResumeLayout($false)

$tray = [Windows.Forms.NotifyIcon]::new()
$menu = [Windows.Forms.ContextMenuStrip]::new()
$detailsItem = $menu.Items.Add('사용량 자세히')
$detailsItem.Add_Click({ Show-UsagePopup })
$refreshItem = $menu.Items.Add('지금 새로고침')
$refreshItem.Add_Click({ Start-UsagePoll })
$percentItem = [Windows.Forms.ToolStripMenuItem]::new('아이콘에 5시간 잔여율 표시')
$percentItem.CheckOnClick = $true
$percentItem.Checked = $script:showPercent
$percentItem.Add_CheckedChanged({
    $script:showPercent = $percentItem.Checked
    if (!$SelfTest) {
        try {
            @{showPercent=$script:showPercent} | ConvertTo-Json -Compress | Set-Content (Join-Path $appDir 'settings.json') -Encoding UTF8 -ErrorAction Stop
        } catch { [Windows.Forms.MessageBox]::Show('숫자 표시 설정을 저장하지 못했습니다.','LimitBar') | Out-Null }
    }
    Update-UsageUI
    if (!$SelfTest) { Save-Status }
})
[void]$menu.Items.Add($percentItem)
$loginItem = $menu.Items.Add('ChatGPT 로그인 / 계정 변경')
$loginItem.Add_Click({ Start-ChatGPTLogin })
$helpItem = $menu.Items.Add('사용 방법')
$helpItem.Add_Click({ Start-Process (Join-Path $programDir '사용안내.html') })
$startupItem = [Windows.Forms.ToolStripMenuItem]::new('윈도우 시작 시 실행')
$startupItem.Checked = Get-StartupEnabled
$startupItem.Add_Click({
    try {
        if (Get-StartupEnabled) { Remove-ItemProperty -Path $runPath -Name $runName -ErrorAction Stop }
        else {
            $command = '"' + (Join-Path $env:WINDIR 'System32\wscript.exe') + '" "' + (Join-Path $programDir 'LimitBar.vbs') + '"'
            New-ItemProperty -Path $runPath -Name $runName -Value $command -PropertyType String -Force -ErrorAction Stop | Out-Null
        }
        $startupItem.Checked = Get-StartupEnabled
    } catch { [Windows.Forms.MessageBox]::Show('자동 실행 설정을 변경하지 못했습니다.','LimitBar') | Out-Null }
})
[void]$menu.Items.Add($startupItem)
$settingsItem = $menu.Items.Add('알림 영역 표시 설정')
$settingsItem.Add_Click({ Start-Process 'ms-settings:taskbar' })
[void]$menu.Items.Add([Windows.Forms.ToolStripSeparator]::new())
$exitItem = $menu.Items.Add('종료')
$exitItem.Add_Click({ $script:closing = $true; [Windows.Forms.Application]::ExitThread() })
$tray.ContextMenuStrip = $menu
$tray.Add_MouseClick({ param($sender,$e)
    if ($e.Button -eq [Windows.Forms.MouseButtons]::Left) {
        if ($form.Visible) { $form.Hide() } else { Show-UsagePopup }
    }
})


function Update-UsageUI {
    $script:stale = Test-Stale
    $newIcon = ConvertTo-TrayIcon (New-QuotaBitmap $script:iconMetrics.pixels)
    $tray.Icon = $newIcon
    if ($null -ne $script:icon) { $script:icon.Dispose() }
    $script:icon = $newIcon
    $text = 'LimitBar · ' + $(if ($script:iconMetrics.layout -eq 'small') { '작은형' } else { '기본형' })
    if ($script:stale) { $text += ' (확인 필요)' }
    $text += "`n5시간 $(Get-Percent $script:usage.fiveHour) · 주간 $(Get-Percent $script:usage.weekly)"
    $tray.Text = $text.Substring(0,[Math]::Min(63,$text.Length))
    $quotas = @($script:usage.fiveHour,$script:usage.weekly)
    for ($i = 0; $i -lt 2; $i++) {
        $q = $quotas[$i]
        $numbers[$i].Text = Get-Percent $q
        $numbers[$i].ForeColor = Get-QuotaColor $q $script:stale
        if ($null -eq $q -or $null -eq $q.resetsAt) { $resets[$i].Text = '초기화 시각 확인 불가' }
        elseif ($q.resetsAt -le (Get-Now)) { $resets[$i].Text = '초기화 시각 경과 · 서버 확인 필요' }
        else { $resets[$i].Text = '초기화 ' + [DateTimeOffset]::FromUnixTimeSeconds($q.resetsAt).LocalDateTime.ToString('M월 d일 (ddd) HH:mm') }
        $bars[$i].Invalidate()
    }
    $last = '아직 조회된 값 없음'
    if ($null -ne $script:usage) { $last = '마지막 확인 ' + [DateTimeOffset]::FromUnixTimeSeconds($script:usage.fetchedAt).LocalDateTime.ToString('M/d HH:mm:ss') }
    if ($script:lastError) { $status.Text = $script:lastError + "`n" + $last }
    elseif ($script:stale) { $status.Text = '확인 필요 · ' + $last }
    else { $status.Text = '1분마다 갱신 · ' + $last }
    $status.ForeColor = if ($script:stale) { [Drawing.Color]::FromArgb(255,191,70) } else { [Drawing.Color]::FromArgb(161,174,193) }
    $refresh.Enabled = !$script:quotaPending
    $refreshItem.Enabled = $refresh.Enabled
    $refresh.Text = if ($refresh.Enabled) { '새로고침' } else { '확인 중…' }
}
function Show-UsagePopup {
    Update-UsageUI
    $form.Show()
    $area = [Windows.Forms.Screen]::FromPoint([Windows.Forms.Cursor]::Position).WorkingArea
    $form.Location = [Drawing.Point]::new(($area.Right-$form.Width-12),($area.Bottom-$form.Height-12))
    $form.Activate()
}
# 로컬 상태/캐시는 사용자 데이터입니다. 공개 ZIP이나 이슈에 자동 첨부하지 않습니다.
function Save-Status {
    try {
        @{version='2.1.1-script'; usage=$script:usage; stale=(Test-Stale); error=$script:lastError; checkedAt=(Get-Now); pid=$PID; showPercent=$script:showPercent; fiveHourText=(Get-PercentIconText $script:usage.fiveHour); backend='windows-native'; loggedIn=$script:authenticated; display=$script:iconMetrics; displayDetection='windows-events'; taskbarHook=$displayWatcher.HookAttached} |
            ConvertTo-Json -Depth 6 -Compress | Set-Content (Join-Path $appDir 'status.json') -Encoding UTF8
    } catch { }
}
. (Join-Path $programDir 'LimitBar.Protocol.ps1')
# Windows의 화면/배율/설정 알림과 Explorer 위치 변경을 받습니다.
# 여러 알림은 단발 타이머로 합치고, 유휴 상태에서는 DPI를 반복 조회하지 않습니다.
$displayWatcher = [LimitBarDisplayWatcher]::new()
$displayTimer = [Windows.Forms.Timer]::new()
$displayTimer.Interval = 250
$displayTimer.Add_Tick({
    $displayTimer.Stop()
    $metrics = Get-TaskbarMetrics
    if ($metrics.dpi -ne $script:iconMetrics.dpi -or $metrics.layout -ne $script:iconMetrics.layout) {
        $script:iconMetrics = $metrics
        Update-UsageUI
        if (!$SelfTest) { Save-Status }
    }
})
$displayWatcher.Add_Changed({ $displayTimer.Stop(); $displayTimer.Start() })
$timer = [Windows.Forms.Timer]::new()
$timer.Interval = 250
$timer.Add_Tick({
    if ($quitEvent.WaitOne(0)) { [Windows.Forms.Application]::ExitThread(); return }
    Invoke-BackendTick
})

try {
    if ($SelfTest) {
        $displayTimer.Stop()
        $script:testDisplayTicks = 0
        $displayTimer.Add_Tick({ $script:testDisplayTicks++ })
        foreach ($msg in @(0x1A,0x7E,0x2E0)) {
            [void][LimitBarNative]::PostMessage($displayWatcher.Handle,$msg,[IntPtr]::Zero,[IntPtr]::Zero)
        }
        [Windows.Forms.Application]::DoEvents()
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt 600) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }
        if ($script:testDisplayTicks -ne 1 -or $displayTimer.Enabled) { throw 'Display event coalescing/no-polling check failed' }
        if (!$displayWatcher.HookAttached) { throw 'Taskbar location event hook failed' }
        if (!(Test-OfficialLoginUrl 'https://auth.openai.com/oauth/authorize?test=1') -or
            (Test-OfficialLoginUrl 'http://auth.openai.com/login') -or
            (Test-OfficialLoginUrl 'https://auth.openai.com.evil.example/login') -or
            (Test-OfficialLoginUrl 'file:///C:/test')) { throw 'Official login URL validation failed' }
        $quotaResult = @{rateLimits=@{limitId='codex'; primary=@{usedPercent=36; windowDurationMins=300}; secondary=@{usedPercent=57; windowDurationMins=10080}}}
        $normalized = Convert-QuotaResult $quotaResult
        if ($normalized.fiveHour.remaining -ne 64 -or $normalized.weekly.remaining -ne 43) { throw 'RPC quota conversion failed' }
        $quotaResult.rateLimits.secondary = $null
        if ($null -ne (Convert-QuotaResult $quotaResult).weekly) { throw 'Missing weekly quota invented' }
        foreach ($n in @(0,20)) {
            if ((Get-QuotaColor @{remaining=$n} $false).ToArgb() -ne [Drawing.Color]::FromArgb(255,100,100).ToArgb()) { throw 'Red threshold failed' }
        }
        foreach ($n in @(20.01,50)) {
            if ((Get-QuotaColor @{remaining=$n} $false).ToArgb() -ne [Drawing.Color]::FromArgb(255,191,70).ToArgb()) { throw 'Yellow threshold failed' }
        }
        foreach ($n in @(50.01,100)) {
            if ((Get-QuotaColor @{remaining=$n} $false).ToArgb() -ne [Drawing.Color]::FromArgb(68,220,164).ToArgb()) { throw 'Green threshold failed' }
        }
        $script:usage = @{ok=$true; fetchedAt=(Get-Now); fiveHour=@{remaining=64; resetsAt=((Get-Now)+3600)}; weekly=@{remaining=43; resetsAt=((Get-Now)+86400)}}
        $script:lastError = ''
        if (!(Test-Usage $script:usage) -or (Get-Percent $null) -ne '확인 불가' -or (Get-Percent $script:usage.fiveHour) -ne '64%') { throw 'Self-test failed' }
        $iconFile = [IO.File]::Create((Join-Path $appDir 'test-icon.ico'))
        try {
            Update-UsageUI
            $script:icon.Save($iconFile)
        } finally { $iconFile.Dispose() }
        if ($numbers[1].Text -ne '43%') { throw 'UI values failed' }
        foreach ($case in @(@{value=0; text='0'},@{value=20; text='20'},@{value=100; text='100'})) {
            if ((Get-PercentIconText @{remaining=$case.value}) -ne $case.text) { throw 'Percent icon text failed' }
        }
        if ((Get-PercentIconText $null) -ne '--') { throw 'Missing percent icon text failed' }
        $originalSetting = $script:showPercent
        $percentItem.Checked = $false
        if ($script:showPercent) { throw 'Percent option off failed' }
        $percentItem.Checked = $true
        if (!$script:showPercent) { throw 'Percent option on failed' }
        $percentItem.Checked = $originalSetting
        $realMetrics = $script:iconMetrics
        foreach ($percent in @(100,125,150,175,200)) {
            $dpi = 96*$percent/100.0
            foreach ($layout in @('small','default')) {
                $logicalHeight = if ($layout -eq 'small') { 32 } else { 48 }
                if ((Get-IconLayout ($logicalHeight*$dpi/96) $dpi) -ne $layout) { throw 'DPI layout selection failed' }
                $px = [int][Math]::Round(16*$dpi/96)
                $script:iconMetrics = [pscustomobject]@{dpi=$dpi;pixels=$px;layout=$layout}
                $image = New-QuotaBitmap $px
                try {
                    if ($image.Width -ne $px -or $image.Height -ne $px) { throw 'DPI pixel size failed' }
                    $image.Save((Join-Path $appDir "preview-$layout-$percent.png"))
                } finally { $image.Dispose() }
                $nativeIcon = ConvertTo-TrayIcon (New-QuotaBitmap $px)
                try { if ($nativeIcon.Width -ne $px) { throw 'Native icon size mismatch' } } finally { $nativeIcon.Dispose() }
            }
        }
        $script:iconMetrics = [pscustomobject]@{dpi=192;pixels=32;layout='default'}
        $glyph = New-PercentBitmap 32
        try {
            $left=32; $right=-1
            for($y=0;$y -lt 23;$y++) { for($x=0;$x -lt 32;$x++) {
                $c=$glyph.GetPixel($x,$y)
                if($c.A -gt 180 -and $c.G -gt ($c.R+30) -and $c.G -gt $c.B){$left=[Math]::Min($left,$x);$right=[Math]::Max($right,$x)}
            } }
            if(($right-$left+1) -lt 27){throw 'Digits do not use the freed percent area'}
        } finally { $glyph.Dispose() }
        $script:iconMetrics = $realMetrics
        foreach ($size in @(16,32,256)) {
            $bitmap = New-QuotaBitmap $size
            try { $bitmap.Save((Join-Path $appDir "icon-$size.png")) } finally { $bitmap.Dispose() }
            $bitmap = New-PercentBitmap $size
            try { $bitmap.Save((Join-Path $appDir "percent-$size.png")) } finally { $bitmap.Dispose() }
        }
        $script:usage.fiveHour.remaining = -1
        if (Test-Usage $script:usage) { throw 'Invalid percentage accepted' }
        $script:usage.fiveHour.remaining = 64
        $script:usage.fetchedAt = (Get-Now)-200
        if (!(Test-Stale)) { throw 'Stale data accepted' }
        $script:usage.fetchedAt = Get-Now
        for ($cycle=0; $cycle -lt 3; $cycle++) {
            $form.Show(); Update-UsageUI; [Windows.Forms.Application]::DoEvents()
            $grid.PerformLayout()
            foreach ($bar in $bars) {
                if ($bar.Width -lt ($grid.ClientSize.Width-$grid.Padding.Horizontal-8)) { throw 'Bar layout width failed' }
                foreach ($label in $grid.Controls) {
                    if ($label -is [Windows.Forms.Label] -and $label.Bounds.IntersectsWith($bar.Bounds)) { throw 'Popup label covers usage bar' }
                }
            }
            $form.Hide()
        }
        $form.Show(); [Windows.Forms.Application]::DoEvents()
        $preview = [Drawing.Bitmap]::new($form.Width,$form.Height)
        try {
            $form.DrawToBitmap($preview,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height))
            $preview.Save((Join-Path $appDir 'popup-preview.png'))
        } finally { $preview.Dispose(); $form.Hide() }
        'PASS: popup layout after repeated open/refresh, Windows display events, taskbar location hook, one-shot debounce (no DPI polling), automatic DPI/layout (100/125/150/175/200%, small/default), native icon sizes, official login URLs, native RPC quota mapping, color thresholds (20/50), combined icon and toggle, percentages, missing/error/stale states, icon ownership, popup rendering' | Set-Content (Join-Path $appDir 'self-test-script.txt')
    } else {
        try {
            $cached = Get-Content (Join-Path $appDir 'usage-cache.json') -Raw -ErrorAction Stop | ConvertFrom-Json
            if (Test-Usage $cached) { $script:usage = $cached }
        } catch { }
        Update-UsageUI
        $tray.Visible = $true
        $timer.Start()
        [Windows.Forms.Application]::Run()
    }
} finally {
    $script:closing = $true
    $timer.Stop(); $timer.Dispose()
    $displayTimer.Stop(); $displayTimer.Dispose()
    $displayWatcher.Dispose()
    $tray.Visible = $false; $tray.Dispose()
    if ($null -ne $script:icon) { $script:icon.Dispose() }
    $form.Dispose(); $menu.Dispose()
    Stop-Backend
    $quitEvent.Dispose()
    $mutex.ReleaseMutex(); $mutex.Dispose()
}
