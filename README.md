<img src="docs/images/icon.png" width="96" alt="Video Downloader">

# Video Downloader

[English](README.en.md) · [다운로드](../../releases/latest)

YouTube를 프로그램 안에서 평소처럼 보다가, 마음에 드는 영상이 있으면 그 자리에서 바로 받을 수 있는 Windows 프로그램입니다.
링크를 복사해서 다른 사이트에 붙여 넣을 필요 없이, 영상 페이지에서 **다운로드** 버튼만 누르면 됩니다.

오래된 노트북이나 사무용 PC(4코어, 메모리 8GB 정도)에서도 버벅이지 않도록 가볍게 만드는 데 신경을 많이 썼습니다.

![Video Downloader로 "Me at the zoo"를 받는 모습](docs/images/demo.gif)

- 동영상(MP4), MP3, M4A로 받을 수 있습니다. 화질은 최고 화질부터 360p까지 고를 수 있습니다.
- 영상의 일부 구간만 잘라서 받거나, 재생목록을 통째로 받을 수 있습니다.
- 자막, 썸네일, 제목·채널 같은 정보를 파일에 같이 넣어 줍니다.
- 한국어, English, Español, 中文, 日本語, Русский, Deutsch, Français를 지원합니다.

## 다운로드

[Releases](../../releases/latest) 페이지에서 받을 수 있습니다.

- **setup.exe**: 설치 버전입니다. 대부분은 이걸 쓰시면 됩니다. 관리자 권한 없이 설치됩니다.
- **portable.zip**: 설치 없이 압축만 풀어서 쓰는 버전입니다. USB에 넣어 다니거나 여러 PC에서 쓸 때 편합니다.
- **SHA256SUMS.txt**: 받은 파일이 맞는지 확인할 때 씁니다.

Windows 10(64비트)과 Windows 11에서 동작합니다. .NET은 프로그램에 들어 있어서 따로 설치하지 않아도 됩니다.

코드 서명을 하지 않은 프로그램이라 처음 실행할 때 "Windows의 PC 보호" 창이 뜰 수 있습니다. **추가 정보 → 실행**을 누르면 됩니다.

새 버전이 나오면 새 setup.exe를 실행하기만 하면 됩니다. 설정과 다운로드 기록은 그대로 남습니다.

### 처음 실행할 때

