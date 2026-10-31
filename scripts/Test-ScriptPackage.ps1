# 임시 설치/가짜 사용자 자료로 검사합니다. 실제 앱/계정/바로가기는 건드리지 않습니다.
param([string]$PackagePath)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$PackagePath){$PackagePath=Join-Path $root '배포용 파일 모음\LimitBar-2.1.1-설치형.zip'}
$report=Join-Path $root 'artifacts\script-package-test.json'
$temp=Join-Path $env:TEMP ('LimitBar-PackageTest-'+[Guid]::NewGuid().ToString('N'))
$checks=[Collections.Generic.List[string]]::new()
function Read-Startup {
    $key=Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    return [string]$key.GetValue('LimitBar')
}
$beforeStartup=Read-Startup
$beforePolicy=(Get-ExecutionPolicy -List|ConvertTo-Json -Compress)
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($PackagePath,$temp)
    $bundle=Join-Path $temp 'LimitBar_Setup';$app=Join-Path $bundle 'app'
    $cmd=Get-Content (Join-Path $bundle '설치.cmd') -Raw
    foreach($c in $cmd.ToCharArray()){if([int]$c -lt 32 -and [int]$c -notin @(9,10,13)){throw 'Invalid control character in setup.cmd.'}}
    if(!$cmd.Contains('%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe') -or !$cmd.Contains('-File "%~dp0app\Install.ps1"')){throw 'Setup command path mismatch.'}
    $checks.Add('CMD starts the standard PowerShell -File installer with quoted paths')
    $manifest=Get-Content (Join-Path $bundle 'files.sha256.json') -Encoding UTF8 -Raw|ConvertFrom-Json
    foreach($prop in $manifest.PSObject.Properties){
        $actual=(Get-FileHash (Join-Path $bundle $prop.Name) -Algorithm SHA256).Hash.ToLowerInvariant()
        if($actual -ne $prop.Value){throw 'Package manifest hash mismatch.'}
    }
    $checks.Add('Extracted ZIP manifest hashes match')
    $destination=Join-Path $temp 'installed'
    & (Join-Path $app 'Install.ps1') -Destination $destination -NoLaunch -NoShortcuts|Out-Null
    foreach($file in Get-ChildItem $app -File){
        if((Get-FileHash $file.FullName).Hash -ne (Get-FileHash (Join-Path $destination $file.Name)).Hash){throw 'Installed payload mismatch.'}
    }
    & (Join-Path $app 'Install.ps1') -Destination $destination -NoLaunch -NoShortcuts|Out-Null
    $checks.Add('Isolated installation and repeat update copy all payload and licenses')
    $fixtures=Join-Path $temp 'fixtures'
    $p=Start-Process (Join-Path $PSHOME 'powershell.exe') -ArgumentList ('-NoProfile -STA -File "'+(Join-Path $destination 'LimitBar.ps1')+'" -SelfTest -SelfTestDirectory "'+$fixtures+'"') -Wait -PassThru
    if($p.ExitCode -ne 0){throw 'Installed tray self-test failed.'}
    if((Get-Content (Join-Path $fixtures 'self-test-script.txt') -Raw) -notlike 'PASS:*'){throw 'Fresh tray test report missing.'}
    $checks.Add('Installed tray self-test: percent-free wide digits, colors, 10 DPI/layouts, popup, events, parser')
    Remove-Item (Join-Path $app '버전.txt')
    $incomplete=Join-Path $temp 'must-not-exist';$rejected=$false
    try { & (Join-Path $app 'Install.ps1') -Destination $incomplete -NoLaunch -NoShortcuts|Out-Null }catch{$rejected=$true}
    if(!$rejected -or (Test-Path $incomplete)){throw 'Incomplete extraction modified destination.'}
    $checks.Add('Incomplete package rejected before any install or stop action')
    $sentinel=Join-Path $destination 'keep-user-file.txt'
    Set-Content $sentinel 'Keep user files' -Encoding UTF8
    & (Join-Path $destination 'Remove.ps1') -Destination $destination -NoShortcuts|Out-Null
    if(!(Test-Path $sentinel) -or (Test-Path (Join-Path $destination 'LimitBar.ps1'))){throw 'Uninstaller deleted unknown files or kept known app payload.'}
    $checks.Add('Isolated uninstall removes known app files and preserves unknown user data')
    if((Read-Startup) -ne $beforeStartup){throw 'Isolated tests changed autostart.'}
    if((Get-ExecutionPolicy -List|ConvertTo-Json -Compress) -ne $beforePolicy){throw 'Execution policy changed.'}
    $checks.Add('Existing autostart and all execution-policy scopes unchanged')
    # 다운로드 출처가 있는 파일의 일반 -File 정책 차단이 유지되는지 검사합니다.
    # 표시는 검사용 임시 파일에만 붙이고 지우거나 우회 실행하지 않습니다.
    if((Get-ExecutionPolicy) -in @('RemoteSigned','AllSigned')) {
        Set-Content -LiteralPath (Join-Path $app 'Install.ps1') -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" -Encoding ASCII
        $errorFile=Join-Path $temp 'origin-error.txt'
        $p=Start-Process (Join-Path $PSHOME 'powershell.exe') -ArgumentList ('-NoProfile -STA -File "'+(Join-Path $app 'Install.ps1')+'" -Destination "'+(Join-Path $temp 'origin-test')+'" -NoLaunch -NoShortcuts') -RedirectStandardError $errorFile -Wait -PassThru
        if($p.ExitCode -eq 0 -or (Test-Path (Join-Path $temp 'origin-test'))){throw 'Downloaded-script enforcement did not stop installation.'}
        $checks.Add('Downloaded-origin installer remains blocked under signature policy; no origin removal or bypass')
    }
    [void][IO.Directory]::CreateDirectory((Split-Path $report))
    @{passed=$true;checks=@($checks);validationScope='Local isolated install/update and rendering. Recipient/downloaded-PC execution not guaranteed.'}|ConvertTo-Json -Depth 4|Set-Content $report -Encoding UTF8
    Get-Content $report
}catch{
    [void][IO.Directory]::CreateDirectory((Split-Path $report))
    @{passed=$false;checks=@($checks);error=$_.Exception.Message}|ConvertTo-Json -Depth 4|Set-Content $report -Encoding UTF8
    throw
}finally{
    if(Test-Path $temp){Remove-Item -LiteralPath $temp -Recurse -Force}
}
