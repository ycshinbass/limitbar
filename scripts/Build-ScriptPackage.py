"""계정 자료를 탐색하지 않고 명시적 소스 목록만 ZIP으로 묶는 개발용 빌더입니다.
Python은 패키지를 만드는 개발자에게만 필요하며 사용자 실행 의존성이 아닙니다.
"""
from pathlib import Path
import hashlib
import json
import shutil
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / '배포용 파일 모음'
NAME = 'LimitBar-2.1.1-설치형.zip'
PAYLOAD = [
    'LimitBar.ps1', 'LimitBar.Protocol.ps1', 'Install.ps1', 'Remove.ps1',
    'LimitBar.vbs', 'LimitBar.ico', 'LimitBar.svg', 'LimitBar.png',
    '사용안내.html', '버전.txt',
]
GUIDE = r'''LimitBar 2.1.1 — 현재 PC와 같은 방식의 스크립트 설치형

[동료에게 보낼 파일]
LimitBar-2.1.1-설치형.zip 하나를 보내세요.

[설치]
1. ZIP 전체를 원하는 폴더에 압축 해제합니다.
2. LimitBar_Setup 폴더의 설치.cmd를 실행합니다.
3. 바탕화면의 LimitBar 바로가기로 사용합니다.
4. 아이콘이 숨겨져 있으면 작업표시줄의 ^ 안을 확인합니다.

관리자 권한 없이 본인 로컬 앱 폴더에 설치합니다.
첫 설치 시 Windows 자동 시작은 강제로 켜지 않습니다.
필요하면 트레이 오른쪽 클릭 메뉴에서 켤 수 있습니다.
설치 후에는 압축 해제한 임시 폴더를 삭제해도 됩니다.

[연결에 필요한 것]
Windows 10/11, Windows PowerShell 5.1, .NET Framework 4.8,
Windows용 Codex 앱 또는 CLI, 인터넷 연결이 필요합니다.
Python·WSL은 동료 PC에 필요하지 않습니다.
Codex가 없으면 공식 안내에서 설치하고 본인이 로그인해야 합니다.
https://learn.chatgpt.com/docs/app/windows
LimitBar에서 ChatGPT 로그인을 누르면 공식 브라우저로 연결됩니다.
이 실행본은 같은 PC의 Codex 로그인을 공유합니다.
계정 변경은 Codex의 로그인 계정에도 영향을 줄 수 있습니다.
비밀번호·인증 코드를 제작자에게 보내지 마세요.

[표시]
숫자: 5시간 잔여율(64는 64% 남음).
위 막대: 5시간 / 아래 막대: 주간.
빨강 ≤20%, 노랑 >20~50%, 초록 >50%.
트레이의 %는 생략하고 숫자를 넓혔습니다.
상세창·마우스 설명에서는 %를 확인할 수 있습니다.
숫자 표시·자동 실행은 트레이 메뉴에서 선택합니다.
조회 간격은 기존 1분입니다. 화면 배율은 Windows 변경 알림으로 감지합니다.
C# EXE 후보의 3분 조회·보조 프로세스 종료 구현과는 다른 실행본입니다.
일반 ChatGPT의 모델·이미지·리서치 잔여량 전체를 표시하지는 않습니다.
OpenAI 공식 제품이 아닙니다.

[검사에서 확인한 제한]
설치·업데이트·트레이 표시는 로컬 격리 검사에서 통과했습니다.
하지만 다운로드 영역 표시가 있는 조건에서는 이 PC의 RemoteSigned 정책에서도
미서명 Install.ps1 실행이 차단됐습니다. 누구나 바로 실행하는 완성 배포판이 아닙니다.

[Windows가 차단하면]
설치 묶음은 서명이나 PC의 허용을 대신하지 않습니다.
다운로드한 CMD/VBS/PowerShell은 PC별 정책에 따라 차단될 수 있습니다.
스크립트가 허용되는 환경에서만 동작하며 모든 PC의 실행을 보장하지 않습니다.
정책·Smart App Control·백신·신뢰 목록은 자동 변경하지 않습니다.
다운로드 영역 표시를 삭제하거나 실행 정책을 낮추지 않습니다.
Windows가 차단하면 표시된 오류를 확인하고 설치를 중단하세요.

[제거]
트레이에서 자동 실행을 끄고 종료합니다.
%LOCALAPPDATA%\LimitBar\App과 바탕화면/시작 메뉴의 LimitBar 바로가기를 삭제합니다.
설치된 Remove.ps1도 같은 작업을 합니다.
개인 설정·캐시는 별도로 남기며 공유 Codex 계정 파일은 삭제하지 않습니다.

[개인정보·라이선스]
제작자의 계정·토큰·설정·로그·원본 사용량·실제 화면은 포함하지 않았습니다.
실행 소스와 아이콘, 안내, MIT·외부 라이선스/NOTICE만 포함합니다.
동료가 본인 계정으로 연결해야 합니다.
'''
CMD = r'''@echo off
setlocal
title LimitBar Setup
echo Starting LimitBar setup...
echo Windows security and PowerShell policies will not be changed.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -STA -File "%~dp0app\Install.ps1"
set "setup_exit=%errorlevel%"
if not "%setup_exit%"=="0" (
    echo.
    echo Setup stopped. Read the included guide and the error above.
    echo Extract the entire ZIP before installing. If Windows blocks scripts, stop here.
    echo No security policy was changed.
    pause
    exit /b %setup_exit%
)
echo.
echo Installed. Use the LimitBar desktop shortcut.
pause
endlocal
'''


