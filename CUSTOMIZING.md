# EquipLink 고쳐 쓰기

EquipLink는 [MIT 라이선스](LICENSE)입니다. 누구나 소스를 받아 자기 업무에 맞게 고쳐 쓰고,
고친 버전을 동료에게 나눠 줄 수 있습니다. 조건은 하나입니다. 나눠 줄 때 `LICENSE.txt`와
외부 구성요소 고지문(`licenses/`)을 함께 두세요. 빌드하면 실행파일 옆에 자동으로 들어갑니다.
라이선스 원문대로 프로그램은 아무 보증 없이 제공됩니다.

## 1. 준비

- Windows 10/11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Git (선택. 없으면 GitHub의 **Code → Download ZIP**이나 릴리스의 **Source code (zip)**)

```powershell
git clone https://github.com/zenkac/CustomPutty.git
cd CustomPutty
```

## 2. 빌드와 실행

```powershell
# 개발용 빌드 후 바로 실행
.\build.ps1
.\src\bin\Release\net10.0-windows\win-x64\EquipLink.exe

# 나눠 줄 포터블 빌드 (런타임 포함, .NET 설치 없이 실행)
.\build.ps1 -Portable                          # → artifacts\portable-v<버전>\
.\build.ps1 -Portable -OutputDirectory out\my  # 원하는 폴더로
```

포터블 폴더에는 `EquipLink.exe`, `EquipLink-cli.cmd`, `LICENSE.txt`와 고지문이 들어갑니다.
그 폴더를 통째로 압축해서 나눠 주면 됩니다. 사용설명서가 필요하면 `README.txt`도 같이 넣으세요.

**첫 빌드는 인터넷이 필요합니다.** 앱이 쓰는 NuGet 패키지는 `vendor/nuget`에 들어 있지만,
.NET 런타임 팩(약 350MB)은 nuget.org에서 받습니다. 사내망에서 nuget.org가 막혀 있다면
인터넷이 되는 PC에서 한 번 빌드한 뒤 `vendor\.packages` 폴더까지 포함해 프로젝트 폴더째 옮기세요.
그러면 인터넷 없이도 개발용·포터블 빌드가 됩니다.

## 3. 코드 지도

화면은 XAML 대신 C# 코드로 만듭니다. 파일 이름으로 대부분 찾을 수 있습니다.

| 고치고 싶은 것 | 파일 |
| --- | --- |
| 앱 이름·데이터 폴더 | `src/Product.cs` |
| 시작 처리, 명령줄 옵션 | `src/App.xaml.cs` |
| 메인 화면 (설비 목록, 탭, 분할, 상단 바) | `src/Workspace.cs`, `src/MainWindow.cs` |
| 설비·FTP 사이트 정보, 설정 저장 형식, 기본 명령 모음 | `src/Models.cs` |
| PuTTY 실행·옵션, X11 연동 | `src/Services.cs`, `src/TerminalHost.cs`, `src/TerminalLogin.cs` |
| 설비 편집·설정 같은 대화상자 | `src/Dialogs.cs` |
| FTP 화면과 전송 | `src/Ftp*.cs` |
| SSH 파일 브라우저 (SFTP) | `src/Sftp*.cs` |
| vi·터미널 연습 | `src/Vi*.cs`, `src/Shell*.cs` |
| 테마 색 | `src/Themes.cs` |
| 공통 버튼·입력칸 모양 | `src/Ui.cs` |
| 원격 데스크톱 전환·화면 멈춤 복구 | `src/RenderRecovery.cs`, `src/WorkspaceHandover.cs` |
| 비밀번호 암호화 (DPAPI) | `src/CredentialProtector.cs` |
| JSON 명령줄 | `src/Cli.cs` |
| 자동 테스트 | `src/*Tests.cs`, `tests/test.ps1` |

## 4. 자주 하는 개조

### 이름과 데이터 폴더 (고친 버전을 나눠 줄 거라면 꼭)

`src/Product.cs`의 두 값을 바꾸세요.

```csharp
public const string Name = "EquipLink ETCH";       // 창 제목, 상단 바, 알림창, 백업 파일 이름
public const string DataFolder = "EquipLink-ETCH"; // %LOCALAPPDATA%\EquipLink-ETCH 에 설정·로그 저장
```

원본과 같은 데이터 폴더를 쓰면 두 프로그램이 같은 `settings.json`을 읽고 써서,
설정 형식을 바꾼 쪽이 다른 쪽 설정을 망가뜨릴 수 있습니다. 나 혼자 쓰고 기존 설비 목록을
그대로 이어 쓰고 싶을 때만 `DataFolder`를 그대로 두세요.

