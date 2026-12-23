<img src="docs/images/icon.png" width="96" alt="Video Downloader">

# Video Downloader

[한국어](README.md) · [Download](../../releases/latest)

Video Downloader is a Windows app with YouTube built right into it. Browse and watch the way you normally would, and when you find something you want to keep, hit **Download** on the video page.
No copying links into some other website, no extra steps.

![Picking two ranges of "Me at the zoo" and downloading them with Video Downloader](docs/images/demo.gif)

- Save as video (MP4), MP3 or M4A, at anything from the best available quality down to 360p.
- Save just the parts you need. You can mark several ranges in one video and download them in one go.
- Download a whole playlist at once.
- The download list floats over YouTube, so opening it doesn't shrink what you're watching.
- Subtitles, the thumbnail, and details like title and channel are written into the file.
- Available in English, Español, 한국어, 中文, 日本語, Русский, Deutsch and Français.

## Download

Grab the files from the [Releases](../../releases/latest) page.

- **setup.exe**: the installer. Most people want this one. It doesn't need admin rights.
- **portable.zip**: unzip and run, no installation. Handy on a USB stick or if you move between PCs.
- **SHA256SUMS.txt**: checksums, if you want to make sure your download is intact.

Works on Windows 10 (64-bit) and Windows 11. .NET is bundled, so there's nothing else to install.

The app isn't code-signed, so Windows may show "Windows protected your PC" the first time. Click **More info → Run anyway**.

To update, just run the newer setup.exe. Your settings and download history stay put.

### First launch

