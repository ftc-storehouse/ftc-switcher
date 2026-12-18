using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace FtcSwitcher;

internal enum StartupRegistrationMode
{
    Disabled = 0,
    LegacyRegistryRun = 1,
    ElevatedTaskScheduler = 2
}

internal sealed record StartupStatusReport(
    bool Enabled,
    StartupRegistrationMode Mode,
    bool IsCurrentProcessElevated,
    string CurrentPriorityClass,
    string TaskName,
    string? ExecutablePath,
    string Message);

/// <summary>
/// Win32 Job Object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> so background CLI tools
/// (such as <c>agy.exe</c>) can never leave detached updater grandchildren alive or flash a terminal.
/// </summary>
internal sealed class HiddenChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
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
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInfo
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JobObjectExtendedLimitInfo lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SecurityAttributes lpSecurityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConnectNamedPipe(IntPtr hNamedPipe, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DisconnectNamedPipe(IntPtr hNamedPipe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(IntPtr hFile, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);

    private static readonly IntPtr InvalidHandleValue = new(-1);
    private const uint PipeAccessInbound = 0x00000001;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint ErrorPipeConnected = 535;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;

    private IntPtr _handle;
    private int _disposed;

    public bool IsValid => _handle != IntPtr.Zero && Volatile.Read(ref _disposed) == 0;

    public HiddenChildProcessJob()
    {
        try
        {
            var h = CreateJobObjectW(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return;
            var info = new JobObjectExtendedLimitInfo
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose
                }
            };
            if (!SetInformationJobObject(h, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JobObjectExtendedLimitInfo>()))
            {
                CloseHandle(h);
                return;
            }
            _handle = h;
        }
        catch
        {
            _handle = IntPtr.Zero;
        }
    }

    public bool TryAssign(Process? process)
    {
        if (!IsValid || process is null) return false;
        try
        {
            if (process.HasExited) return false;
            return AssignProcessToJobObject(_handle, process.Handle);
        }
        catch
        {
            return false;
        }
    }

    public bool TryAssignHandle(IntPtr processHandle)
    {
        if (!IsValid || processHandle == IntPtr.Zero) return false;
        try { return AssignProcessToJobObject(_handle, processHandle); }
        catch { return false; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero)
        {
            try { CloseHandle(h); } catch { }
        }
    }
}

/// <summary>
/// Manages zero-delay elevated Windows Task Scheduler logon startup (<c>ONLOGON</c> + <c>HighestAvailable</c>
/// + XML <c>Priority=1</c>), 5-second startup CPU boost, cross-integrity NamedPipe wake ACLs,
/// UIPI drag-drop filtering, and safe desktop-user de-elevation when launching child desktop IDEs.
/// </summary>
internal static class StartupElevationService
{
    public const string ElevatedTaskName = "FtcSwitcher_AutoStart_Elevated";
    public const string ElevatedTaskFullPath = "\\" + ElevatedTaskName;
    public const int DefaultTaskPriority = 1; // High CPU + Normal I/O (avoids schtasks default Priority=7 throttling)
    private const string LegacyRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string TaskCacheTreeKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + ElevatedTaskName;