- 아이콘: `src/App.ico`
- 버전: `src/EquipLink.csproj`의 `<Version>`. 화면에는 앞의 숫자 세 자리만 보입니다.
  빌드·테스트 스크립트의 기본 폴더(`artifacts\portable-v<버전>`)도 이 값을 따라갑니다.
- 실행파일 이름(`EquipLink.exe`)은 되도록 그대로 두세요. 바꾸려면 `csproj`의 `<AssemblyName>`,
  `src/EquipLink-cli.cmd`, 그리고 `tests\test.ps1`의 실행파일 경로까지 함께 바꿔야 합니다.

### 기본 명령 모음

`src/Models.cs`의 `Snippets` 기본값입니다. 처음 실행하는 사람에게만 적용되고,
이미 쓰던 사람은 자기 `settings.json`의 목록을 유지합니다.

### 테마 색

`src/Themes.cs`의 `ThemeService.All`에 세 테마가 있습니다. 각 테마의 문자열 배열 22개는
PuTTY 터미널 색(Colour0~21)이고, 화면 색은 `Colors` 표의 테마별 열입니다.
바꾼 뒤 `theme` 테스트를 돌리면 세 테마 화면이 그림 파일로 저장되어 바로 확인할 수 있습니다.

### 연습 과제 추가

`src/ViLessons.cs`나 `src/ShellLessons.cs`의 `All` 목록에 `new(...)` 하나를 추가합니다.
과제마다 `Solution`(정답 키 입력)을 적어 두면 `vi`·`shell` 테스트가 그 키를 그대로 입력해서
모든 단계가 끝나는지 확인합니다.

### 새 버튼·입력칸

`src/Ui.cs`의 `Ui.Button`, `Ui.ToolButton`, `Ui.Field`를 쓰면 모양과 테마가 자동으로 맞춰집니다.
아이콘만 있는 버튼에는 툴팁을 꼭 적으세요. 툴팁이 버튼 이름이 되고, 이름 없는 컨트롤은
`a11y` 테스트가 잡아냅니다.

## 5. 테스트

```powershell
# 개발용 빌드로 빠르게
.\tests\test.ps1 -Suite smoke,dialog,theme,cli,a11y -Executable .\src\bin\Release\net10.0-windows\win-x64\EquipLink.exe

# 포터블 빌드로 FTP 묶음 (기본값)
.\tests\test.ps1
```

테스트는 화면 밖 창, 로컬 시험 서버, 가짜 파일만 씁니다. 실제 설비에는 접속하지 않습니다.
묶음 목록과 SSH/SFTP 테스트 준비는 [README](README.md#테스트)와 [AGENTS.md](AGENTS.md)에 있습니다.

## 6. 원본 업데이트 받기, 개선 돌려주기

Git으로 받았다면 원본의 새 버전을 내 개조판에 합칠 수 있습니다.

```powershell
git remote add upstream https://github.com/zenkac/CustomPutty.git
git pull upstream main
```

고친 곳이 적고 한곳에 모여 있을수록 합치기 쉽습니다. 모두에게 좋은 개선이나 버그는
GitHub의 [Issues](https://github.com/zenkac/CustomPutty/issues)나 Pull Request로 보내 주세요.

## 7. 꼭 지킬 것

- **고지문 유지:** 나눠 줄 때 `LICENSE.txt`와 `licenses/` 고지문을 빼지 마세요. PuTTY, .NET, SSH.NET 등의 라이선스 조건입니다.
- **개인 정보 커밋 금지:** `settings.json`, 로그, 키 파일(`*.ppk`, `*.pem`)을 커밋하지 마세요. 설비 주소와 계정이 들어 있습니다. `.gitignore`가 막아 두었습니다.
- **비밀번호 처리:** 비밀번호는 `CredentialProtector`로만 다루세요. 그 안의 `EquipLink.Password.v1` 문자열을 바꾸면 저장된 비밀번호를 모두 못 읽게 됩니다.
- **PuTTY 교체:** `vendor/putty.exe`는 PuTTY 공식 배포본만 쓰세요. 버전을 올리면 공식 SHA-256과 대조하고 `licenses/`의 고지문도 바꾸세요.
- **테스트 범위:** 실제 설비에 접속하는 자동 테스트를 만들지 마세요.

## 8. AI 코딩 도구로 고치기

저장소의 [AGENTS.md](AGENTS.md)에 구조, 규칙, 테스트 방법, 안전 규칙이 정리되어 있습니다.
Claude Code, Codex 같은 도구는 이 파일을 자동으로 읽습니다. 이렇게 요청하면 됩니다.

> 설비 목록에 '라인' 열을 추가하고, 설비 편집 창에서 입력할 수 있게 해 줘. 테스트도 돌려 줘.
