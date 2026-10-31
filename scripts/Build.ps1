# 개발용 빌드입니다. 사용자 EXE가 PowerShell에 의존한다는 뜻은 아닙니다.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = Join-Path $root 'releases'
[void][IO.Directory]::CreateDirectory($output)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$executable = Join-Path $output 'LimitBar.exe'
$arguments = @('/nologo','/target:winexe','/platform:anycpu','/optimize+',
    "/out:$executable",('/win32icon:' + (Join-Path $root 'assets\LimitBar.ico')),
    ('/win32manifest:' + (Join-Path $root 'src\LimitBar\app.manifest')),
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    ('/resource:' + (Join-Path $root 'assets\LimitBar.ico') + ',LimitBar.Icon'),
    ('/resource:' + (Join-Path $root 'LICENSE') + ',LimitBar.License'),
    ('/resource:' + (Join-Path $root 'third_party\Codex-LICENSE.txt') + ',Codex.License'),
    ('/resource:' + (Join-Path $root 'third_party\Codex-NOTICE.txt') + ',Codex.Notice'))
$arguments += @(Get-ChildItem (Join-Path $root 'src\LimitBar') -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
$hash = (Get-FileHash $executable -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path ($executable + '.sha256') -Value ($hash + '  LimitBar.exe') -Encoding ASCII
Write-Output ('Built: ' + $executable)
if ($Test) {
    $reports = Join-Path $root 'artifacts\tests'
    [void][IO.Directory]::CreateDirectory($reports)
    $report = Join-Path $reports 'self-test.json'
    $validation = Join-Path $reports 'build-validation.json'
    # 이전 보고서를 이번 EXE의 통과로 오인하지 않도록 해시와 실행 여부를 따로 기록합니다.
    if (Test-Path $report) { Move-Item $report (Join-Path $reports 'previous-self-test.json') -Force }
    $result = [ordered]@{ sha256 = $hash; compiled = $true; execution = 'not-run'; passed = $false }
    try {
        $process = Start-Process $executable -ArgumentList ('--self-test --report "' + $report + '"') -Wait -PassThru
        $result.execution = 'started'
        $result.passed = ($process.ExitCode -eq 0 -and (Test-Path $report))
        if (!$result.passed) { throw 'Self-test failed; inspect artifacts/tests/self-test.json.' }
        Get-Content $report
    } catch {
        if ($result.execution -eq 'not-run') { $result.execution = 'launch-failed' }
        throw
    } finally {
        $result | ConvertTo-Json | Set-Content $validation -Encoding UTF8
    }
}
