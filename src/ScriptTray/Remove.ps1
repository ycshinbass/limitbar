<#
알려진 앱 파일과 해당 등록만 제거합니다.
모르는 사용자 파일·설정/캐시·공유 Codex 인증은 삭제하지 않습니다.
대상이 표준 설치 경로일 때만 현재 실행본의 종료 이벤트를 사용합니다.
#>
param(
    [string]$Destination=(Join-Path $env:LOCALAPPDATA 'LimitBar\App'),
    [switch]$NoShortcuts
)
$ErrorActionPreference='Stop'
$target=[IO.Path]::GetFullPath($Destination).TrimEnd('\')
$standard=[IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'LimitBar\App')).TrimEnd('\')
if(!(Test-Path (Join-Path $target 'LimitBar.ps1')) -or !(Test-Path (Join-Path $target 'LimitBar.Protocol.ps1'))){throw 'This is not a LimitBar app folder.'}
if($target -eq $standard){
    try{$event=[Threading.EventWaitHandle]::OpenExisting('Local\LimitBar.Stop');try{[void]$event.Set()}finally{$event.Dispose()}}catch [Threading.WaitHandleCannotBeOpenedException]{}
    try{
        $mutex=[Threading.Mutex]::OpenExisting('Local\LimitBar.Main')
        try{try{$acquired=$mutex.WaitOne(10000)}catch [Threading.AbandonedMutexException]{$acquired=$true};if(!$acquired){throw 'Close LimitBar before removing it.'};$mutex.ReleaseMutex()}finally{$mutex.Dispose()}
    }catch [Threading.WaitHandleCannotBeOpenedException]{}
}
$run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$key=Get-Item $run -ErrorAction SilentlyContinue
$value=if($key){$key.GetValue('LimitBar')}else{$null}
if($value -and $value.Contains((Join-Path $target 'LimitBar.vbs'))){Remove-ItemProperty $run -Name 'LimitBar'}
if(!$NoShortcuts){
    $shell=New-Object -ComObject WScript.Shell
    try{
        foreach($place in @([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Programs'))){
            $path=Join-Path $place 'LimitBar.lnk'
            if(Test-Path $path){
                $link=$shell.CreateShortcut($path)
                try{if($link.Arguments.Contains((Join-Path $target 'LimitBar.vbs'))){Remove-Item -LiteralPath $path}}finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)}
            }
        }
    }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
}
# 알고 있는 앱 파일만 제거합니다. 계정이나 모르는 사용자 파일은 지우지 않습니다.
foreach($name in @('LimitBar.ps1','LimitBar.Protocol.ps1','Install.ps1','Remove.ps1','LimitBar.vbs','LimitBar.ico','LimitBar.svg','LimitBar.png','사용안내.html','버전.txt','LICENSE.txt','Codex-LICENSE.txt','Codex-NOTICE.txt')){
    $file=Join-Path $target $name
    if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}
}
if(@(Get-ChildItem -LiteralPath $target -Force).Count -eq 0){Remove-Item -LiteralPath $target}
Write-Output 'LimitBar app removed. Account and user data were not removed.'
