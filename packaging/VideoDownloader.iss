; Video Downloader — Windows 설치 프로그램 (Inno Setup 6)
;
; 직접 실행하지 말고 build.ps1 로 만든다(버전·경로를 넘겨 줌):
;   ISCC.exe /DAppVersion=1.0.0 /DSourceDir=<게시 폴더> /DOutputDir=..\dist packaging\VideoDownloader.iss
;
; - 기본은 관리자 권한 없이 현재 사용자에게 설치(%LOCALAPPDATA%\Programs\Video Downloader).
;   설치 시작 화면에서 '모든 사용자'를 고르면 Program Files에 설치한다.
; - 설치본에는 portable.txt가 없으므로 설정·기록·구성 요소는 %LOCALAPPDATA%\VideoDownloader 에 저장된다.
; - 새 버전 설치 파일을 실행하면 실행 중인 프로그램을 닫고 덮어쓴다(설정 유지).
; - 제거할 때 설정·구성 요소까지 지울지 묻는다. 받은 영상은 건드리지 않는다.

#ifndef AppVersion
  #error "AppVersion 을 넘겨 주세요: /DAppVersion=x.y.z"
#endif
#ifndef SourceDir
  #error "SourceDir 를 넘겨 주세요: /DSourceDir=<게시 폴더>"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef RepoUrl
  #define RepoUrl "https://github.com/cyanus35/Video_Downloader"
#endif

[Setup]
AppId={{6B0E3C1D-5A47-4E8B-9C2F-7D1A4F6E2B90}
AppName=Video Downloader
AppVersion={#AppVersion}
AppVerName=Video Downloader {#AppVersion}
AppPublisher=Video Downloader
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Video Downloader
DefaultDirName={autopf}\Video Downloader
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=VideoDownloader-{#AppVersion}-win-x64-setup
SetupIconFile=..\src\YTDownloader\Assets\app.ico
UninstallDisplayIcon={app}\VideoDownloader.exe
UninstallDisplayName=Video Downloader
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
english.DeleteUserData=Also delete your settings, download history, built-in browser data (including YouTube sign-in) and the components the app downloaded (yt-dlp, FFmpeg)?%n%nVideos you downloaded will not be deleted.
korean.DeleteUserData=설정, 다운로드 기록, 내장 브라우저 데이터(YouTube 로그인 포함), 프로그램이 받아 둔 구성 요소(yt-dlp, FFmpeg)도 함께 지울까요?%n%n받은 영상 파일은 지워지지 않습니다.
japanese.DeleteUserData=設定、ダウンロード履歴、内蔵ブラウザーのデータ（YouTube のログイン情報を含む）、アプリが取得したコンポーネント（yt-dlp、FFmpeg）も削除しますか？%n%nダウンロードした動画ファイルは削除されません。
russian.DeleteUserData=Удалить также настройки, историю загрузок, данные встроенного браузера (включая вход в YouTube) и скачанные программой компоненты (yt-dlp, FFmpeg)?%n%nСкачанные видео удалены не будут.
spanish.DeleteUserData=¿Eliminar también la configuración, el historial de descargas, los datos del navegador integrado (incluido el inicio de sesión de YouTube) y los componentes que descargó la aplicación (yt-dlp, FFmpeg)?%n%nLos videos que descargaste no se borrarán.
german.DeleteUserData=Auch Einstellungen, Downloadverlauf, Daten des integrierten Browsers (einschließlich YouTube-Anmeldung) und die von der App heruntergeladenen Komponenten (yt-dlp, FFmpeg) löschen?%n%nIhre heruntergeladenen Videos bleiben erhalten.
french.DeleteUserData=Supprimer aussi les paramètres, l’historique des téléchargements, les données du navigateur intégré (y compris la connexion YouTube) et les composants téléchargés par l’application (yt-dlp, FFmpeg) ?%n%nLes vidéos téléchargées ne seront pas supprimées.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\VideoDownloader.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\YTDownloader\Assets\app.ico"; DestDir: "{app}"; DestName: "VideoDownloader.ico"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Video Downloader"; Filename: "{app}\VideoDownloader.exe"; WorkingDir: "{app}"; IconFilename: "{app}\VideoDownloader.ico"
Name: "{autodesktop}\Video Downloader"; Filename: "{app}\VideoDownloader.exe"; WorkingDir: "{app}"; IconFilename: "{app}\VideoDownloader.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\VideoDownloader.exe"; Description: "{cm:LaunchProgram,Video Downloader}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\VideoDownloader');
    if DirExists(DataDir) then
      if SuppressibleMsgBox(CustomMessage('DeleteUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
