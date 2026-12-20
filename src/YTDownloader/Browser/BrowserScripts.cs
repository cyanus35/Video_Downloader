using YTDownloader.Core;

namespace YTDownloader;

/// <summary>내장 브라우저(WebView2)에 넣는 스크립트.</summary>
public static class BrowserScripts
{
    /// <summary>
    /// YouTube가 고르는 재생 코덱을 제한한다(h264ify와 같은 방식).
    /// 저사양 PC는 AV1(또는 VP9)을 하드웨어로 디코딩하지 못하면 CPU 사용률이 크게 올라 끊긴다.
    /// 페이지 스크립트보다 먼저 실행되도록 AddScriptToExecuteOnDocumentCreatedAsync로 등록한다.
    /// </summary>
    public static string? CodecFilter(PlaybackCodecMode mode)
    {
        if (mode == PlaybackCodecMode.Auto) return null;
        var h264Only = mode == PlaybackCodecMode.H264Only ? "true" : "false";
        return """
(() => {
  'use strict';
  if (window.__ytdCodecFilter) return;
  window.__ytdCodecFilter = true;
  const H264_ONLY = __H264ONLY__;
  const blocked = (type) => {
    if (typeof type !== 'string') return false;
    const t = type.toLowerCase();
    if (t.includes('av01') || t.includes('av1')) return true;
    if (H264_ONLY && t.startsWith('video/') && (t.includes('vp9') || t.includes('vp09') || t.includes('vp8') || t.includes('webm'))) return true;
    return false;
  };
  const wrapIsTypeSupported = (ctor) => {
    try {
      if (!ctor || typeof ctor.isTypeSupported !== 'function') return;
      const orig = ctor.isTypeSupported.bind(ctor);
      ctor.isTypeSupported = (type) => blocked(type) ? false : orig(type);
    } catch (e) { }
  };
  wrapIsTypeSupported(window.MediaSource);
  wrapIsTypeSupported(window.ManagedMediaSource);
  wrapIsTypeSupported(window.WebKitMediaSource);
  try {
    const proto = HTMLMediaElement.prototype;
    const origCanPlay = proto.canPlayType;
    proto.canPlayType = function (type) { return blocked(type) ? '' : origCanPlay.call(this, type); };
  } catch (e) { }
  try {
    const mc = navigator.mediaCapabilities;
    if (mc && typeof mc.decodingInfo === 'function') {
      const origInfo = mc.decodingInfo.bind(mc);
      mc.decodingInfo = (config) => {
        if (config && config.video && blocked(config.video.contentType)) {
          return Promise.resolve({ supported: false, smooth: false, powerEfficient: false });
        }
        return origInfo(config);
      };
    }
  } catch (e) { }
})();
""".Replace("__H264ONLY__", h264Only, StringComparison.Ordinal);
    }

    public const string ExitFullscreen = "try { if (document.fullscreenElement) document.exitFullscreen(); } catch (e) {}";
}
