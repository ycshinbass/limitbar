<#
공식 Codex app-server와 연결하는 스크립트 구현입니다.
같은 Windows 사용자의 Codex 인증/환경을 공유합니다. 로그인 변경은 Codex에도 영향을 줄 수 있습니다.
모델 생성 호출은 없으며 수신/종료 처리는 UI 타이머에서 진행합니다.
#>
# 공식 로컬 RPC만 사용합니다. 모델 생성·인증 복사·별도 네트워크 서버는 없습니다.
$script:pending = @{}
$script:rpcId = 0
$script:authenticated = $false
$script:quotaPending = $false
$script:runtimeMissing = $false
$script:ready = $false
$script:wantsLogin = $false
$script:loginId = $null
$script:promptedLogin = $false
$script:nextRefresh = [DateTime]::UtcNow

# 이 구현은 설치된 Windows Codex 앱/CLI를 필요로 합니다. C#의 자동 다운로드와 혼동하지 않습니다.
function Find-CodexRuntime {
    $command = Get-Command codex.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command -and (Test-Path $command.Source -PathType Leaf)) { return $command.Source }
    foreach ($path in @(
        (Join-Path $env:LOCALAPPDATA 'Programs\OpenAI\Codex\bin\codex.exe'),
        (Join-Path $env:USERPROFILE '.local\bin\codex.exe')
    )) { if (Test-Path $path -PathType Leaf) { return $path } }
    $packages = Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^OpenAI\.(Codex|ChatGPT)$' } | Sort-Object Version -Descending
    foreach ($package in $packages) {
        $path = Join-Path $package.InstallLocation 'app\resources\codex.exe'
        if (Test-Path $path -PathType Leaf) { return $path }
    }
    return $null
}

# 응답의 순서가 아니라 창 길이(300/10080분)로 5시간/주간을 선택합니다. 없는 값은 미확인으로 둡니다.
function Convert-QuotaResult($result) {
    $bucket = $result.rateLimitsByLimitId.codex
    if ($null -eq $bucket -and ($null -eq $result.rateLimits.limitId -or $result.rateLimits.limitId -eq 'codex')) { $bucket = $result.rateLimits }
    if ($null -eq $bucket) { throw 'Missing quota bucket' }
    $value = [pscustomobject]@{ok=$true; fetchedAt=(Get-Now); fiveHour=$null; weekly=$null}
    foreach ($window in @($bucket.primary,$bucket.secondary)) {
        if ($null -eq $window) { continue }
        $name = switch ($window.windowDurationMins) { 300 {'fiveHour'} 10080 {'weekly'} default {$null} }
        if (!$name) { continue }
        $used = $window.usedPercent
        if ($null -eq $used -or $used -is [bool] -or $used -is [string] -or
            [double]::IsNaN([double]$used) -or [double]::IsInfinity([double]$used) -or $used -lt 0 -or $used -gt 100) { throw 'Invalid percentage' }
        if ($null -ne $window.resetsAt -and ($window.resetsAt -le 0 -or $window.resetsAt -gt 253402300799)) { throw 'Invalid reset' }
        $value.$name = [pscustomobject]@{remaining=(100-[double]$used); resetsAt=$window.resetsAt}
    }
    if (!(Test-Usage $value)) { throw 'Missing quota windows' }
    return $value
}

function Test-OfficialLoginUrl($url) {
    $uri = $null
    if (![Uri]::TryCreate($url,[UriKind]::Absolute,[ref]$uri)) { return $false }
    return $uri.Scheme -eq 'https' -and $uri.Port -eq 443 -and !$uri.UserInfo -and ($uri.Host -eq 'chatgpt.com' -or $uri.Host -eq 'auth.openai.com' -or $uri.Host -eq 'auth0.openai.com')
}

