using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace YTDownloader.Core;

/// <summary>
/// 앱이 실행한 모든 외부 프로세스(yt-dlp → ffmpeg/deno 자식 포함)를 하나의 Windows 작업 개체에 묶는다.
/// - 앱이 어떤 이유로 종료되든(충돌 포함) 핸들이 닫히면서 자식 프로세스도 함께 종료 → 고아 프로세스·잠긴 파일 방지
/// - 자식 프로세스가 충돌해도 "작동이 중지되었습니다" 대화상자로 멈추지 않고 즉시 종료
/// </summary>
internal static class JobObject
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x00000400;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    private static readonly Lazy<SafeFileHandle?> Handle = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);
    private static int _warned;

    public static bool TryAssign(Process process)
    {
        var job = Handle.Value;
        if (job == null || job.IsInvalid) return false;
        try
        {
            if (AssignProcessToJobObject(job, process.Handle)) return true;
            var err = Marshal.GetLastWin32Error();
            if (Interlocked.Exchange(ref _warned, 1) == 0)
                Log.Warn($"작업 개체 할당 실패(Win32 {err}). 앱 종료 시 외부 프로세스가 남을 수 있습니다.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 프로세스가 이미 종료됨
        }
        return false;
    }

    private static SafeFileHandle? Create()
    {
        try
        {
            var handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle.IsInvalid)
            {
                Log.Warn($"작업 개체 생성 실패(Win32 {Marshal.GetLastWin32Error()})");
                return null;
            }

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION;
            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ptr, (uint)size))
                {
                    Log.Warn($"작업 개체 설정 실패(Win32 {Marshal.GetLastWin32Error()})");
                    handle.Dispose();
                    return null;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            // 핸들은 일부러 닫지 않는다: 앱 프로세스가 끝날 때 OS가 닫으며 자식들을 정리
            return handle;
        }
        catch (Exception ex)
        {
            Log.Warn("작업 개체를 사용할 수 없습니다.", ex);
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle hJob, IntPtr hProcess);
}