    private static readonly object BoostLock = new();
    private static System.Threading.Timer? _boostResetTimer;
    private static volatile bool _boostActive;

    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenAssignPrimary = 0x0001;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const uint MaximumAllowed = 0x02000000;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNewConsole = 0x00000010;
    private const uint CreateNoWindowFlag = 0x08000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint MsgfltAllow = 1;
    private const uint WmDropFiles = 0x0233;
    private const uint WmCopyData = 0x004A;
    private const uint WmCopyGlobalData = 0x0049;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes, int impersonationLevel, int tokenType, out IntPtr phNewToken);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoW lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SecurityAttributes lpSecurityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConnectNamedPipe(IntPtr hNamedPipe, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DisconnectNamedPipe(IntPtr hNamedPipe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(IntPtr hFile, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);

    private static readonly IntPtr InvalidHandleValue = new(-1);
    private const uint PipeAccessInbound = 0x00000001;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint ErrorPipeConnected = 535;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;

    public static bool IsStartupBoostActive => _boostActive;

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string GetCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? Environment.UserName;
        }
        catch
        {
            return Environment.UserName;
        }
    }

    public static string GetCurrentPriorityName()
    {
        try { return Process.GetCurrentProcess().PriorityClass.ToString(); }
        catch { return "Normal"; }
    }

    public static bool ApplyStartupPriorityBoost(TimeSpan duration, Action? onRestored = null)
    {
        if (duration <= TimeSpan.Zero) duration = TimeSpan.FromSeconds(5);
        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.PriorityClass = ProcessPriorityClass.High;
            _boostActive = true;
            lock (BoostLock)
            {
                _boostResetTimer?.Dispose();
                _boostResetTimer = new System.Threading.Timer(_ =>
                {
                    RestoreNormalPriority();
                    try { onRestored?.Invoke(); } catch { }
                }, null, duration, Timeout.InfiniteTimeSpan);
            }
            return true;
        }
        catch
        {
            _boostActive = false;
            return false;
        }
    }

    public static void RestoreNormalPriority()
    {
        lock (BoostLock)
        {
            _boostResetTimer?.Dispose();
            _boostResetTimer = null;
        }
        _boostActive = false;
        try
        {
            using var proc = Process.GetCurrentProcess();
            if (proc.PriorityClass == ProcessPriorityClass.High || proc.PriorityClass == ProcessPriorityClass.AboveNormal)
                proc.PriorityClass = ProcessPriorityClass.Normal;
        }
        catch { }
    }

    public static bool IsElevatedTaskRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(TaskCacheTreeKeyPath, false);
            if (key is not null) return true;
        }
        catch { }

        // Fallback check if registry view is restricted
        try
        {
            var (code, _) = RunHiddenCommand("schtasks.exe", $"/Query /TN \"{ElevatedTaskFullPath}\"", 3000);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsLegacyRegistryStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, false);
            return !string.IsNullOrWhiteSpace(key?.GetValue("FtcSwitcher") as string);
        }
        catch
        {
            return false;
        }
    }

    public static StartupStatusReport QueryStatus(string? executablePath = null)
    {
        var elevatedTask = IsElevatedTaskRegistered();
        var legacyRun = IsLegacyRegistryStartupEnabled();
        var mode = elevatedTask
            ? StartupRegistrationMode.ElevatedTaskScheduler
            : legacyRun ? StartupRegistrationMode.LegacyRegistryRun : StartupRegistrationMode.Disabled;
        var isAdmin = IsCurrentProcessElevated();
        var prio = GetCurrentPriorityName();
        var msg = mode switch
        {
            StartupRegistrationMode.ElevatedTaskScheduler => "已启用任务计划程序零延迟管理员自启（ONLOGON 0s · HighestAvailable · Priority=1）",
            StartupRegistrationMode.LegacyRegistryRun => "已启用旧版注册表开机自启（建议重新勾选升级为管理员零延迟极速模式）",
            _ => "未启用开机自启"
        };
        return new StartupStatusReport(mode != StartupRegistrationMode.Disabled, mode, isAdmin, prio, ElevatedTaskName, executablePath ?? Environment.ProcessPath, msg);
    }

    /// <summary>
    /// Builds a standards-compliant Windows Task Scheduler 1.2 XML definition:
    /// <c>ONLOGON</c>, <c>Delay=PT0S</c>, <c>RunLevel=HighestAvailable</c>, <c>Priority=1</c> (High),
    /// battery-safe, unlimited execution time, and <c>--background --startup-boost</c>.
    /// </summary>
    internal static string BuildElevatedTaskXml(
        string executablePath,
        string userSid,
        string arguments = "--background --startup-boost",
        int priority = DefaultTaskPriority)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("可执行文件路径不能为空。", nameof(executablePath));
        if (string.IsNullOrWhiteSpace(userSid))
            throw new ArgumentException("用户标识不能为空。", nameof(userSid));

        var fullExe = Path.GetFullPath(executablePath);
        var workDir = Path.GetDirectoryName(fullExe) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Clamp strictly to [1..10]: NEVER allow 0 (Realtime), which can freeze mouse/keyboard input drivers!
        var safePriority = Math.Clamp(priority, 1, 10);

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "FTC Switcher 零延迟管理员高优先级开机自启（自动同步云端 Skill/MCP/记忆并支持管理员窗口热键悬浮球）"),
                    new XElement(ns + "Author", "FTC Switcher")),
                new XElement(ns + "Triggers",
                    new XElement(ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "UserId", userSid),
                        new XElement(ns + "Delay", "PT0S"))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", userSid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "true"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", safePriority.ToString())),
                new XElement(ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", fullExe),
                        new XElement(ns + "Arguments", arguments),
                        new XElement(ns + "WorkingDirectory", workDir)))));

        using var sw = new Utf16StringWriter();
        doc.Save(sw);
        return sw.ToString();
    }

    public static bool EnableElevatedStartup(string executablePath, out string message, bool allowUacPrompt = true)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            message = "无法定位 FtcSwitcher.exe 路径。";
            return false;
        }

        if (!IsCurrentProcessElevated())
        {
            if (!allowUacPrompt)
            {
                message = "注册管理员零延迟任务计划需要管理员权限。";
                return false;
            }
            return RunElevatedSelfHelper($"--install-startup-task --startup-exe \"{Path.GetFullPath(executablePath)}\"", out message);
        }

        string? tmpXml = null;
        try
        {
            var xml = BuildElevatedTaskXml(executablePath, GetCurrentUserSid());
            tmpXml = Path.Combine(Path.GetTempPath(), $"ftc-startup-task-{Guid.NewGuid():N}.xml");
            File.WriteAllText(tmpXml, xml, Encoding.Unicode);

            var (code, output) = RunHiddenCommand("schtasks.exe", $"/Create /TN \"{ElevatedTaskFullPath}\" /XML \"{tmpXml}\" /F", 10_000);
            if (code != 0)
            {
                message = string.IsNullOrWhiteSpace(output)
                    ? $"注册任务计划失败（退出码 {code}）。"
                    : $"注册任务计划失败：{output.Trim()}";
                return false;
            }

            ClearLegacyRegistryStartup();
            message = "已开启管理员零延迟极速开机自启（ONLOGON 0s · HighestAvailable · Priority=1），下次开机免弹窗秒启。";
            return true;
        }
        catch (Exception ex)
        {
            message = $"注册管理员自启任务异常：{ex.Message}";
            return false;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tmpXml))
                try { File.Delete(tmpXml); } catch { }
        }
    }

    public static bool DisableElevatedStartup(out string message, bool allowUacPrompt = true)
    {
        ClearLegacyRegistryStartup();
        if (!IsElevatedTaskRegistered())
        {
            message = "已关闭开机自启。";
            return true;
        }

        if (!IsCurrentProcessElevated())
        {
            if (!allowUacPrompt)
            {
                message = "删除管理员计划任务需要管理员权限。";
                return false;
            }
            return RunElevatedSelfHelper("--remove-startup-task", out message);
        }

        var (code, output) = RunHiddenCommand("schtasks.exe", $"/Delete /TN \"{ElevatedTaskFullPath}\" /F", 10_000);
        if (code != 0 && IsElevatedTaskRegistered())
        {
            message = string.IsNullOrWhiteSpace(output) ? $"删除计划任务失败（退出码 {code}）。" : $"删除计划任务失败：{output.Trim()}";
            return false;
        }

        message = "已关闭开机自启并清理任务计划。";
        return true;
    }

    public static void ClearLegacyRegistryStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, true);
            key?.DeleteValue("FtcSwitcher", false);
            key?.DeleteValue("CodexModeSwitcher", false);
        }
        catch { }
    }

    public static bool TryRelaunchElevated(string arguments, out string error)
    {
        error = string.Empty;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            error = "无法获取当前可执行文件路径。";
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "已取消 UAC 管理员授权。";
            return false;
        }
        catch (Exception ex)
        {
            error = $"请求管理员提权失败：{ex.Message}";
            return false;
        }
    }

    private static bool RunElevatedSelfHelper(string arguments, out string message)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            message = "无法定位 FtcSwitcher.exe。";
            return false;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (proc is null)
            {
                message = "无法启动管理员配置辅助进程。";
                return false;
            }
            proc.WaitForExit(15_000);
            if (proc.HasExited && proc.ExitCode == 0)
            {
                message = arguments.Contains("--remove", StringComparison.OrdinalIgnoreCase)
                    ? "已关闭开机自启并移除任务计划。"
                    : "已开启管理员零延迟极速开机自启（ONLOGON 0s · HighestAvailable · Priority=1）。";
                return true;
            }
            message = $"管理员任务配置未完成（退出码 {(proc.HasExited ? proc.ExitCode : -1)}）。";
            return false;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            message = "你已取消 UAC 授权，开机自启状态未变更。";
            return false;
        }
        catch (Exception ex)
        {
            message = $"执行管理员任务配置失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Listens for a single wake command byte over a Win32 Named Pipe configured with BOTH
    /// explicit current-user DACL and Medium Mandatory Integrity Label (<c>S:(ML;;NW;;;ME)</c>),
    /// so Medium-IL desktop shortcut double-clicks can reliably wake an Elevated Admin instance.
    /// </summary>
    public static Task<int> ListenSingleWakeByteAsync(string pipeName, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var fullName = $@"\\.\pipe\{pipeName}";
            var sid = GetCurrentUserSid();
            // Grant current user & Administrators access + Medium Integrity SACL so Medium-IL callers can write!
            var sddl = $"D:(A;;GA;;;BA)(A;;GRGW;;;{sid})S:(ML;;NW;;;ME)";
            IntPtr sdPtr = IntPtr.Zero;
            IntPtr pipe = InvalidHandleValue;
            try
            {
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sdPtr, out _))
                    ConvertStringSecurityDescriptorToSecurityDescriptorW("D:(A;;GRGW;;;AU)S:(ML;;NW;;;ME)", 1, out sdPtr, out _);

                var sa = new SecurityAttributes
                {
                    nLength = Marshal.SizeOf<SecurityAttributes>(),
                    lpSecurityDescriptor = sdPtr,
                    bInheritHandle = false
                };

                pipe = CreateNamedPipeW(fullName, PipeAccessInbound, PipeTypeByte | PipeWait, 1, 64, 64, 0, ref sa);
                if (pipe == InvalidHandleValue || pipe == IntPtr.Zero)
                    return -1;

                using var cancelReg = ct.Register(() =>
                {
                    try { CancelIoEx(pipe, IntPtr.Zero); } catch { }
                    // Nudge blocking ConnectNamedPipe if still waiting
                    TrySendWakeByte(pipeName, 0, 100);
                });

                if (ct.IsCancellationRequested) return -1;

                bool connected = ConnectNamedPipe(pipe, IntPtr.Zero);
                if (!connected && Marshal.GetLastWin32Error() != ErrorPipeConnected)
                    return -1;

                if (ct.IsCancellationRequested) return -1;

                var buf = new byte[1];
                if (ReadFile(pipe, buf, 1, out var read, IntPtr.Zero) && read == 1)
                    return buf[0];
                return -1;
            }
            catch
            {
                return -1;
            }
            finally
            {
                if (pipe != InvalidHandleValue && pipe != IntPtr.Zero)
                {
                    try { DisconnectNamedPipe(pipe); } catch { }
                    try { CloseHandle(pipe); } catch { }
                }
                if (sdPtr != IntPtr.Zero)
                    try { LocalFree(sdPtr); } catch { }
            }
        }, ct);
    }

    public static bool TrySendWakeByte(string pipeName, byte command, uint timeoutMs = 400)
    {
        var fullName = $@"\\.\pipe\{pipeName}";
        IntPtr h = InvalidHandleValue;
        try
        {
            _ = WaitNamedPipeW(fullName, timeoutMs);
            h = CreateFileW(fullName, GenericWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (h == InvalidHandleValue || h == IntPtr.Zero) return false;
            var buf = new[] { command };
            return WriteFile(h, buf, 1, out var written, IntPtr.Zero) && written == 1;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (h != InvalidHandleValue && h != IntPtr.Zero)
                try { CloseHandle(h); } catch { }
        }
    }

    /// <summary>
    /// Allows drag-and-drop messages from standard Medium-IL Windows Explorer when running Elevated.
    /// </summary>
    public static void EnableElevatedFileDrop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsCurrentProcessElevated()) return;
        try
        {
            ChangeWindowMessageFilterEx(hwnd, WmDropFiles, MsgfltAllow, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WmCopyData, MsgfltAllow, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WmCopyGlobalData, MsgfltAllow, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>
    /// Launches a child desktop application (such as Antigravity or Codex) using the interactive
    /// desktop Explorer's non-elevated user token when FtcSwitcher itself is running as Administrator,
    /// preventing external Electron/IDE windows from unexpectedly inheriting Admin elevation.
    /// Automatically falls back to standard <see cref="Process.Start(ProcessStartInfo)"/> if unavailable.
    /// </summary>
    /// <summary>
    /// Starts a child process strictly at non-elevated (Medium IL) privilege.
    /// When the current process is already non-elevated, starts directly via <see cref="Process.Start(ProcessStartInfo)"/>.
    /// When elevated, enables <c>SeIncreaseQuotaPrivilege</c> and spawns via the desktop Shell's Medium-IL token
    /// using <c>CreateProcessWithTokenW</c>; NEVER silently falls back to inheriting an elevated Administrator token.
    /// </summary>
    public static bool TryStartDeElevated(ProcessStartInfo psi, out Process? process, out string reason)
    {
        process = null;
        if (psi is null || string.IsNullOrWhiteSpace(psi.FileName))
        {
            reason = "无效的进程启动参数。";
            return false;
        }

        if (!IsCurrentProcessElevated())
        {
            try
            {
                process = Process.Start(psi);
                if (process is null)
                {
                    reason = "普通权限启动子进程返回空句柄。";
                    return false;
                }
                reason = "当前进程未提权，已按标准普通权限启动。";
                return true;
            }
            catch (Exception ex)
            {
                reason = $"普通权限启动子进程失败：{ex.Message}";
                return false;
            }
        }

        EnableProcessPrivilege("SeIncreaseQuotaPrivilege");
        if (TryCreateProcessWithShellToken(psi, out int pid, requireSameUser: false, out string detail))
        {
            try
            {
                process = Process.GetProcessById(pid);
                reason = "已通过桌面 Shell Medium-IL 令牌降权启动子进程。";
                return true;
            }
            catch (Exception ex)
            {
                reason = $"降权子进程已创建(PID={pid})但打开进程对象失败：{ex.Message}";
                return false;
            }
        }

        reason = string.IsNullOrWhiteSpace(detail)
            ? "当前进程处于管理员权限，降权获取桌面 Shell Medium-IL 令牌失败，已拒绝静默继承高权限。"
            : detail;
        return false;
    }

    private static void EnableProcessPrivilege(string privilegeName)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
                return;
            if (!LookupPrivilegeValueW(null, privilegeName, out var luid))
                return;
            var tp = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            _ = AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    public static bool TryLaunchAsDesktopUser(ProcessStartInfo psi, out Process? process)
    {
        process = null;
        if (!IsCurrentProcessElevated())
        {
            process = Process.Start(psi);
            return process is not null;
        }

        if (TryCreateProcessWithShellToken(psi, out var pid))
        {
            try { process = Process.GetProcessById(pid); } catch { }
            return true;
        }

        // Safe fallback
        process = Process.Start(psi);
        return process is not null;
    }

    internal static bool TryRestartInDesktopSession(string[] args)
    {
        const string marker = "--desktop-session";
        if (args.Contains(marker, StringComparer.OrdinalIgnoreCase) || Environment.ProcessPath is not { } exe)
            return false;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("--no-elevate");
        psi.ArgumentList.Add(marker);
        return TryCreateProcessWithShellToken(psi, out _, requireSameUser: true);
    }

    private static bool TryCreateProcessWithShellToken(ProcessStartInfo psi, out int pid, bool requireSameUser = false)
        => TryCreateProcessWithShellToken(psi, out pid, requireSameUser, out _);

    private static bool TryCreateProcessWithShellToken(ProcessStartInfo psi, out int pid, bool requireSameUser, out string failureReason)
    {
        pid = 0;
        failureReason = string.Empty;
        IntPtr shellProc = IntPtr.Zero, shellToken = IntPtr.Zero, primaryToken = IntPtr.Zero, envPtr = IntPtr.Zero;
        try
        {
            var shellHwnd = GetShellWindow();
            if (shellHwnd == IntPtr.Zero) { failureReason = "未找到交互桌面 Shell 窗口(GetShellWindow=0)。"; return false; }
            _ = GetWindowThreadProcessId(shellHwnd, out var shellPid);
            if (shellPid == 0) { failureReason = "无法解析桌面 Shell 进程 PID。"; return false; }

            shellProc = OpenProcess(ProcessQueryLimitedInformation, false, shellPid);
            if (shellProc == IntPtr.Zero) { failureReason = $"打开桌面 Shell 进程失败(Win32={Marshal.GetLastWin32Error()})。"; return false; }

            if (!OpenProcessToken(shellProc, TokenDuplicate | TokenQuery, out shellToken))
            {
                failureReason = $"读取桌面 Shell 令牌失败(Win32={Marshal.GetLastWin32Error()})。";
                return false;
            }

            if (requireSameUser)
            {
                using var desktop = new WindowsIdentity(shellToken);
                using var current = WindowsIdentity.GetCurrent();
                if (desktop.User is not { } desktopSid || current.User is not { } currentSid || !desktopSid.Equals(currentSid))
                {
                    failureReason = "桌面 Shell 用户 SID 与当前进程不一致。";
                    return false;
                }
            }

            if (!DuplicateTokenEx(shellToken, TokenAssignPrimary | TokenDuplicate | TokenQuery | MaximumAllowed, IntPtr.Zero, 2, 1, out primaryToken))
            {
                failureReason = $"复制主令牌失败(Win32={Marshal.GetLastWin32Error()})。";
                return false;
            }

            var cmdLine = BuildWin32CommandLine(psi);
            var sbCmd = new StringBuilder(cmdLine);

            uint flags = CreateUnicodeEnvironment;
            if (psi.CreateNoWindow) flags |= CreateNoWindowFlag;
            else flags |= CreateNewConsole;

            var si = new StartupInfoW
            {
                cb = Marshal.SizeOf<StartupInfoW>(),
                lpDesktop = @"winsta0\default",
                dwFlags = StartfUseShowWindow,
                wShowWindow = psi.CreateNoWindow || psi.WindowStyle == ProcessWindowStyle.Hidden ? (short)0 : (short)1
            };

            if (psi.Environment.Count > 0)
            {
                var envBlock = BuildUnicodeEnvironmentBlock(psi);
                envPtr = Marshal.StringToHGlobalUni(envBlock);
            }

            var workDir = string.IsNullOrWhiteSpace(psi.WorkingDirectory) ? null : psi.WorkingDirectory;
            if (!CreateProcessWithTokenW(primaryToken, 0, null, sbCmd, flags, envPtr, workDir, ref si, out var pi))
            {
                failureReason = $"CreateProcessWithTokenW 失败(Win32={Marshal.GetLastWin32Error()})。";
                return false;
            }

            pid = pi.dwProcessId;
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            return pid > 0;
        }
        catch (Exception ex)
        {
            failureReason = $"降权创建进程异常：{ex.Message}";
            return false;
        }
        finally
        {
            if (envPtr != IntPtr.Zero) Marshal.FreeHGlobal(envPtr);
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            if (shellProc != IntPtr.Zero) CloseHandle(shellProc);
        }
    }

    private static string BuildWin32CommandLine(ProcessStartInfo psi)
    {
        var sb = new StringBuilder();
        var exe = psi.FileName.Trim();
        sb.Append(exe.Contains(' ') && !exe.StartsWith('"') ? $"\"{exe}\"" : exe);

        if (psi.ArgumentList.Count > 0)
        {
            foreach (var arg in psi.ArgumentList)
            {
                sb.Append(' ');
                sb.Append(QuoteWin32Arg(arg));
            }
        }
        else if (!string.IsNullOrWhiteSpace(psi.Arguments))
        {
            sb.Append(' ');
            sb.Append(psi.Arguments);
        }

        return sb.ToString();
    }

    private static string QuoteWin32Arg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        if (!arg.Any(c => char.IsWhiteSpace(c) || c == '"')) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\') { backslashes++; }
            else if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                sb.Append(ch);
            }
        }
        if (backslashes > 0) sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    private static string BuildUnicodeEnvironmentBlock(ProcessStartInfo psi)
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in psi.Environment)
        {
            if (!string.IsNullOrEmpty(kv.Key) && kv.Value is not null)
                sorted[kv.Key] = kv.Value;
        }
        var sb = new StringBuilder();
        foreach (var kv in sorted)
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    internal static (int ExitCode, string Output) RunHiddenCommand(string fileName, string arguments, int timeoutMs = 8000)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            });
            if (proc is null) return (-1, "无法启动系统命令。");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-2, "系统命令执行超时。");
            }
            var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim();
            return (proc.ExitCode, combined);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private sealed class Utf16StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.Unicode;
    }
}

/// <summary>
/// Hidden native window listening for Windows <c>TaskbarCreated</c> broadcast so tray icon
/// automatically re-attaches even when zero-delay elevated startup beats Explorer's taskbar init.
/// </summary>
internal sealed class TaskbarCreatedWatcher : NativeWindow, IDisposable
{
    private readonly uint _taskbarCreatedMsg;
    private readonly Action _onTaskbarCreated;
    private int _disposed;

    public TaskbarCreatedWatcher(Action onTaskbarCreated)
    {
        _onTaskbarCreated = onTaskbarCreated;
        _taskbarCreatedMsg = StartupElevationService.RegisterWindowMessageW("TaskbarCreated");
        CreateHandle(new CreateParams { Caption = "FtcSwitcher.TaskbarWatcher" });
    }

    protected override void WndProc(ref Message m)
    {
        if (Volatile.Read(ref _disposed) == 0 && _taskbarCreatedMsg != 0 && (uint)m.Msg == _taskbarCreatedMsg)
        {
            try { _onTaskbarCreated(); } catch { }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { if (Handle != IntPtr.Zero) DestroyHandle(); } catch { }
    }
}