영상을 받는 데 필요한 도구([yt-dlp](https://github.com/yt-dlp/yt-dlp), [FFmpeg](https://github.com/FFmpeg-Builds/FFmpeg-Builds))를 처음 한 번 내려받습니다. 230MB 정도라 인터넷 속도에 따라 1~2분 걸릴 수 있습니다.
도구는 각 프로젝트의 GitHub 공식 릴리스에서만 받고, 함께 올라온 체크섬과 맞는지 확인한 다음에 설치합니다.
PC에 Node.js 22 이상이 없으면 YouTube 처리에 필요한 [Deno](https://github.com/denoland/deno)도 같이 받습니다.

내장 YouTube 화면은 Windows에 들어 있는 Microsoft Edge WebView2를 씁니다. Windows 11과 업데이트된 Windows 10에는 이미 깔려 있고, 없으면 프로그램이 설치 링크를 알려 줍니다.

## 사용법

1. 프로그램 안의 YouTube에서 영상을 찾습니다. 위쪽 주소창에 검색어를 넣거나, 복사해 둔 YouTube 링크(일반 영상, 쇼츠, 재생목록, youtu.be)를 붙여 넣어도 됩니다. 링크를 창에 끌어다 놓아도 됩니다.
2. 영상 페이지에서 오른쪽 위 **다운로드**(Ctrl+D)를 누릅니다.
3. 형식과 화질을 고르고 **다운로드**를 누르면 아래쪽 목록에서 진행 상황이 보입니다. 다 받으면 ▶ 버튼으로 바로 열 수 있습니다.

<img src="docs/images/download-dialog.png" width="640" alt="다운로드 창">

다운로드 창에서는 이런 것들을 정할 수 있습니다.

- **형식**: 동영상(MP4), MP3(128~320kbps), M4A. M4A는 YouTube 음원을 다시 압축하지 않고 그대로 저장해서 음질 손실이 없습니다.
- **화질**: 기본은 대부분의 TV와 휴대폰에서 재생되는 H.264입니다. 설정에서 용량이 더 작은 VP9로 바꿀 수 있습니다.
- **구간**: 시작·끝 시각을 적거나 막대의 손잡이를 끌어서 원하는 부분만 받습니다. 영상을 다시 인코딩하지 않아서 빠릅니다.
- **자막**: 올라온 자막이 있으면 파일에 넣어 줍니다. 기본 언어는 프로그램 표시 언어와 영어이고, 설정에서 바꿀 수 있습니다.
- **오디오 언어**: 더빙이 여러 개 있는 영상은 원하는 언어를 고를 수 있습니다.

재생목록 페이지에서 다운로드를 누르면 전체를 받을지, 골라서 받을지 정할 수 있습니다. 비공개나 삭제된 영상은 알아서 빠집니다.
받는 도중에 프로그램을 닫아도 다음에 실행하면 받던 곳부터 이어서 받습니다.
같은 영상을 또 받으면 기존 파일은 그대로 두고 `제목 (2).mp4`처럼 새 이름으로 저장합니다.

다른 곳에서 YouTube 링크를 복사한 뒤 프로그램으로 돌아오면, 위쪽에 **바로 다운로드** 버튼이 뜹니다. 필요 없으면 설정에서 끌 수 있습니다.

표시 언어는 처음에 Windows 언어를 따라갑니다. **설정 → 일반 → 표시 언어**에서 바꿀 수 있고, 내장 YouTube 화면도 같은 언어로 바뀝니다.

### 단축키

| 단축키 | 하는 일 |
| --- | --- |
| Ctrl+L, F6, Alt+D | 주소창으로 이동 |
| Ctrl+D | 지금 보는 영상 다운로드 |
| Ctrl+J | 다운로드 목록 열기/닫기 |
| F5, Ctrl+R | 새로 고침 |
| Alt+←, Alt+→ | 뒤로, 앞으로 |
| Ctrl+, | 설정 |
| Ctrl++, Ctrl+-, Ctrl+0 | 화면 확대, 축소, 원래 크기 |
| Delete / Enter | (다운로드 목록에서) 목록에서 지우기(파일은 남음) / 받은 파일 열기 |

## 저사양 PC에서

기본 설정만으로도 가볍게 돌아가도록 맞춰 두었지만, 그래도 느리다면 **설정**에서 아래 항목을 확인해 보세요.

<img src="docs/images/settings.png" width="560" alt="설정 창">

- **동시 다운로드 수**(기본 2개)를 1개로 줄이거나, **다운로드 속도 제한**을 걸어 보세요.
- **낮은 우선순위로 실행**은 기본으로 켜져 있습니다. 영상을 받는 동안에도 YouTube 재생이 덜 끊깁니다.
- **재생 코덱**은 기본으로 AV1을 끄게 되어 있습니다. AV1을 하드웨어로 처리하지 못하는 PC에서 CPU 사용률이 치솟는 걸 막기 위해서입니다. 그래도 끊기면 "H.264만"으로 바꿔 보세요.
- 창을 최소화하면 내장 브라우저를 잠시 멈춰서 메모리를 아낍니다. 재생 중이던 소리는 계속 나옵니다.

## 문제가 생기면

- **다운로드가 갑자기 안 될 때**: YouTube가 바뀌면 yt-dlp를 업데이트해야 하는 경우가 많습니다. **설정 → 고급 → 모두 업데이트 확인**을 눌러 보세요. 기본으로 하루에 한 번 자동으로 확인합니다.
- **연령 제한 영상이나 "봇으로 의심" 오류**: 프로그램 안의 YouTube에서 로그인한 다음, **설정 → 고급**의 로그인 쿠키 사용에서 "내장 화면의 로그인 사용"을 고르세요.
- **YouTube 화면이 검게 나오거나 깨질 때**: **설정 → 일반**에서 하드웨어 가속을 끄고 프로그램을 다시 시작하세요.
- **백신이 도구 실행을 막을 때**: 프로그램 폴더를 백신 예외 목록에 넣은 뒤, 오류 창의 안내대로 도구를 다시 설치하세요.
- **원인을 모르겠을 때**: **설정 → 진단**의 **자가 진단 실행**을 눌러 보세요. 폴더 권한, 도구, 네트워크, 실제 YouTube 접속까지 한 번에 확인합니다. [이슈](../../issues)를 남겨 주실 때 **진단 정보 복사**로 복사한 내용을 붙여 주시면 원인을 찾기 쉽습니다.

## 데이터는 어디에 저장되나요

받은 영상은 기본으로 Windows의 **다운로드** 폴더에 저장됩니다. 설정에서 바꿀 수 있습니다.

설정, 다운로드 기록, 내려받은 도구 같은 프로그램 데이터는 버전에 따라 위치가 다릅니다.

- 설치 버전: `%LOCALAPPDATA%\VideoDownloader`. 프로그램을 제거할 때 이 데이터도 같이 지울지 물어봅니다.
- 포터블 버전: 압축을 푼 폴더 안의 `data` 폴더. 폴더째 옮겨도 그대로 쓸 수 있고, 지울 때는 폴더만 지우면 됩니다.

## 주의

받은 영상은 개인적으로 보는 용도로만 써 주세요. 저작권이 있는 영상을 다시 올리거나 상업적으로 쓰는 건 저작권법과 YouTube 이용 약관에 어긋납니다.

## 직접 빌드하기

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)가 필요합니다.

```powershell
dotnet build YTDownloader.sln
dotnet test tests\YTDownloader.Tests
.\build.ps1
```

`build.ps1`은 테스트를 돌린 뒤 `dist` 폴더에 설치 파일과 포터블 zip, 체크섬 파일을 만듭니다. 설치 파일을 만들려면 [Inno Setup 6](https://jrsoftware.org/isdl.php)이 있어야 하고, 없으면 zip만 만듭니다.
인터넷 없이 테스트하려면 `.\build.ps1 -SkipNetworkTests`를, .NET 10 데스크톱 런타임이 설치된 PC용 작은 zip도 만들려면 `-FrameworkDependent`를 붙이세요.
실제 다운로드까지 확인하는 테스트는 Debug 빌드를 한 번 실행해서 도구를 받아 둔 경우에만 돌아갑니다.

- `src\YTDownloader`: 화면(WPF, WebView2)
- `src\YTDownloader.Core`: 다운로드, 도구 관리, 설정 같은 핵심 기능
- `tests\YTDownloader.Tests`: 테스트(xUnit)
- `packaging\VideoDownloader.iss`: 설치 프로그램 스크립트

## 사용하는 프로그램

아래 도구들은 프로그램에 들어 있지 않고, 처음 실행할 때 각 공식 릴리스에서 받습니다.

- [yt-dlp](https://github.com/yt-dlp/yt-dlp): 영상 정보 확인과 다운로드 (Unlicense)
- [FFmpeg](https://github.com/FFmpeg-Builds/FFmpeg-Builds): 영상과 소리 합치기, MP3 변환 (GPL)
- [Deno](https://github.com/denoland/deno): YouTube 처리에 필요한 JavaScript 실행 (MIT)
- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/): 내장 YouTube 화면

Video Downloader 자체는 [MIT 라이선스](LICENSE)로 배포합니다.
