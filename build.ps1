<#
.SYNOPSIS
    Video Downloader 배포 빌드: 테스트 → win-x64 단일 실행 파일 게시 → dist\ 에 설치 파일(exe)과 zip 만들기.

.DESCRIPTION
    기본으로 .NET 런타임을 품은 자체 포함(self-contained) 단일 실행 파일을 ReadyToRun으로 미리 컴파일해
    두 가지로 내놓습니다. .NET을 따로 설치하지 않은 PC에서도 바로 실행됩니다.
      - dist\VideoDownloader-<버전>-win-x64-setup.exe    : 설치 프로그램(Inno Setup 6 필요)
      - dist\VideoDownloader-<버전>-win-x64-portable.zip : 압축만 풀어 쓰는 포터블판

    -FrameworkDependent 를 주면 '.NET 10 데스크톱 런타임'이 설치된 PC용의 작은 판
    (dist\VideoDownloader-<버전>-win-x64-framework-dependent.zip)도 함께 만듭니다.

    포터블 zip 안에는 portable.txt 가 들어 있어 설정·다운로드 기록·구성 요소(yt-dlp, FFmpeg)·로그가
    압축을 푼 폴더의 data\ 에 저장됩니다(포터블 모드). 설치판은 %LOCALAPPDATA%\VideoDownloader 에 저장합니다.
    만든 파일의 SHA-256은 dist\SHA256SUMS.txt 에 적습니다.

    .NET SDK는 이 폴더의 .dotnet\dotnet.exe 를 먼저 쓰고, 없으면 PATH의 dotnet(10.x SDK)을 씁니다.

.PARAMETER FrameworkDependent
    .NET 10 데스크톱 런타임이 필요한 작은 판도 함께 만듭니다.

.PARAMETER SkipInstaller
    설치 프로그램(exe)을 만들지 않습니다. Inno Setup이 없으면 알아서 건너뜁니다.

.PARAMETER SkipTests
    테스트를 건너뜁니다.

.PARAMETER SkipNetworkTests
    인터넷이 필요한 통합 테스트(실제 다운로드·자가 진단)만 건너뜁니다.

.PARAMETER Version
    zip 이름과 앱 버전에 쓸 버전. 생략하면 Directory.Build.props 의 <Version>.

.EXAMPLE
    .\build.ps1

.EXAMPLE
    .\build.ps1 -FrameworkDependent -SkipNetworkTests
#>
[CmdletBinding()]
param(
    [switch]$FrameworkDependent,
    [switch]$SkipInstaller,
    [switch]$SkipTests,
    [switch]$SkipNetworkTests,
    [string]$Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$project = Join-Path $root 'src\YTDownloader\YTDownloader.csproj'
$testProject = Join-Path $root 'tests\YTDownloader.Tests\YTDownloader.Tests.csproj'
$dist = Join-Path $root 'dist'
$work = Join-Path $dist '_work'
$utf8Bom = New-Object System.Text.UTF8Encoding $true

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

function Find-Dotnet {
    $local = Join-Path $root '.dotnet\dotnet.exe'
    if (Test-Path $local) { return $local }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks 2>$null
        if ($sdks | Where-Object { $_ -match '^10\.' }) { return $cmd.Source }
    }
    return $null
}

function Invoke-Dotnet {
    # 출력은 화면으로만(함수 반환값에 섞이지 않게)
    & $script:dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) 실패(종료 코드 $LASTEXITCODE)" }
}

function Find-Iscc {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Format-Size([long]$bytes) {
    return '{0:N1} MB' -f ($bytes / 1MB)
}

function Clear-RidIntermediates {
    # 자체 포함판과 프레임워크 종속판은 같은 obj\Release\<TFM>\win-x64 폴더를 쓴다.
    # 앞 게시의 중간 결과(ReadyToRun으로 컴파일한 프레임워크 어셈블리 등)가 남아 섞이면
    # 실행하자마자 coreclr에서 종료(0xC0000602)되는 파일이 만들어졌다 → 게시할 때마다 비운다.
    foreach ($proj in 'src\YTDownloader', 'src\YTDownloader.Core') {
        foreach ($kind in 'obj', 'bin') {
            $configDir = Join-Path $root "$proj\$kind\Release"
            if (-not (Test-Path $configDir)) { continue }
            Get-ChildItem $configDir -Directory |
                ForEach-Object { Join-Path $_.FullName 'win-x64' } |
                Where-Object { Test-Path $_ } |
                ForEach-Object { Remove-Item $_ -Recurse -Force }
        }
    }
}

# ───────────── 준비 ─────────────

$script:dotnet = Find-Dotnet
if (-not $script:dotnet) {
    Write-Host '.NET 10 SDK를 찾지 못했습니다.' -ForegroundColor Red
    Write-Host 'https://dotnet.microsoft.com/download/dotnet/10.0 에서 SDK(x64)를 설치한 뒤 다시 실행하세요.'
    exit 1
}

if (-not $Version) {
    $props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    if ($props -match '<Version>([^<]+)</Version>') { $Version = $Matches[1].Trim() } else { $Version = '0.0.0' }
}
if ($Version -notmatch '^[0-9A-Za-z.\-]+$') { throw "버전 형식이 올바르지 않습니다: $Version" }

$sdkVersion = (& $script:dotnet --version).Trim()
Write-Host "Video Downloader $Version 배포 빌드 (.NET SDK $sdkVersion)"
Write-Host "dotnet: $($script:dotnet)"

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $work | Out-Null
# 이전 빌드 결과가 남아 섞이지 않게
Get-ChildItem $dist -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like 'VideoDownloader-*' -or $_.Name -eq 'SHA256SUMS.txt' } |
    Remove-Item -Force

