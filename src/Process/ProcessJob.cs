// Job Object do Windows: mantém a árvore de processos do launcher junta.
// Quando o processo dono morre (inclusive Stop-Process/Shift+F5), o kernel
// encerra todos os processos atribuídos ao job. Fora do Windows é um no-op.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pi.Harness.Process;

using SysProcess = System.Diagnostics.Process;

public sealed class ProcessJob : IDisposable
{
    private IntPtr _handle;
    private bool _disposed;

    private ProcessJob(IntPtr handle)
    {
        _handle = handle;
    }

    internal IntPtr GetHandle() => _handle;

    /// <summary>Cria o job e atribui o processo atual; null fora do Windows.</summary>
    public static ProcessJob? CreateForCurrentProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var limits = new JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            LimitFlags = JobObjectLimitKillOnJobClose
        };
        var size = (uint)Marshal.SizeOf(limits);
        var pointer = Marshal.AllocHGlobal((int)size);

        try
        {
            Marshal.StructureToPtr(limits, pointer, false);
            SetInformationJobObject(handle, JobObjectBasicLimitInformation, pointer, size);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        var job = new ProcessJob(handle);
        job.Assign(SysProcess.GetCurrentProcess().Handle);
        return job;
    }

    /// <summary>Atribui um processo filho ao job; falha é best-effort.</summary>
    public bool Assign(SysProcess process)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            return Assign(process.Handle);
        }
        catch (InvalidOperationException)
        {
            // O processo saiu entre a criação e a atribuição.
            return false;
        }
    }

    public bool Assign(IntPtr processHandle)
    {
        if (_disposed || _handle == IntPtr.Zero || processHandle == IntPtr.Zero)
        {
            return false;
        }

        return AssignProcessToJobObject(_handle, processHandle);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_handle != IntPtr.Zero)
        {
            // Fechar o último handle do job dispara o KILL_ON_JOB_CLOSE.
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectBasicLimitInformation = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public uint MinimumWorkingSetSize;
        public uint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr job,
        int infoClass,
        IntPtr jobObjectInfo,
        uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
