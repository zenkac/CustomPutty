# CustomPutty

Windows용 설비 터미널 **EquipLink**의 소스 코드와 실행파일을 제공합니다.
PuTTY 기반 Telnet/SSH, Xming 실행 연동, FTP 파일 관리, SSH Browser를 한 프로그램에서 사용할 수 있습니다.

[MIT 라이선스](LICENSE)로 공개합니다. 누구나 자기 업무에 맞게 고쳐 쓰고 고친 버전을 나눠 줄 수 있습니다.
방법은 [고쳐 쓰기 안내](CUSTOMIZING.md)를 참고하세요.

## 다운로드

**[Windows x64 실행파일 ZIP 다운로드](https://github.com/zenkac/CustomPutty/releases/download/v1.8.7/EquipLink-v1.8.7-Windows-x64.zip)** · [릴리스 목록](https://github.com/zenkac/CustomPutty/releases)

v1.8.7은 원격 데스크톱을 끊고 PC 앞에서 다시 로그인한 뒤 화면이 까맣게 남고 종료 확인창도 보이지 않던 문제를 다시 고쳤습니다.
전환하는 동안에는 화면을 그리지 않고, 그래도 화면 표시가 멈추면 터미널 연결을 유지한 채 창을 새로 엽니다.

v1.8.6은 MIT 라이선스로 공개하고, 고쳐 쓰기 안내([CUSTOMIZING.md](CUSTOMIZING.md))를 더했습니다.
스크립트와 AI가 설비 목록·세션 로그를 JSON으로 읽는 `EquipLink-cli.cmd`와, 모든 버튼·입력칸에 붙인 화면 이름도 들어 있습니다.

v1.8.4는 상단 [연습]에서 vi 편집기와 리눅스 터미널 명령어를 기초 · 중급 · 고급으로 연습할 수 있게 했습니다.
vi 는 매크로 · 레지스터 · `=` 자동 정렬 · 블록 선택 · `:colo ron` 같은 고급 기능까지, 터미널은 연습용 가상 서버에서
`find . -name "*.log"` · `grep` · 파이프 · `awk` · `ftp -i` 로 파일 받기까지 연습합니다. 어디에도 연결하지 않습니다.
FTP 화면에서 폴더 트리를 읽는 중에도 더블클릭 다운로드가 바로 동작하도록 고쳤습니다.

1. ZIP을 내려받아 압축을 풉니다.
2. 기존 EquipLink가 실행 중이면 종료합니다.
3. `EquipLink.exe`를 실행합니다. 별도 .NET 설치 없이 사용할 수 있는 포터블 배포본입니다.

기존 설비 목록·사이트맵·로그인 정보·테마는 같은 Windows 계정에서 이어서 사용합니다.
설정은 `%LOCALAPPDATA%\EquipLink`에 저장됩니다. 저장 비밀번호는 Windows 계정으로 암호화합니다.

소스만 필요하다면 **Code → Download ZIP**을 선택하거나 아래 명령으로 복제하세요.

```powershell
git clone https://github.com/zenkac/CustomPutty.git
cd CustomPutty
```

## 주요 기능

- Telnet 기본 포트 23 / SSH 기본 포트 22, 설비 목록 더블클릭 접속, 저장 계정 자동 로그인
- 터미널 탭, 가로·세로 분할, 세 가지 테마, 명령 입력창
- 기존 Xming/XLaunch 설치 연동과 X11 명령 준비
- 일반 FTP, 사이트맵, 경로 입력·폴더 탐색, 업로드·다운로드·전송 이력
- Windows 파일 아이콘, 정렬·열 너비 조절이 가능한 목록, 내 PC/서버 폴더 트리
- PC/서버 좌우 위치 전환, 선택한 위치를 넓게 보는 한 창/두 창 보기
- 양쪽 창 사이 파일·폴더 드래그 전송, 목적지 폴더 강조와 전송 방향 표시
- 아이콘/목록 보기, 현재 폴더 검색, Ctrl/Shift 및 드래그 영역 선택
- Windows 탐색기와 드래그 전송, 파일 더블클릭 다운로드, 중복 파일 확인
- 영구 삭제 경고 팝업, 파일·폴더 삭제
- SSH 연결의 SFTP Browser

## 경유 설비에서 FTP 사용

`내 PC → Telnet 설비1 → Telnet 설비2`처럼 접속할 때에는 FTP 화면의 **내 PC** 선택창에서
해당 **터미널 FTP** 탭을 선택할 수 있습니다.

`ftp -i`, `lcd`, `cd`, `put/mput/get/mget` 명령을 기존 터미널의 명령 입력창에 준비합니다.
현재 접속 위치와 프롬프트를 확인하고 직접 실행하세요. 로그인도 터미널에서 진행합니다.

설비2의 파일 목록·전송 상태는 터미널에서 확인하는 방식이며, 앱의 전송 대기열에 연동되지 않습니다.
상세한 순서와 설정은 [사용설명서](README.txt)를 참고하세요.

## AI·스크립트 연동

`EquipLink.exe` 옆의 `EquipLink-cli.cmd`로 설비 목록, FTP 사이트, 세션 로그 같은 데이터를 JSON으로 읽을 수 있습니다.
읽기 전용이라 설정을 바꾸거나 설비에 접속하지 않으며, 저장된 비밀번호는 출력하지 않습니다.

```powershell
.\EquipLink-cli.cmd equipment --group ETCH
.\EquipLink-cli.cmd log-tail --file "ETCH_01_20261217_093000_a1b2c3.log" --lines 100
(.\EquipLink-cli.cmd equipment | ConvertFrom-Json).data | Format-Table name, host, protocol
```

화면의 버튼·입력칸·목록에는 UI Automation 이름과 ID가 있어 화면 조작형 AI도 찾을 수 있습니다.
명령 목록, 종료 코드, 안전 규칙은 [AGENTS.md](AGENTS.md)에 정리했습니다.

## 직접 고쳐 쓰기

소스를 받아 화면, 기본 명령 모음, 테마, 연습 과제를 바꾸고 직접 빌드할 수 있습니다.
고친 버전을 동료에게 나눠 줄 때는 `src/Product.cs`의 이름과 데이터 폴더를 바꿔 원본 설정과 섞이지 않게 하세요.
코드 지도, 자주 하는 개조, 사내망 빌드, 원본 업데이트 받는 법은 [CUSTOMIZING.md](CUSTOMIZING.md)에 있습니다.

## 개발 환경 및 빌드

- Windows x64
- .NET 10 SDK
- PowerShell

```powershell
# 개발용 빌드
.\build.ps1

# 런타임을 포함한 단일 EXE 배포용 빌드
.\build.ps1 -Portable
```

배포용 결과: `artifacts\portable-v<버전>\` (버전은 `src/EquipLink.csproj`의 `<Version>`).
`EquipLink.exe` 옆에 `EquipLink-cli.cmd`, `LICENSE.txt`, 외부 구성요소 고지문이 함께 생깁니다.

`src/packages.lock.json`에 의존성 버전이 기록되어 있습니다.
`vendor/nuget`에는 앱이 사용하는 네 개의 NuGet 패키지가 포함되어 있습니다.
.NET 런타임 팩은 첫 빌드 때 nuget.org에서 받으므로 인터넷 연결이 필요합니다.
인터넷이 막힌 PC에서 빌드하는 방법은 [CUSTOMIZING.md](CUSTOMIZING.md#2-빌드와-실행)를 참고하세요.

## 테스트

포터블 빌드 후 다음 명령은 합성 파일과 로컬 시험 서버를 사용해 FTP 기능을 검사합니다.

```powershell
.\tests\test.ps1
```

JSON 명령줄과 화면 컨트롤 이름 검사는 다음과 같이 실행합니다.

```powershell
.\tests\test.ps1 -Suite cli,a11y
```

화면 표시가 멈춘 뒤의 복구 검사(`render`)는 시험 프로세스 안에서 WPF 렌더 스레드를 실제로 멈춥니다.

```powershell
.\tests\test.ps1 -Suite render
```

SSH/SFTP 및 로그인 검사는 Python과 Paramiko가 추가로 필요합니다.

```powershell
py -m venv .test-venv
.\.test-venv\Scripts\python.exe -m pip install -r tests\requirements.txt
$env:EQUIPLINK_TEST_PYTHON = (Resolve-Path .\.test-venv\Scripts\python.exe).Path
.\tests\test.ps1 -Suite sftp,login
```

시험 결과와 생성 데이터는 Git에서 제외되는 `artifacts` 아래에 저장됩니다.
공개 소스의 SSH 시험 경로는 개인 PC 경로 대신 환경변수를 사용하도록 정리했습니다.
ZIP 안에 최종 실행파일의 검증 결과와 SHA-256이 포함되어 있습니다.
실제 회사 설비·방화벽·경유 설비의 FTP 호환성은 현장에서 확인해야 합니다.

## 구성과 라이선스 고지

| 경로 | 내용 |
| --- | --- |
| `src/` | WPF 앱과 C# 검사 코드 |
| `tests/` | 테스트 실행 스크립트와 로컬 SSH/SFTP 시험 서버 |
| `vendor/` | 공식 PuTTY 실행파일 및 빌드 의존성 |
| `licenses/` | 포함된 외부 구성요소의 라이선스와 고지 |
| `README.txt` | 상세 사용설명서 |
| `CUSTOMIZING.md` | 고쳐 쓰기 안내 |
| `AGENTS.md` | AI 도구용 안내 (구조, 규칙, 안전 규칙) |
| `LICENSE` | EquipLink 라이선스 (MIT) |

EquipLink 자체는 [MIT 라이선스](LICENSE)입니다.
PuTTY 0.85, .NET, SSH.NET 등의 고지는 [THIRD-PARTY-SOFTWARE](licenses/THIRD-PARTY-SOFTWARE.txt)를 참고하세요.
Xming/VcXsrv는 배포본에 포함되지 않습니다. 기존 설치를 연결해서 사용합니다.
이 프로젝트는 PuTTY/Xming/MobaXterm 개발사의 공식 제품이 아닙니다.