The first time you open it, the app fetches the tools it needs to download videos ([yt-dlp](https://github.com/yt-dlp/yt-dlp) and [FFmpeg](https://github.com/FFmpeg-Builds/FFmpeg-Builds)). That's about 230 MB, so give it a minute or two depending on your connection.
They only ever come from each project's official GitHub releases, and each file is checked against the published checksum before it's installed.
If you don't have Node.js 22 or later, it also fetches [Deno](https://github.com/denoland/deno), which YouTube downloads need these days.

The built-in YouTube view runs on Microsoft Edge WebView2, which ships with Windows 11 and up-to-date Windows 10. If yours is missing it, the app will point you to the download.

## How to use it

1. Find a video in the built-in YouTube. You can also type a search into the address bar at the top, paste a YouTube link (videos, Shorts, playlists, youtu.be), or drag a link onto the window.
2. On the video page, click **Download** in the top right (Ctrl+D).
3. Pick a format and quality and click **Download**. The list opens at the bottom and shows the progress. When it's done, the ▶ button opens the file.

<img src="docs/images/download-dialog.png" width="640" alt="Download dialog">

In the download dialog you can choose:

- **Format**: video (MP4), MP3 (128–320 kbps) or M4A. M4A saves YouTube's audio as-is, without re-encoding, so there's no quality loss.
- **Quality**: H.264 by default, which plays on pretty much every TV and phone. You can switch to VP9 in Settings for smaller files.
- **Range**: type a start and end time, or drag the handles on the slider, to save only part of a video. Want more than one part? Click **+ Add range** or drag across an empty stretch of the slider, up to eight ranges per video. Each range has its own color, and right-clicking one removes it. Every range is saved as a separate file, named like `Title (0.03-0.08).mp4`. Nothing is re-encoded, so it's quick.
- **Subtitles**: if the video has them, they go into the file. By default you get your display language plus English; you can change that in Settings.
- **Audio language**: for videos with several dubbed tracks, pick the one you want.

Click Download on a playlist page and you can take the whole thing or pick the videos you want. Private and deleted videos are skipped automatically.
If you close the app mid-download, it picks up where it left off next time.
Download the same video twice and the first file is left alone; the new one is saved as `Title (2).mp4`.

To fold the download list away or bring it back, click the small tab above it or press Ctrl+J. Drag the list's top edge to change its height.

Copy a YouTube link somewhere else and switch back to the app, and a **Download now** button pops up near the bottom. You can turn that off in Settings.

The display language follows Windows at first. Change it under **Settings → General → Display language**; the built-in YouTube switches along with it.

### Keyboard shortcuts

| Shortcut | What it does |
| --- | --- |
| Ctrl+L, F6, Alt+D | Jump to the address bar |
| Ctrl+D | Download the current video |
| Ctrl+J | Show or hide the download list |
| F5, Ctrl+R | Reload |
| Alt+←, Alt+→ | Back, forward |
| Ctrl+, | Settings |
| Ctrl++, Ctrl+-, Ctrl+0 | Zoom in, zoom out, reset zoom |
| Delete / Enter | (in the download list) Remove from the list, keeping the file / Open the file |

## On a slower PC

The defaults are already tuned to keep things light, but if it still feels sluggish, have a look at these in **Settings**.

<img src="docs/images/settings.png" width="560" alt="Settings window">

- Drop **Simultaneous downloads** from 2 to 1, or set a **Speed limit**.
- **Run downloads and conversions at low priority** is on by default, so playback stutters less while something is downloading.
- **Playback codec** is set to **No AV1** by default. On PCs that can't decode AV1 in hardware, AV1 video can max out the CPU. If playback still stutters, try **H.264 only**.
- When you minimize the window, the built-in browser is paused to save memory. Audio that's already playing keeps going.

## Troubleshooting

- **Downloads suddenly stop working**: YouTube changes things now and then, and yt-dlp usually needs an update to catch up. Go to **Settings → Advanced → Check all for updates**. The app also checks on its own once a day.
- **Age-restricted videos, or a "confirm you're not a bot" error**: sign in to YouTube inside the app, then under **Settings → Advanced → Use login cookies**, pick **Use the built-in view's login**.
- **The YouTube view is black or glitchy**: turn off hardware acceleration under **Settings → General** and restart the app.
- **Your antivirus blocks the tools**: add the app's folder to your antivirus exclusions, then reinstall the tools as the error message describes.
- **Something else is wrong**: try **Run self-test** under **Settings → Diagnostics**. It checks folder permissions, the tools, your network and an actual YouTube lookup in one go. If you open an [issue](../../issues), paste in what **Copy diagnostics** gives you. It makes tracking the problem down a lot easier.

## Where things are saved

Videos go to your Windows **Downloads** folder by default. You can change that in Settings.

Settings, download history and the downloaded tools live in a different place depending on which version you use:

- Installer: `%LOCALAPPDATA%\VideoDownloader`. When you uninstall, you'll be asked whether to delete this too.
- Portable: the `data` folder next to the app. Move the whole folder and everything comes along; delete the folder and it's gone.

## Please note

YouTube's Terms of Service don't allow downloads that YouTube hasn't permitted. Please only use this app for your own videos, or ones whose owner has said it's fine. Re-uploading copyrighted videos or using them commercially without permission can also break copyright law.

If you turn on **Use login cookies**, YouTube could suspend that account, so only use it when you really need to. Video Downloader isn't affiliated with YouTube or Google.

## Building it yourself

You'll need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build YTDownloader.sln
dotnet test tests\YTDownloader.Tests
.\build.ps1
```

`build.ps1` runs the tests, then puts the installer, the portable zip and the checksum file in `dist`. Building the installer needs [Inno Setup 6](https://jrsoftware.org/isdl.php); without it you just get the zip.
Use `.\build.ps1 -SkipNetworkTests` to test without internet access, and add `-FrameworkDependent` if you also want a smaller zip for PCs that already have the .NET 10 Desktop Runtime.
The tests that do real downloads only run after you've launched the Debug build once so it can fetch the tools.

- `src\YTDownloader`: the UI (WPF, WebView2)
- `src\YTDownloader.Core`: downloading, tool management, settings and the rest of the core
- `tests\YTDownloader.Tests`: tests (xUnit)
- `packaging\VideoDownloader.iss`: the installer script

## Third-party tools

None of these are bundled with the app. They're fetched from their official releases on first launch.

- [yt-dlp](https://github.com/yt-dlp/yt-dlp): looks up and downloads videos (Unlicense)
- [FFmpeg](https://github.com/FFmpeg-Builds/FFmpeg-Builds): merges video and audio, converts to MP3 (GPL)
- [Deno](https://github.com/denoland/deno): runs the JavaScript YouTube requires (MIT)
- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/): the built-in YouTube view

Video Downloader itself is released under the [MIT License](LICENSE).
