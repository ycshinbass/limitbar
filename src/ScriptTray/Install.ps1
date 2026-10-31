<#
기존 정책을 유지하는 사용자 범위 설치기입니다.
전체 파일을 먼저 확인하고 표준 앱 경로의 기존 실행본만 정상 종료합니다.
테스트는 Destination/NoLaunch/NoShortcuts로 실제 설치·바로가기·계정과 분리합니다.
#>
param(
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'LimitBar\App'),
    [switch]$NoLaunch,
    [switch]$NoShortcuts,
    [switch]$AutoStart
)
$ErrorActionPreference = 'Stop'
$payload = @('LimitBar.ps1','LimitBar.Protocol.ps1','Install.ps1','Remove.ps1',
    'LimitBar.vbs','LimitBar.ico','LimitBar.svg','LimitBar.png','사용안내.html','버전.txt',
    'LICENSE.txt','Codex-LICENSE.txt','Codex-NOTICE.txt')
# 파일 누락부터 검사합니다. 불완전한 압축 해제로 기존 앱이 먼저 종료/변경되지 않게 합니다.
foreach($name in $payload) {
    if(!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $name) -PathType Leaf)) {
        throw ('Missing package file: '+$name+'. Extract the entire ZIP first.')
    }
}
$source=[IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$target=[IO.Path]::GetFullPath($Destination).TrimEnd('\')
$standard=[IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'LimitBar\App')).TrimEnd('\')
if($target -ne $source) {
    if($target -eq $standard) {
        try {
            $stop=[Threading.EventWaitHandle]::OpenExisting('Local\LimitBar.Stop')
            try{[void]$stop.Set()}finally{$stop.Dispose()}
        } catch [Threading.WaitHandleCannotBeOpenedException] { }
        try {
            $mutex=[Threading.Mutex]::OpenExisting('Local\LimitBar.Main')
            try {
                try{$acquired=$mutex.WaitOne(10000)}catch [Threading.AbandonedMutexException]{$acquired=$true}
                if(!$acquired){throw 'Close LimitBar before installing.'}
                $mutex.ReleaseMutex()
            }finally{$mutex.Dispose()}
        } catch [Threading.WaitHandleCannotBeOpenedException] { }
    }
    [void][IO.Directory]::CreateDirectory($target)
    foreach($name in $payload){Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $target $name) -Force}
}
$wscript=Join-Path $env:WINDIR 'System32\wscript.exe'
$launcher=Join-Path $target 'LimitBar.vbs'
if(!$NoShortcuts) {
    $shell=New-Object -ComObject WScript.Shell
    try {
        foreach($location in @([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Programs'))) {
            $link=$shell.CreateShortcut((Join-Path $location 'LimitBar.lnk'))
            try {
                $link.TargetPath=$wscript; $link.Arguments='"'+$launcher+'"'
                $link.WorkingDirectory=$target; $link.IconLocation=(Join-Path $target 'LimitBar.ico')
                $link.Description='LimitBar - Codex usage limits'; $link.Save()
            }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)}
        }
    }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
}
# 자동 시작은 선택 사항입니다. 업데이트 시 기존 사용자 선택은 그대로 둡니다.
if($AutoStart) {
    $run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if(!(Test-Path $run)){[void](New-Item $run -Force)}
    New-ItemProperty $run -Name 'LimitBar' -Value ('"'+$wscript+'" "'+$launcher+'"') -PropertyType String -Force|Out-Null
}
if(!$NoLaunch) {
    $main=Join-Path $target 'LimitBar.ps1'
    $p=Start-Process (Join-Path $PSHOME 'powershell.exe') -ArgumentList ('-NoProfile -STA -WindowStyle Hidden -File "'+$main+'"') -WindowStyle Hidden -PassThru
    try{if($p.WaitForExit(1500) -and $p.ExitCode -ne 0){throw 'Files installed, but Windows did not start the tray. See the included guide.'}}finally{$p.Dispose()}
}
Write-Output 'LimitBar installed. Use the LimitBar desktop shortcut. No security policy was changed.'
