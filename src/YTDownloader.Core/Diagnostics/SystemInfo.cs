using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace YTDownloader.Core;

/// <summary>버그 보고/진단용 환경 정보.</summary>
public static class SystemInfo
{
    public static string AppVersion { get; } =
        (Assembly.GetEntryAssembly() ?? typeof(SystemInfo).Assembly).GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>표시 언어가 정해지기 전(시작 로그)에도 쓰이므로 값을 저장하지 않고 읽을 때마다 만든다(드물게 쓰임).</summary>
    public static string OsDescription => BuildOsDescription();

    private static string BuildOsDescription()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            int build = Environment.OSVersion.Version.Build;
            // ProductName은 Windows 11에서도 "Windows 10"으로 나오므로 빌드 번호로 판별
            string name = build >= 22000 ? "Windows 11" : "Windows 10";
            string? edition = key?.GetValue("EditionID") as string;
            string? display = key?.GetValue("DisplayVersion") as string;
            object? ubr = key?.GetValue("UBR");
            var text = L.F("{0} {1} {2} (빌드 {3}.{4})", name, edition, display, build, ubr);
            while (text.Contains("  ", StringComparison.Ordinal)) text = text.Replace("  ", " ", StringComparison.Ordinal);
            return text.Trim();
        }
        catch
        {
            return RuntimeInformation.OSDescription;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    public static (ulong Total, ulong Available, uint LoadPercent) GetMemoryStatus()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? (m.ullTotalPhys, m.ullAvailPhys, m.dwMemoryLoad) : (0UL, 0UL, 0U);
        }
        catch
        {
            return (0UL, 0UL, 0U);
        }
    }

    public static string GetSummary()
    {
        var sb = new StringBuilder();
        var (total, avail, load) = GetMemoryStatus();
        sb.AppendLine(L.F("앱 버전: {0}", AppVersion));
        sb.AppendLine(L.F("운영체제: {0} / {1}", OsDescription, RuntimeInformation.OSArchitecture));
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine(L.F("CPU 논리 코어: {0}", Environment.ProcessorCount));
        sb.AppendLine(L.F("시스템 메모리: 전체 {0}, 여유 {1} (사용률 {2}%)", Fmt.Bytes((long)total), Fmt.Bytes((long)avail), load));
        try
        {
            using var p = Process.GetCurrentProcess();
            var up = DateTime.Now - p.StartTime;
            sb.AppendLine(L.F("앱 메모리: 작업 집합 {0}, 개인 {1}, GC 힙 {2}", Fmt.Bytes(p.WorkingSet64), Fmt.Bytes(p.PrivateMemorySize64), Fmt.Bytes(GC.GetTotalMemory(false))));
            sb.AppendLine(L.F("실행 시간: {0}:{1:00}:{2:00}", (int)up.TotalHours, up.Minutes, up.Seconds));
        }
        catch { }
        if (AppPaths.IsInitialized)
            sb.AppendLine(L.F("데이터 폴더: {0}{1}", AppPaths.DataDir, (AppPaths.IsPortable ? L.T(" (포터블)") : "")));
        return sb.ToString();
    }
}