# 같은 메서드의 진행 중 요청은 중복 전송하지 않고 요청 ID로 응답을 연결합니다.
function Send-Rpc([string]$method,$parameters) {
    if ($null -eq $script:backend) { return }
    if ($script:pending.Values.method -contains $method) { return }
    $script:rpcId++
    $id = [string]$script:rpcId
    $message = @{id=$script:rpcId; method=$method}
    if ($null -ne $parameters) { $message.params = $parameters }
    $script:backend.process.StandardInput.WriteLine(($message | ConvertTo-Json -Compress -Depth 5))
    $script:pending[$id] = @{method=$method; started=[DateTime]::UtcNow}
    if ($method -eq 'account/rateLimits/read') { $script:quotaPending = $true }
}

# 이 앱이 시작한 보조 프로세스만 종료합니다. 설치된 Codex 앱을 이름으로 찾아 종료하지 않습니다.
function Stop-Backend {
    if ($null -ne $script:backend) {
        $p = $script:backend.process
        try { $p.StandardInput.Close(); if (!$p.WaitForExit(1500)) { $p.Kill() } } catch { }
        $p.Dispose()
        $script:backend = $null
    }
    $script:pending.Clear()
    $script:ready = $false
    $script:quotaPending = $false
}

function Start-Backend {
    if ($null -ne $script:backend) { return }
    $path = Find-CodexRuntime
    $script:runtimeMissing = !$path
    if (!$path) {
        $script:lastError = '먼저 Codex 앱 또는 CLI를 설치해 주세요.'
        $accountLabel.Text = '계정 연결 준비'
        $loginButton.Text = 'Codex 설치 안내'
        $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(60)
        Update-UsageUI; Save-Status
        if (!$SelfTest -and !$script:promptedLogin) { $script:promptedLogin = $true; Show-UsagePopup }
        return
    }
    try {
        $info = [Diagnostics.ProcessStartInfo]::new($path,'app-server')
        $info.UseShellExecute = $false; $info.CreateNoWindow = $true
        $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
        $info.WorkingDirectory = $env:USERPROFILE
        $p = [Diagnostics.Process]::Start($info)
        $script:backend = @{process=$p; line=$p.StandardOutput.ReadLineAsync(); diagnostic=$p.StandardError.ReadToEndAsync()}
        $script:lastError = '사용량 연결 중'
        $loginButton.Text = 'ChatGPT 로그인'
        Send-Rpc 'initialize' @{clientInfo=@{name='limitbar'; title='LimitBar'; version='2.1.1-script'}}
    } catch {
        $script:lastError = 'Codex 실행 실패 · 설치 상태를 확인해 주세요.'
        Stop-Backend
        $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(30)
    }
    Update-UsageUI
}

function Start-UsagePoll {
    if ($script:closing) { return }
    if ($null -eq $script:backend) { Start-Backend }
    elseif ($script:ready) { Send-Rpc 'account/read' @{refreshToken=$false} }
    Update-UsageUI
}

function Start-ChatGPTLogin {
    if ($script:runtimeMissing) { Start-Process 'https://learn.chatgpt.com/docs/app/windows'; return }
    $script:wantsLogin = $true
    if ($null -eq $script:backend) { Start-Backend; return }
    if (!$script:ready) { return }
    if ($script:loginId) { return }
    $script:wantsLogin = $false
    Send-Rpc 'account/login/start' @{type='chatgpt'}
    $script:lastError = '공식 로그인 화면을 여는 중'
    Update-UsageUI
}

# 사용량은 검증을 거친 뒤 캐시하고 다음 1분 조회를 예약합니다. C#의 3분 정책과는 별개입니다.
function Set-QuotaSnapshot($result) {
    $script:usage = Convert-QuotaResult $result
    $script:lastError = ''
    $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(60)
    try { $script:usage | ConvertTo-Json -Depth 5 -Compress | Set-Content (Join-Path $appDir 'usage-cache.json') -Encoding UTF8 } catch { }
}

