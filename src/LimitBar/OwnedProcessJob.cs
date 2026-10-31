// 앱이 직접 시작한 보조 프로세스의 소유권 관리.
// 기존 Codex 앱이나 다른 프로세스를 검색해서 이 Job에 붙이지 않습니다.
// Job 핸들이 닫힐 때 소유한 프로세스만 정리하고 낮은 우선순위를 적용합니다.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LimitBar
{
    // 이름 없는 Job에는 이 앱이 만든 보조 프로세스만 넣습니다.
    internal sealed class OwnedProcessJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr MinWorkingSet, MaxWorkingSet;
            internal uint ActiveProcesses;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters { internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            internal BasicLimits Basic;
            internal IoCounters Io;
            internal UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits limits, uint length);
        [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        private IntPtr handle;
        internal bool Attached { get { return handle != IntPtr.Zero; } }
        internal OwnedProcessJob(Process process)
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return;
            var limits = new ExtendedLimits(); limits.Basic.Flags = 0x2000 | 0x20; // KILL_ON_JOB_CLOSE | PRIORITY_CLASS
            limits.Basic.Priority = 0x4000; // BELOW_NORMAL_PRIORITY_CLASS
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))) || !AssignProcessToJobObject(handle, process.Handle)) Dispose();
        }
        public void Dispose() { if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; } }
    }
}