# ───────────── 테스트 ─────────────

if ($SkipTests) {
    Write-Step '테스트 건너뜀(-SkipTests)'
}
else {
    Write-Step '테스트'
    $setSkip = $SkipNetworkTests -and -not $env:YTD_SKIP_NETWORK_TESTS
    if ($setSkip) { $env:YTD_SKIP_NETWORK_TESTS = '1' }
    try {
        Invoke-Dotnet test $testProject -c Release -nologo
    }
    finally {
        if ($setSkip) { Remove-Item Env:YTD_SKIP_NETWORK_TESTS -ErrorAction SilentlyContinue }
    }
}

# ───────────── 게시·묶기 ─────────────

$licenseSource = Join-Path $root 'LICENSE'
$portableText = @'
이 파일이 있으면 Video Downloader가 설정·다운로드 기록·구성 요소(yt-dlp, FFmpeg)·로그를
이 폴더 안의 data 폴더에 저장합니다(포터블 모드). 폴더째 다른 곳으로 옮겨 써도 됩니다.

이 파일을 지우면 %LOCALAPPDATA%\VideoDownloader 에 저장합니다.
(이 폴더에 쓸 수 없을 때도 자동으로 그곳을 씁니다.)
'@

Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-Package([string]$suffix, [bool]$selfContained) {
    $label = if ($selfContained) { '자체 포함(.NET 런타임 내장)' } else { '프레임워크 종속(.NET 10 데스크톱 런타임 필요)' }
    Write-Step "게시: win-x64 $label"

    $publishDir = Join-Path $work "publish$suffix"
    $sc = if ($selfContained) { 'true' } else { 'false' }
    Clear-RidIntermediates
    Invoke-Dotnet publish $project -c Release -r win-x64 -nologo -o $publishDir `
        "--self-contained=$sc" `
        '-p:PublishSingleFile=true' `
        '-p:IncludeNativeLibrariesForSelfExtract=true' `
        '-p:PublishReadyToRun=true' `
        '-p:DebugType=none' `
        '-p:DebugSymbols=false' `
        "-p:Version=$Version"

    $exe = Join-Path $publishDir 'VideoDownloader.exe'
    if (-not (Test-Path $exe)) { throw "게시 결과에 VideoDownloader.exe가 없습니다: $publishDir" }

    # zip 안의 최상위 폴더 이름: VideoDownloader\
    $stage = Join-Path $work "stage$suffix"
    $appDir = Join-Path $stage 'VideoDownloader'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    # 실행에 필요한 파일만(WebView2 패키지가 함께 내놓는 IntelliSense용 .xml 문서 등은 뺀다)
    Get-ChildItem $publishDir -File | Where-Object { $_.Extension -in '.exe', '.dll' } | Copy-Item -Destination $appDir
    [IO.File]::WriteAllText((Join-Path $appDir 'portable.txt'), $portableText, $utf8Bom)
    # 바로 가기용 아이콘 파일(실행 파일 아이콘과 같음). 바로 가기가 이 파일을 가리키면 Windows 아이콘 캐시의 영향을 받지 않는다
    Copy-Item (Join-Path $root 'src\YTDownloader\Assets\app.ico') (Join-Path $appDir 'VideoDownloader.ico')
    if (Test-Path $licenseSource) { Copy-Item $licenseSource (Join-Path $appDir 'LICENSE.txt') }

    $zip = Join-Path $dist "VideoDownloader-$Version-win-x64$suffix.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

    $files = Get-ChildItem $appDir -File | ForEach-Object { "$($_.Name) ($(Format-Size $_.Length))" }
    Write-Host ("  포함: " + ($files -join ', '))
    $result = @(Get-Item $zip)

    if ($selfContained -and -not $SkipInstaller) {
        $iscc = Find-Iscc
        if (-not $iscc) {
            Write-Host '  Inno Setup 6(ISCC.exe)을 찾지 못해 설치 프로그램은 건너뜁니다. https://jrsoftware.org/isdl.php' -ForegroundColor Yellow
        }
        else {
            Write-Step '설치 프로그램(Inno Setup)'
            & $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$publishDir" "/DOutputDir=$dist" (Join-Path $root 'packaging\VideoDownloader.iss') | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "ISCC 실패(종료 코드 $LASTEXITCODE)" }
            $setup = Join-Path $dist "VideoDownloader-$Version-win-x64-setup.exe"
            if (-not (Test-Path $setup)) { throw "설치 프로그램이 만들어지지 않았습니다: $setup" }
            $result = @(Get-Item $setup) + $result
        }
    }
    return $result
}

$zips = @()
$zips += New-Package '-portable' $true
if ($FrameworkDependent) { $zips += New-Package '-framework-dependent' $false }

# ───────────── 체크섬·정리 ─────────────

Write-Step '체크섬'
$sumLines = $zips | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
$sumsPath = Join-Path $dist 'SHA256SUMS.txt'
[IO.File]::WriteAllLines($sumsPath, [string[]]$sumLines)
$sumLines | ForEach-Object { Write-Host "  $_" }

Remove-Item $work -Recurse -Force

Write-Step '완료'
foreach ($z in $zips) { Write-Host ("  {0}  ({1})" -f $z.FullName, (Format-Size $z.Length)) -ForegroundColor Green }
Write-Host "  $sumsPath"
