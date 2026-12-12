# LimitBar Python 트레이

브라우저·콘솔 창 없이 Windows 알림 영역에서 Codex·Claude·Gemini를 함께 표시합니다. Windows 공식 Python embeddable 실행기의 기존 서명을 그대로 사용하며 자체 EXE를 만들지 않습니다. 외부 Python 패키지는 없습니다.

## 구성

- `tray.py`, `quotas.py`: Windows `pythonw.exe`에서 실행. Shell/GDI로 두 아이콘과 상세창을 표시합니다.
- `collect.py`, `quotas.py`: 기존 WSL의 Python에서 실행. 공식 Codex app-server, Claude Code `/usage`, Antigravity CLI `agy usage --json`에서 사용량만 조회합니다.
- `test_quotas.py`: 누락·비정상·오래된 값·주간 단독 응답 검증입니다.

Windows 설치 폴더의 `config.json`에는 `distribution`, `user`, `collector`, `workspace`가 필요합니다. 이 값은 사용자별로 설치하며 저장소에 실제 경로를 포함한 설정을 넣지 않습니다. `workspace`는 사용자가 이미 Claude Code에서 신뢰한 폴더여야 합니다. 추가 신뢰·로그인·권한 확인은 자동 응답하지 않습니다.

공식 런타임: https://www.python.org/downloads/release/python-31410/ 의 Windows embeddable package (64-bit). ZIP SHA-256은 `90905e64a840557d8c1bc4f5b74db3d7ee85e3ffb217611cac1c7813acea4159`입니다. 설치 시 바이너리의 Authenticode 상태와 게시자를 실제로 확인합니다. 이 검증은 다른 PC에서의 실행 보장이 아닙니다.

기본 실행은 `pythonw.exe tray.py`입니다. `--show`는 상세창 열기, `--refresh`는 실행 중인 앱 새로고침, `--exit`는 해당 트레이만 정상 종료, `--self-test`는 Windows 기본 API와 아이콘 자원 검증입니다. `python3 test_quotas.py`는 로그인 없이 Linux에서도 실행됩니다.

데이터 수신 실패 시 마지막 실제 수신 시각을 유지합니다. Claude 로컬 캐시는 외부 공개 API 계약이 아니므로 Claude Code 버전 변경에 따라 보완할 수 있습니다.


2.4.1은 Material 스타일의 서비스별 카드와 공식 서비스 마크를 사용합니다. 기본 트레이는 마크+숫자 조합이며 오른쪽 클릭에서 큰 로고 모드로 바꿀 수 있습니다. 로고 원본의 권리·출처는 assets/README.md를 참고하세요.

2.4.2부터 사용량 표시창의 기본 테마는 다크모드입니다. 운영체제 테마와 무관하게 창 자체에 적용합니다.


2.5.0부터 Gemini(Antigravity CLI의 Gemini 모델 그룹)를 세 번째 아이콘과 카드로 표시합니다. 상세창은 서비스당 압축 카드(확인 시각·상태·5시간/주간 잔여율·초기화 한 줄)입니다. 설치 시 Windows 쪽 `tray.py`·`quotas.py`·`assets/gemini.ico`와 WSL 쪽 `collect.py`·`quotas.py`를 함께 갱신합니다.