def main():
    # 임시 폴더에서 공개 허용 파일만 조립합니다. AppData/계정/로그를 가져오지 않습니다.
    OUTPUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='limitbar-package-') as temp:
        bundle = Path(temp) / 'LimitBar_Setup'
        app = bundle / 'app'
        app.mkdir(parents=True)
        for filename in PAYLOAD:
            shutil.copyfile(ROOT / 'src/ScriptTray' / filename, app / filename)
        for source, name in [('LICENSE', 'LICENSE.txt'), ('third_party/Codex-LICENSE.txt', 'Codex-LICENSE.txt'), ('third_party/Codex-NOTICE.txt', 'Codex-NOTICE.txt')]:
            shutil.copyfile(ROOT / source, app / name)
        (bundle / '설치.cmd').write_bytes(CMD.replace('\n', '\r\n').encode('ascii'))
        (bundle / '먼저읽기.txt').write_text(GUIDE, encoding='utf-8-sig')
        # 해시는 파일 손상 점검용이며 코드 서명/게시자 신뢰를 대체하지 않습니다.
        manifest = {p.relative_to(bundle).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(bundle.rglob('*')) if p.is_file()}
        (bundle / 'files.sha256.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        archive = OUTPUT / NAME
        with zipfile.ZipFile(archive, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for p in sorted(bundle.rglob('*')):
                if p.is_file():
                    z.write(p, p.relative_to(bundle.parent))
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    (OUTPUT / 'SHA256SUMS.txt').write_text(digest + '  ' + NAME + '\n', encoding='utf-8')
    (OUTPUT / '동료에게_보내는_방법.txt').write_text(GUIDE, encoding='utf-8-sig')
    (OUTPUT / 'release-info.json').write_text(json.dumps({'version': '2.1.1-script', 'file': NAME, 'bytes': archive.stat().st_size, 'sha256': digest, 'runtime': 'Windows PowerShell 5.1', 'signature': 'unsigned scripts; existing policy enforced', 'firstInstallAutostart': False, 'privacy': 'source allowlist; no credentials or user data', 'validation': 'pending'}, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'file': NAME, 'bytes': archive.stat().st_size, 'sha256': digest}, ensure_ascii=False))


if __name__ == '__main__':
    main()