function Receive-Rpc($message) {
    if ($null -ne $message.id) {
        $id = [string]$message.id
        if (!$script:pending.ContainsKey($id)) { return }
        $method = $script:pending[$id].method
        $script:pending.Remove($id)
        if ($method -eq 'account/rateLimits/read') { $script:quotaPending = $false }
        if ($message.error) {
            $script:lastError = '조회 실패 · 네트워크 또는 로그인 상태 확인'
            $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(60)
            if ($method -eq 'account/login/start') { $script:loginId = $null }
        } else {
            $result = $message.result
            switch ($method) {
                'initialize' {
                    $script:backend.process.StandardInput.WriteLine('{"method":"initialized","params":{}}')
                    $script:ready = $true
                    Send-Rpc 'account/read' @{refreshToken=$false}
                }
                'account/read' {
                    $script:authenticated = $result.account.type -eq 'chatgpt'
                    if ($script:authenticated) {
                        $accountLabel.Text = if ($result.account.email) { $result.account.email } else { 'ChatGPT 계정 연결됨' }
                        $loginButton.Text = 'ChatGPT 계정 변경'
                        Send-Rpc 'account/rateLimits/read' $null
                    } else {
                        $script:usage = $null
                        $script:lastError = '본인 ChatGPT 계정으로 로그인해 주세요.'
                        $accountLabel.Text = '로그인 필요'
                        $loginButton.Text = 'ChatGPT 로그인'
                        $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(60)
                        if (!$SelfTest -and !$script:promptedLogin) { $script:promptedLogin = $true; Show-UsagePopup }
                    }
                    if ($script:wantsLogin) { Start-ChatGPTLogin }
                }
                'account/rateLimits/read' { Set-QuotaSnapshot $result }
                'account/login/start' {
                    if (!(Test-OfficialLoginUrl $result.authUrl)) { throw 'Unexpected sign-in URL' }
                    $script:loginId = $result.loginId
                    $script:usage = $null
                    $script:lastError = '브라우저에서 로그인하면 자동으로 연결됩니다.'
                    $accountLabel.Text = '공식 ChatGPT 로그인 진행 중'
                    Start-Process $result.authUrl
                }
            }
        }
    } elseif ($message.method -eq 'account/login/completed') {
        $script:loginId = $null
        if ($message.params.success) { Send-Rpc 'account/read' @{refreshToken=$false} }
        else { $script:lastError = '로그인이 완료되지 않았습니다. 다시 시도해 주세요.' }
    # 주의: C#에는 같은 인증 모드 중복 제거가 있지만 이 구현은 아직 단순 재조회입니다. 반복 알림 검증이 필요합니다.
    } elseif ($message.method -eq 'account/updated') {
        Send-Rpc 'account/read' @{refreshToken=$false}
    } elseif ($message.method -eq 'account/rateLimits/updated' -and $script:authenticated) {
        Set-QuotaSnapshot $message.params
    }
    Update-UsageUI
    Save-Status
}

# 250ms UI 타이머는 수신 작업 완료/요청 제한시간을 처리합니다. DPI를 주기 조회하는 코드가 아닙니다.
function Invoke-BackendTick {
    try {
        if ($null -eq $script:backend) {
            if ([DateTime]::UtcNow -ge $script:nextRefresh) { Start-Backend }
            return
        }
        if ($script:backend.process.HasExited) { throw 'Disconnected' }
        for ($i=0; $i -lt 32 -and $script:backend.line.IsCompleted; $i++) {
            $line = $script:backend.line.GetAwaiter().GetResult()
            if ($null -eq $line) { throw 'Disconnected' }
            $script:backend.line = $script:backend.process.StandardOutput.ReadLineAsync()
            Receive-Rpc ($line | ConvertFrom-Json -ErrorAction Stop)
        }
        foreach ($key in @($script:pending.Keys)) {
            if (([DateTime]::UtcNow-$script:pending[$key].started).TotalSeconds -gt 35) { throw 'Request timed out' }
        }
        if ($script:ready -and !$script:loginId -and [DateTime]::UtcNow -ge $script:nextRefresh) {
            $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(60)
            Send-Rpc 'account/read' @{refreshToken=$false}
        }
    } catch {
        $script:lastError = '연결 확인 필요 · 30초 뒤 다시 연결합니다.'
        Stop-Backend
        $script:loginId = $null
        $script:nextRefresh = [DateTime]::UtcNow.AddSeconds(30)
        Update-UsageUI; Save-Status
    }
}
