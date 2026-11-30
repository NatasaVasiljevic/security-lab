#requires -Version 5.1
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('All', 'Course', 'Identity')]
    [string]$Profile = 'All',
    [switch]$NoBuild,
    [ValidateNotNullOrEmpty()]
    [string]$DotnetPath = 'dotnet',
    [ValidateRange(1, 1800)]
    [int]$TestTimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
$windowsHost = [Environment]::OSVersion.Platform -eq 'Win32NT'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repository 'backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj'
$assembly = Join-Path (Split-Path $project) 'bin/Release/net10.0/Team21.Acc.Tests.dll'
$profiles = [ordered]@{
    Course = @{
        Fixture = 'Team21.Acc.Tests.Courses.CoursePostgreSqlTests'
        Cases = @('MigrationArchiveAndConstraintsWorkOnPostgreSql')
        Variable = 'TEAM21_ACC_TEST_POSTGRES'
        Database = 'team21_course'
    }
    Identity = @{
        Fixture = 'Team21.Acc.Tests.Api.AuthoritativeIdentityPostgreSqlTests'
        Cases = @(
            'AccountStatusChanges_AffectReaderAndNextRequestWithExistingSession(Blocked,Blocked)'
            'AccountStatusChanges_AffectReaderAndNextRequestWithExistingSession(Archived,Inactive)'
        )
        Variable = 'TEAM21_IDENTITY_TEST_POSTGRES'
        Database = 'team21_identity'
    }
}

function Stop-Runner([string]$Message) {
    $failure = [InvalidOperationException]::new($Message)
    $failure.Data['Team21SafeMessage'] = $true
    throw $failure
}

function Write-RunnerFailure($ErrorRecord, [string]$Stage) {
    if ($ErrorRecord.Exception.Data['Team21SafeMessage']) {
        [Console]::Error.WriteLine($ErrorRecord.Exception.Message)
    } else {
        [Console]::Error.WriteLine("$Stage failed. Raw diagnostics are suppressed because they may contain secrets.")
    }
}

function Initialize-ChildContainment {
    if ('Team21.Testing.ContainedProcess' -as [type]) { return }

    # Win32 owns the job membership independently of the direct process handle.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Team21.Testing
{
    public sealed class ContainedProcess : IDisposable
    {
        private const int BasicAccountingInformation = 1;
        private const int BasicProcessIdList = 3;
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private const int HandleList = 0x00020002;
        private const int JobList = 0x0002000D;
        private const uint StartWithStdHandles = 0x00000100;
        private const uint UnicodeEnvironment = 0x00000400;
        private const uint ExtendedStartupInfo = 0x00080000;
        private const uint NoWindow = 0x08000000;
        private const uint HandleInherit = 1;
        private const uint WaitSignalled = 0;
        private const uint WaitTimeout = 258;
        private const uint SynchronizeAndQuery = 0x00101000;
        private const int InvalidProcessId = 87;
        private const int MoreData = 234;

        private readonly SafeFileHandle job;
        private SafeFileHandle process;
        public StreamWriter StandardInput { get; private set; }
        public StreamReader StandardOutput { get; private set; }
        public StreamReader StandardError { get; private set; }

        public ContainedProcess()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid)
            {
                var error = Error("CreateJobObject");
                job.Dispose();
                throw error;
            }
            var information = new JobLimits();
            information.Basic.LimitFlags = KillOnJobClose;
            try
            {
                Check(SetInformationJobObject(job, ExtendedLimitInformation, ref information,
                    Marshal.SizeOf(typeof(JobLimits))), "SetInformationJobObject");
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        public void Start(ProcessStartInfo info)
        {
            if (job.IsClosed || process != null)
                throw new InvalidOperationException("A process job can launch only once.");

            using (var input = new Pipe(true))
            using (var output = new Pipe(false))
            using (var error = new Pipe(false))
            {
                StandardInput = new StreamWriter(input.TakeParentStream(), new UTF8Encoding(false));
                StandardOutput = new StreamReader(output.TakeParentStream(), Encoding.UTF8);
                StandardError = new StreamReader(error.TakeParentStream(), Encoding.UTF8);
                Launch(info, input.Child, output.Child, error.Child);
            }
        }

        private void Launch(ProcessStartInfo info, SafeFileHandle input, SafeFileHandle output, SafeFileHandle error)
        {
            IntPtr attributeBytes = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref attributeBytes);
            if (attributeBytes == IntPtr.Zero)
                throw Error("Size process attributes");

            var environment = new StringBuilder();
            var variables = new SortedDictionary<string, string>(info.Environment, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in variables)
                environment.Append(entry.Key).Append('=').Append(entry.Value).Append('\0');
            if (environment.Length == 0) environment.Append('\0');
            environment.Append('\0');
            var environmentChars = environment.ToString().ToCharArray();
            environment.Clear();

            IntPtr attributes = IntPtr.Zero, handles = IntPtr.Zero, environmentBlock = IntPtr.Zero;
            bool initialized = false;
            try
            {
                attributes = Marshal.AllocHGlobal(attributeBytes);
                Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref attributeBytes),
                    "Initialize process attributes");
                initialized = true;
                handles = Marshal.AllocHGlobal(4 * IntPtr.Size);
                Marshal.WriteIntPtr(handles, 0, input.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size, output.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, error.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 3 * IntPtr.Size, job.DangerousGetHandle());
                Check(UpdateProcThreadAttribute(attributes, 0, (IntPtr)HandleList, handles,
                    (IntPtr)(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero), "Set inherited pipe handles");
                Check(UpdateProcThreadAttribute(attributes, 0, (IntPtr)JobList, IntPtr.Add(handles, 3 * IntPtr.Size),
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero), "Set creation-time job membership");

                environmentBlock = Marshal.AllocHGlobal(environmentChars.Length * sizeof(char));
                Marshal.Copy(environmentChars, 0, environmentBlock, environmentChars.Length);
                var startup = new StartupInfoEx();
                startup.Info.Size = Marshal.SizeOf(typeof(StartupInfoEx));
                startup.Info.Flags = StartWithStdHandles;
                startup.Info.StdInput = input.DangerousGetHandle();
                startup.Info.StdOutput = output.DangerousGetHandle();
                startup.Info.StdError = error.DangerousGetHandle();
                startup.Attributes = attributes;
                var commandLine = new StringBuilder("\"" + info.FileName + "\" " + info.Arguments);
                ProcessInformation created;
                // The kernel assigns the process to this job before it can execute.
                Check(CreateProcess(info.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                    UnicodeEnvironment | ExtendedStartupInfo | NoWindow, environmentBlock,
                    info.WorkingDirectory, ref startup, out created), "Create process in job");
                process = new SafeFileHandle(created.Process, true);
                using (var thread = new SafeFileHandle(created.Thread, true)) { }
            }
            finally
            {
                Array.Clear(environmentChars, 0, environmentChars.Length);
                if (environmentBlock != IntPtr.Zero)
                {
                    Marshal.Copy(environmentChars, 0, environmentBlock, environmentChars.Length);
                    Marshal.FreeHGlobal(environmentBlock);
                }
                if (initialized) DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
                Marshal.FreeHGlobal(handles);
            }
        }

        public async Task WriteInputAsync(string text)
        {
            await StandardInput.WriteAsync(text).ConfigureAwait(false);
            await StandardInput.FlushAsync().ConfigureAwait(false);
        }

        public bool WaitForExit(int milliseconds)
        {
            uint state = WaitForSingleObject(process, (uint)milliseconds);
            if (state == WaitSignalled) return true;
            if (state == WaitTimeout) return false;
            throw Error("Wait for direct child");
        }

        public int ExitCode
        {
            get
            {
                int code;
                Check(GetExitCodeProcess(process, out code), "Get direct child exit code");
                return code;
            }
        }

        public bool StopAndVerify()
        {
            if (job.IsClosed) return false;
            if (ActiveProcesses() == 0) return true;
            var timer = Stopwatch.StartNew();
            var members = new List<SafeFileHandle>();
            try
            {
                foreach (uint id in GetJobProcessIds(timer))
                {
                    var member = OpenProcess(SynchronizeAndQuery, false, id);
                    if (member.IsInvalid)
                    {
                        var error = Error("Open an owned job member");
                        member.Dispose();
                        if (error.NativeErrorCode != InvalidProcessId) throw error;
                        continue; // This member exited before its handle could be acquired.
                    }
                    members.Add(member);
                    bool belongs;
                    Check(IsProcessInJob(member, job, out belongs), "Verify current job membership");
                    if (!belongs)
                    {
                        // A recycled PID may identify a different process. Only retain verified handles.
                        members.RemoveAt(members.Count - 1);
                        member.Dispose();
                    }
                }
                Check(TerminateJobObject(job, 1), "Terminate owned job");
                foreach (var member in members)
                {
                    uint remaining = (uint)Math.Max(0, 5000 - timer.ElapsedMilliseconds);
                    uint state = WaitForSingleObject(member, remaining);
                    if (state == WaitTimeout) return false;
                    if (state != WaitSignalled) throw Error("Wait for an owned job member");
                }
                while (ActiveProcesses() != 0)
                {
                    if (timer.ElapsedMilliseconds >= 5000) return false;
                    Thread.Sleep(25);
                }
                return true;
            }
            finally { foreach (var member in members) member.Dispose(); }
        }

        private uint[] GetJobProcessIds(Stopwatch timer)
        {
            // The job list is used only to obtain exact wait handles. Termination always targets the job.
            for (int capacity = 16; timer.ElapsedMilliseconds < 5000; capacity = checked(capacity * 2))
            {
                int bytes = checked(8 + capacity * IntPtr.Size);
                IntPtr buffer = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (QueryJobProcessIds(job, BasicProcessIdList, buffer, bytes, IntPtr.Zero))
                    {
                        int count = Marshal.ReadInt32(buffer, 4);
                        if (count < 0 || count > capacity) throw new InvalidOperationException("Invalid job process count.");
                        var ids = new uint[count];
                        for (int i = 0; i < count; i++)
                            ids[i] = checked((uint)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt64());
                        return ids;
                    }
                    var error = Error("List owned job members");
                    if (error.NativeErrorCode != MoreData) throw error;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new TimeoutException("Could not list owned job members within the cleanup deadline.");
        }

        private uint ActiveProcesses()
        {
            JobAccounting accounting;
            Check(QueryInformationJobObject(job, BasicAccountingInformation, out accounting,
                Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero), "Query owned job members");
            return accounting.ActiveProcesses;
        }

        public void Dispose()
        {
            job.Dispose();
            if (process != null) process.Dispose();
            using (StandardOutput)
            using (StandardError)
            using (StandardInput) { }
        }

        private static void Check(bool success, string operation)
        {
            if (!success) throw Error(operation);
        }

        private static Win32Exception Error(string operation)
        {
            return new Win32Exception(Marshal.GetLastWin32Error(), operation);
        }

        private sealed class Pipe : IDisposable
        {
            private SafeFileHandle parent;
            private readonly FileAccess access;
            public SafeFileHandle Child { get; private set; }

            public Pipe(bool childReads)
            {
                SafeFileHandle read, write;
                Check(CreatePipe(out read, out write, IntPtr.Zero, 0), "Create redirected pipe");
                parent = childReads ? write : read;
                Child = childReads ? read : write;
                access = childReads ? FileAccess.Write : FileAccess.Read;
                if (!SetHandleInformation(Child, HandleInherit, HandleInherit))
                {
                    var error = Error("Mark child pipe inheritable");
                    Dispose();
                    throw error;
                }
            }

            public FileStream TakeParentStream()
            {
                var stream = new FileStream(parent, access, 4096, false);
                parent = null;
                return stream;
            }

            public void Dispose()
            {
                Child.Dispose();
                if (parent != null) parent.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute;
            public uint Flags;
            public short ShowWindow, ReservedBytes;
            public IntPtr ReservedPtr, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx { public StartupInfo Info; public IntPtr Attributes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobBasicLimits
        {
            public long ProcessTime, JobTime;
            public uint LimitFlags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters { public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobLimits
        {
            public JobBasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobAccounting
        {
            public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
            public uint PageFaultCount, TotalProcesses, ActiveProcesses, TerminatedProcesses;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JobLimits info, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out JobAccounting info, int size, IntPtr length);
        [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
        private static extern bool QueryJobProcessIds(SafeFileHandle job, int infoClass, IntPtr info, int size, IntPtr length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint access, bool inheritHandle, uint processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool belongs);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr attributes, uint flags, IntPtr attribute, IntPtr value,
            IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr attributes);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfoEx startup, out ProcessInformation process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeFileHandle process, out int exitCode);
    }
}
'@
}

function Read-LinuxProcessGroup([string]$StatPath) {
    try {
        $stat = [IO.File]::ReadAllText($StatPath)
    } catch [IO.IOException], [UnauthorizedAccessException] {
        return
    }
    # The command in field 2 can itself contain spaces and parentheses.
    $end = $stat.LastIndexOf(') ')
    if ($end -lt 0) { return }
    $fields = $stat.Substring($end + 2).Split(' ')
    if ($fields.Count -ge 4) {
        return @{ State = $fields[0]; Group = $fields[2]; Session = $fields[3] }
    }
}

function Wait-LinuxProcessMarker($Child, [string]$Path, $Timer, [int]$TimeoutSeconds, [string]$Operation) {
    while ($Timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ([IO.File]::Exists($Path)) {
            $value = [IO.File]::ReadAllText($Path)
            if ($value -cmatch '^\d{1,10}\n\z') { return [int]$value.Trim() }
        }
        if ($Child.WaitForExit(30)) { Stop-Runner "$Operation lost its Linux process supervisor." }
    }
    Stop-Runner "$Operation timed out after $TimeoutSeconds seconds."
}

function Assert-LinuxProcessGroupStopped($Child, [string]$Group, [string]$Operation) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    if (-not $Child.WaitForExit(5000)) { Stop-Runner "The Linux process supervisor for $Operation did not exit during cleanup." }
    if (-not $Group) { return }

    # The in-group watchdog performs termination. /proc is only used for observation.
    # A reused numeric group can cause a verification failure but cannot receive a signal here.
    do {
        $live = $false
        foreach ($directory in [IO.Directory]::EnumerateDirectories('/proc')) {
            if ($timer.Elapsed.TotalSeconds -ge 5) { Stop-Runner "Could not verify the Linux process group for $Operation terminated." }
            if ([IO.Path]::GetFileName($directory) -cnotmatch '^\d+$') { continue }
            $member = Read-LinuxProcessGroup ([IO.Path]::Combine($directory, 'stat'))
            if ($member.Group -ceq $Group -and $member.Session -ceq $Group -and $member.State -cnotin 'Z','X') {
                $live = $true
                break
            }
        }
        if ($live) { [Threading.Thread]::Sleep(25) }
    } while ($live)
}

function Invoke-LinuxChild {
    param($Info, [string]$Executable, [string[]]$Arguments, [string]$Operation, [int]$TimeoutSeconds, [string]$InputText)

    # setsid runs this shell in its own session. The shell gates workload execution on a
    # startup record from PowerShell. Its watchdog stays alive after the workload exits.
    $supervisor = @'
set -f
umask 077
state=$1
shift
exec 3<&0
printf '%s\n' "$$" > "$state/leader" || exit 125
IFS= read -r payload <&3 || exit 125
exec 0</dev/null
(
    IFS= read -r request <&3 || :
    kill -KILL 0
) </dev/null >/dev/null 2>&1 &
watchdog=$!
if [ -n "$payload" ]; then
    printf '%s' "$payload" 3<&- | /usr/bin/base64 -d 3<&- | "$@" 3<&-
else
    "$@" 3<&-
fi
status=$?
exec 1>&- 2>&-
printf '%s\n' "$status" > "$state/exit" || exit 125
wait "$watchdog"
'@
    $state = Join-Path '/tmp' "team21-pg-process-$([Guid]::NewGuid().ToString('N'))"
    $mode = [IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
    $null = [IO.Directory]::CreateDirectory($state, $mode)
    $child = [Diagnostics.Process]::new()
    $started = $false
    $group = $null
    $inputPipe = $null
    $stdoutReader = $null
    $stderrReader = $null
    try {
        $Info.FileName = '/usr/bin/setsid'
        $Info.UseShellExecute = $false
        $Info.RedirectStandardInput = $true
        $Info.RedirectStandardOutput = $true
        $Info.RedirectStandardError = $true
        $Info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
        foreach ($argument in (@('--','/bin/sh','-c',$supervisor.Replace([string][char]13, ''),'team21-process',$state,$Executable) + $Arguments)) {
            $Info.ArgumentList.Add($argument)
        }
        $child.StartInfo = $Info
        try {
            $started = $child.Start()
            if (-not $started) { throw 'The supervisor did not start.' }
        } catch {
            Stop-Runner "$Operation could not start with Linux session containment."
        }
        $inputPipe = $child.StandardInput.BaseStream
        $stdoutReader = $child.StandardOutput
        $stderrReader = $child.StandardError
        $stdout = $stdoutReader.ReadToEndAsync()
        $stderr = $stderrReader.ReadToEndAsync()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $leader = Wait-LinuxProcessMarker $child (Join-Path $state 'leader') $timer $TimeoutSeconds $Operation
        $identity = Read-LinuxProcessGroup "/proc/$leader/stat"
        if ($leader -ne $child.Id -or $child.HasExited -or $identity.Group -cne "$leader" -or $identity.Session -cne "$leader") {
            Stop-Runner "$Operation could not establish an owned Linux session."
        }
        $group = "$leader"
        # Only the workload receives the decoded data on stdin. It cannot read the control pipe.
        $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($InputText))
        $child.StandardInput.AutoFlush = $true
        $write = $child.StandardInput.WriteLineAsync($payload)
        while (-not $write.Wait(50)) {
            if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                Stop-Runner "$Operation timed out after $TimeoutSeconds seconds while writing input."
            }
        }
        $code = Wait-LinuxProcessMarker $child (Join-Path $state 'exit') $timer $TimeoutSeconds $Operation
        if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 3000)) {
            Stop-Runner "$Operation left its output streams open."
        }
        return @{ ExitCode = $code; Output = $stdout.Result.Trim() }
    } finally {
        try {
            if ($started) {
                # EOF instructs the watchdog to signal its own group, with no numeric PID target.
                if ($inputPipe) { $inputPipe.Dispose() }
                else { $child.StandardInput.BaseStream.Dispose() }
                Assert-LinuxProcessGroupStopped $child $group $Operation
            }
        } finally {
            if ($stdoutReader) { $stdoutReader.Dispose() }
            if ($stderrReader) { $stderrReader.Dispose() }
            $child.Dispose()
            foreach ($name in 'leader','exit') { [IO.File]::Delete([IO.Path]::Combine($state, $name)) }
            [IO.Directory]::Delete($state)
        }
    }
}

function Invoke-Child {
    param(
        [string]$Executable,
        [string[]]$Arguments,
        [string]$Operation,
        [int]$TimeoutSeconds = 30,
        [hashtable]$Environment = @{},
        [switch]$IsolatedEnvironment,
        [string]$InputText
    )
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable
    $info.WorkingDirectory = $repository
    if ($IsolatedEnvironment) {
        $info.EnvironmentVariables.Clear()
        foreach ($name in 'PATH', 'SystemRoot', 'WINDIR', 'COMSPEC', 'PATHEXT', 'TEMP', 'TMP',
            'HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'XDG_CACHE_HOME', 'XDG_DATA_HOME') {
            $value = [Environment]::GetEnvironmentVariable($name)
            if ($null -ne $value) { $info.EnvironmentVariables[$name] = $value }
        }
    }
    foreach ($name in $Environment.Keys) {
        if ($null -eq $Environment[$name]) {
            $info.EnvironmentVariables.Remove($name)
        } else {
            $info.EnvironmentVariables[$name] = $Environment[$name]
        }
    }
    if ($PSVersionTable.PSEdition -eq 'Core' -and $IsLinux) {
        return Invoke-LinuxChild $info $Executable $Arguments $Operation $TimeoutSeconds $InputText
    }
    # Quote Windows arguments, doubling backslashes before embedded and closing quotes.
    $info.Arguments = ($Arguments | ForEach-Object {
        '"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
    }) -join ' '
    $child = $null
    try {
        try {
            Initialize-ChildContainment
            $child = [Team21.Testing.ContainedProcess]::new()
            $child.Start($info)
        } catch {
            Stop-Runner "$Operation could not start with Windows Job Object containment."
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        if ($InputText) {
            $write = $child.WriteInputAsync($InputText)
            while (-not $write.Wait(200)) {
                if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                    Stop-Runner "$Operation timed out after $TimeoutSeconds seconds while writing input."
                }
            }
        }
        $child.StandardInput.Close()
        while (-not $child.WaitForExit(200)) {
            if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                Stop-Runner "$Operation timed out after $TimeoutSeconds seconds."
            }
        }
        if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 3000)) {
            Stop-Runner "$Operation left its output streams open."
        }
        return @{ ExitCode = $child.ExitCode; Output = $stdout.Result.Trim() }
    } finally {
        if ($child) {
            try {
                if (-not $child.StopAndVerify()) { throw 'Job membership could not be verified empty.' }
            } catch {
                Stop-Runner "Could not terminate or verify the Windows Job Object for $Operation."
            } finally {
                $child.Dispose()
            }
        }
    }
}

function Invoke-Docker {
    param(
        [string[]]$Arguments,
        [string]$Operation,
        [int]$TimeoutSeconds = 15,
        [hashtable]$Environment = @{},
        [string]$InputText
    )
    if ($dockerEndpoint) {
        $Arguments = @('--host', $dockerEndpoint) + $Arguments
        foreach ($name in 'DOCKER_HOST', 'DOCKER_CONTEXT', 'DOCKER_TLS', 'DOCKER_TLS_VERIFY', 'DOCKER_CERT_PATH') {
            $Environment[$name] = $null
        }
    }
    Invoke-Child -Executable $docker -Arguments $Arguments -Operation $Operation `
        -TimeoutSeconds $TimeoutSeconds -Environment $Environment -InputText $InputText
}

function Assert-Exit($Result, [string]$Operation) {
    if ($Result.ExitCode -ne 0) { Stop-Runner "$Operation exited with code $($Result.ExitCode)." }
}

function Resolve-LocalDocker {
    if ($env:DOCKER_CONTEXT -or -not $env:DOCKER_HOST) {
        $context = $env:DOCKER_CONTEXT
        if (-not $context) {
            $selection = Invoke-Docker -Arguments @('context', 'show') -Operation 'Docker context selection'
            Assert-Exit $selection 'Docker context selection'
            $context = $selection.Output
        }
        if ($context -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_.-]*$') {
            Stop-Runner 'The effective Docker context is indeterminate.'
        }
        $inspect = Invoke-Docker -Arguments @('context', 'inspect', '--format',
            '{{.Endpoints.docker.Host}}', $context) -Operation 'Docker context inspection'
        Assert-Exit $inspect 'Docker context inspection'
        $endpoint = $inspect.Output
    } else {
        $endpoint = $env:DOCKER_HOST
    }
    $allowed = if ($windowsHost) {
        'npipe:////./pipe/dockerDesktopLinuxEngine', 'npipe:////./pipe/docker_engine'
    } else {
        'unix:///var/run/docker.sock', 'unix:///run/docker.sock'
    }
    if ($endpoint -cnotin $allowed) { Stop-Runner 'The effective Docker endpoint must be a supported local socket.' }
    return $endpoint
}

function Get-OwnedContainer([string]$Reference) {
    # Query only fields that cannot expose container credentials.
    $format = '[' + (@('{{json .Id}}', '{{json .Name}}', '{{json .Config.Labels}}', '{{json .HostConfig.Tmpfs}}',
        '{{json .HostConfig.Privileged}}', '{{json .Mounts}}', '{{json .NetworkSettings.Ports}}') -join ',') + ']'
    $inspect = Invoke-Docker -Arguments @('inspect', '--type', 'container', '--format', $format, $Reference) `
        -Operation 'Disposable container inspection'
    if ($inspect.ExitCode -ne 0) { return $null }
    $details = ConvertFrom-Json -InputObject ('{"fields":' + $inspect.Output + '}')
    $id, $name, $labels, $tmpfs, $privileged, $mounts, $ports = $details.fields
    if ($id -cnotmatch '^[a-f0-9]{64}$' -or ($Reference -cne $containerName -and $id -cne $Reference) -or
        $name -cne "/$containerName" -or $labels.'org.securitylab.team21.pg-run' -cne $runId) {
        Stop-Runner "Container ownership verification failed for $Reference."
    }
    return @{ Id = $id; Tmpfs = $tmpfs; Privileged = $privileged; Mounts = $mounts; Ports = $ports }
}

function Get-OwnedPort {
    $owned = Get-OwnedContainer $containerId
    if (-not $owned) { Stop-Runner "Could not inspect the disposable container $containerId." }
    if ($owned.Privileged -ne $false -or -not $owned.Tmpfs.PSObject.Properties['/var/lib/postgresql/data'] -or
        @($owned.Mounts | Where-Object { $_ -and $_.Type -ne 'tmpfs' }).Count -ne 0) {
        Stop-Runner "Unexpected storage or privileges on container $containerId."
    }
    $bindings = @($owned.Ports.'5432/tcp')
    if (@($owned.Ports.PSObject.Properties).Count -ne 1 -or $bindings.Count -ne 1 -or
        $bindings[0].HostIp -cne '127.0.0.1' -or $bindings[0].HostPort -notmatch '^[0-9]{1,5}$' -or
        [int]$bindings[0].HostPort -lt 1 -or [int]$bindings[0].HostPort -gt 65535) {
        Stop-Runner "Expected one IPv4 loopback PostgreSQL binding on container $containerId."
    }
    return [int]$bindings[0].HostPort
}

function Remove-OwnedContainer {
    $reference = if ($containerId) { $containerId } else { $containerName }
    try {
        $owned = Get-OwnedContainer $reference
        if ($owned) {
            $remove = Invoke-Docker -Arguments @('rm', '--force', '--volumes', $owned.Id) -Operation 'Disposable container removal'
            if ($remove.ExitCode -eq 0) {
                Write-Output "Removed disposable container $($owned.Id)."
                return
            }
            $reference = $owned.Id
        }
        # A stopped --rm container may already be gone. An unavailable daemon cannot prove this.
        $filter = if ($containerId) { "id=$containerId" } else { "name=^/$containerName$" }
        $remaining = Invoke-Docker -Arguments @('ps', '--all', '--no-trunc', '--filter', $filter,
            '--format', '{{.ID}}') -Operation 'Disposable container cleanup check'
        if ($remaining.ExitCode -eq 0 -and -not $remaining.Output) {
            Write-Output "No disposable container remains for $reference."
            return
        }
        if ($remaining.ExitCode -eq 0 -and $remaining.Output -cmatch '^[a-f0-9]{64}$') {
            $reference = $remaining.Output
        }
    } catch {
        Stop-Runner "Cleanup could not verify or remove container $reference (ownership label $runId)."
    }
    Stop-Runner "Cleanup could not verify or remove container $reference (ownership label $runId)."
}

function New-TestDatabase($Definition, [string]$Password) {
    # Names are fixed internal identifiers. Passwords are generated hexadecimal values.
    $name = $Definition.Database
    $role = "$($name)_owner"
    $sql = @"
CREATE ROLE $role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD '$Password';
CREATE DATABASE $name OWNER $role;
REVOKE CONNECT ON DATABASE $name FROM PUBLIC;
"@
    $psql = @('exec', '-i', $containerId, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-U', 'team21_bootstrap', '-d', 'postgres')
    $provision = Invoke-Docker -Arguments $psql -InputText $sql -Operation "$name provisioning"
    Assert-Exit $provision "$name provisioning"

    $check = @"
SELECT current_database() = '$name' AND current_user = '$role' AND
       rolcanlogin AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolinherit OR rolreplication OR rolbypassrls) AND
       d.datdba = r.oid AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid)
FROM pg_roles r JOIN pg_database d ON d.datname = current_database()
WHERE r.rolname = current_user;
"@
    $verify = Invoke-Docker -Arguments @('exec', '-i', '--env', 'PGPASSWORD', $containerId, 'psql', '-XAt',
        '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1', '-U', $role, '-d', $name) -InputText $check `
        -Environment @{ PGPASSWORD = $Password } -Operation "$name role and ownership verification"
    Assert-Exit $verify "$name role and ownership verification"
    if ($verify.Output -cne 't') { Stop-Runner "Unexpected role privileges or database ownership for $name." }
    Write-Output "Verified $name and $role (owner, NOSUPERUSER, NOCREATEDB, NOCREATEROLE)."
}

function Assert-NoHostSettings {
    # Default or Testing JSON could silently configure another module's database during host startup.
    $roots = @($repository, (Split-Path $project), (Split-Path $assembly),
        (Join-Path $repository 'backend'), (Join-Path $repository 'backend/Platform.Api'))
    foreach ($root in $roots) {
        foreach ($file in 'appsettings.json', 'appsettings.Testing.json') {
            if (Test-Path -LiteralPath (Join-Path $root $file)) {
                Stop-Runner "Unexpected $file in a host startup directory. Verify its isolation before running PostgreSQL tests."
            }
        }
    }
}

function Assert-PostgresInventory {
    $list = Invoke-Child -Executable $dotnet -Arguments ($testArguments + @('--list-tests', '--filter', 'TestCategory=PostgreSql')) `
        -Operation 'PostgreSQL test discovery' -TimeoutSeconds 60 -IsolatedEnvironment -Environment $testEnvironment
    Assert-Exit $list 'PostgreSQL test discovery'
    $sections = $list.Output -split '(?m)^The following Tests are available:\s*$', 2
    $expected = @($profiles.Values | ForEach-Object { $_.Cases })
    if ($sections.Count -ne 2 -or
        (Compare-Object -ReferenceObject $expected `
            -DifferenceObject @($sections[-1].Trim() -split '\r?\n' | ForEach-Object { $_.Trim() }) -CaseSensitive)) {
        Stop-Runner 'The PostgreSQL test inventory differs from the approved Course and Identity cases.'
    }
    Write-Output "Discovered the $($expected.Count) mandatory PostgreSQL cases."
}

function Read-PassingResults([string]$Path, $Definition) {
    try {
        $settings = [Xml.XmlReaderSettings]::new()
        $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
        $settings.MaxCharactersInDocument = 8000000
        $reader = [Xml.XmlReader]::Create($Path, $settings)
        try {
            $report = [Xml.XmlDocument]::new()
            $report.Load($reader)
        } finally {
            $reader.Dispose()
        }
    } catch {
        Stop-Runner "Missing or invalid TRX for $($Definition.Fixture)."
    }
    $ns = [Xml.XmlNamespaceManager]::new($report.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $summary = $report.SelectSingleNode('/t:TestRun/t:ResultSummary', $ns)
    $counters = $report.SelectSingleNode('/t:TestRun/t:ResultSummary/t:Counters', $ns)
    $results = $report.SelectNodes('/t:TestRun/t:Results/*', $ns)
    $definitions = $report.SelectNodes('/t:TestRun/t:TestDefinitions/*', $ns)
    $count = $Definition.Cases.Count
    if ($summary.outcome -cne 'Completed' -or $counters.total -ne "$count" -or
        $counters.executed -ne "$count" -or $counters.passed -ne "$count" -or
        $counters.failed -ne '0' -or $counters.notExecuted -ne '0' -or
        $results.Count -ne $count -or $definitions.Count -ne $count) {
        Stop-Runner "TRX does not show exactly $count passing cases for $($Definition.Fixture)."
    }
    $seen = @()
    foreach ($result in $results) {
        $name = $result.GetAttribute('testName')
        $testId = $result.GetAttribute('testId')
        $executionId = $result.GetAttribute('executionId')
        $test = @($definitions | Where-Object { $_.GetAttribute('id') -ceq $testId })
        $guidPattern = '^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$'
        if ($result.LocalName -cne 'UnitTestResult' -or $result.outcome -cne 'Passed' -or
            $name -cnotin $Definition.Cases -or $name -cin $seen -or $test.Count -ne 1 -or
            $test[0].LocalName -cne 'UnitTest' -or $test[0].name -cne $name -or
            $test[0].TestMethod.className -cne $Definition.Fixture -or $test[0].TestMethod.name -cne $name -or
            $test[0].Execution.id -cne $executionId -or $testId -cnotmatch $guidPattern -or
            $executionId -cnotmatch $guidPattern) {
            Stop-Runner "TRX case identity or outcome is unexpected for $($Definition.Fixture)."
        }
        $seen += $name
        @{ Name = $name; TestId = $testId; ExecutionId = $executionId }
    }
}

function Save-PassingResults([string]$Path, $Definition, $Entries) {
    # Project only known-safe fields. Raw output and stack traces stay outside TestResults.
    $summary = [Xml.XmlDocument]::new()
    $summary.LoadXml('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results/>' +
        '<TestDefinitions/><ResultSummary outcome="Completed"><Counters failed="0" notExecuted="0"/></ResultSummary></TestRun>')
    $root = $summary.DocumentElement
    $root.SetAttribute('id', [Guid]::NewGuid().ToString())
    foreach ($entry in $Entries) {
        $result = $summary.CreateElement('UnitTestResult', $root.NamespaceURI)
        $result.SetAttribute('testName', $entry.Name)
        $result.SetAttribute('testId', $entry.TestId)
        $result.SetAttribute('executionId', $entry.ExecutionId)
        $result.SetAttribute('outcome', 'Passed')
        $null = $root['Results'].AppendChild($result)
        $test = $summary.CreateElement('UnitTest', $root.NamespaceURI)
        $test.SetAttribute('id', $entry.TestId)
        $test.SetAttribute('name', $entry.Name)
        $method = $summary.CreateElement('TestMethod', $root.NamespaceURI)
        $method.SetAttribute('className', $Definition.Fixture)
        $method.SetAttribute('name', $entry.Name)
        $null = $test.AppendChild($method)
        $execution = $summary.CreateElement('Execution', $root.NamespaceURI)
        $execution.SetAttribute('id', $entry.ExecutionId)
        $null = $test.AppendChild($execution)
        $null = $root['TestDefinitions'].AppendChild($test)
    }
    foreach ($counter in 'total', 'executed', 'passed') {
        $root['ResultSummary']['Counters'].SetAttribute($counter, [string]$Entries.Count)
    }
    $summary.Save($Path)
}

$runId = [Guid]::NewGuid().ToString('N')
$containerName = "securitylab-team21-pg-$runId"
$results = Join-Path $repository "TestResults/team21-postgres-$runId"
$dockerEndpoint = $null
$containerId = $null
$creationAttempted = $false
$rawResults = $null
$exitCode = 1
$stage = 'Configuration'

try {
    if (-not ($windowsHost -or ($PSVersionTable.PSEdition -eq 'Core' -and $IsLinux))) {
        Stop-Runner 'This runner requires Windows or Linux process containment.'
    }
    if ($PSVersionTable.PSEdition -eq 'Core' -and $PSVersionTable.PSVersion -lt [version]'7.4') {
        Stop-Runner 'Use Windows PowerShell 5.1 or PowerShell 7.4+.'
    }
    if (-not $windowsHost) {
        foreach ($path in '/usr/bin/setsid','/bin/sh','/usr/bin/base64','/proc/self/stat') {
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
                Stop-Runner "Linux process containment requires $path."
            }
        }
        # Prove the startup handshake, group cleanup and readable /proc before invoking Docker or .NET.
        $probe = Invoke-Child -Executable '/bin/sh' -Arguments @('-c','exit 0') -Operation 'Linux containment preflight' -TimeoutSeconds 10
        Assert-Exit $probe 'Linux containment preflight'
    }
    $dotnet = (Get-Command -Name $DotnetPath -CommandType Application -TotalCount 1).Source
    $docker = (Get-Command -Name docker -CommandType Application -TotalCount 1).Source
    $dockerEndpoint = Resolve-LocalDocker
    $engine = Invoke-Docker -Arguments @('version', '--format', '{{.Server.Os}}') -Operation 'Local Docker engine check'
    Assert-Exit $engine 'Local Docker engine check'
    if ($engine.Output -cne 'linux') { Stop-Runner 'The Docker engine must run Linux containers.' }

    $testEnvironment = @{
        DOTNET_ENVIRONMENT = 'Testing'
        ASPNETCORE_ENVIRONMENT = 'Testing'
        DOTNET_CLI_UI_LANGUAGE = 'en-US'
        VSLANG = '1033'
        DOTNET_NOLOGO = 'true'
        DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    }
    $sdk = Invoke-Child -Executable $dotnet -Arguments @('--version') -Operation '.NET SDK check' `
        -IsolatedEnvironment -Environment $testEnvironment
    Assert-Exit $sdk '.NET SDK check'
    if ($sdk.Output -cnotmatch '^10\.0\.\d+$') { Stop-Runner 'A stable .NET 10 SDK is required.' }
    Write-Output "Verified local Linux Docker engine and .NET SDK $($sdk.Output)."

    if (-not $NoBuild) {
        $stage = 'Release build'
        $build = Invoke-Child -Executable $dotnet -Arguments @('build', $project, '--configuration', 'Release',
            '--nologo', '--disable-build-servers') -Operation $stage -TimeoutSeconds 600 -Environment $testEnvironment
        Assert-Exit $build $stage
        Write-Output 'Release build exited with code 0.'
    }
    if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        Stop-Runner 'Release test artifacts are missing. Build successfully before using -NoBuild.'
    }
    $stage = 'PostgreSQL discovery and host configuration'
    Assert-NoHostSettings
    $testArguments = @('test', $project, '--configuration', 'Release', '--no-build', '--no-restore', '--nologo')
    Assert-PostgresInventory

    $stage = 'Results directory creation'
    $temp = if ($windowsHost) { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Temp' } else { '/tmp' }
    $privatePath = Join-Path $temp "securitylab-team21-pg-$runId"
    if ($windowsHost) {
        $null = New-Item -ItemType Directory -Path $privatePath
        $rawResults = $privatePath
        $acl = Get-Acl -LiteralPath $privatePath
        $acl.SetAccessRuleProtection($true, $false)
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $rule = [Security.AccessControl.FileSystemAccessRule]::new($user, 'FullControl',
            'ContainerInherit, ObjectInherit', 'None', 'Allow')
        $acl.SetAccessRule($rule)
        Set-Acl -LiteralPath $privatePath -AclObject $acl
    } else {
        $mode = [IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
        $null = [IO.Directory]::CreateDirectory($privatePath, $mode)
        $rawResults = $privatePath
    }
    $null = New-Item -ItemType Directory -Path $results

    $stage = 'Disposable container creation'
    Write-Output "Run $runId uses $containerName with org.securitylab.team21.pg-run=$runId."
    $creationAttempted = $true
    $create = Invoke-Docker -Arguments @('create', '--pull=missing', '--rm', '--name', $containerName,
        '--label', "org.securitylab.team21.pg-run=$runId", '--publish', '127.0.0.1::5432',
        '--tmpfs', '/var/lib/postgresql/data', '--env', 'POSTGRES_USER=team21_bootstrap',
        '--env', 'POSTGRES_DB=postgres', '--env', 'POSTGRES_PASSWORD',
        '--env', 'POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256 --auth-local=trust',
        '--env', 'POSTGRES_HOST_AUTH_METHOD=scram-sha-256', 'postgres:17-alpine') `
        -Environment @{ POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N') } -Operation $stage -TimeoutSeconds 180
    Assert-Exit $create $stage
    if ($create.Output -cnotmatch '^[a-f0-9]{64}$') { Stop-Runner 'Docker did not return a full container ID.' }
    $containerId = $create.Output
    Write-Output "Created disposable container $containerId."
    if (-not (Get-OwnedContainer $containerId)) { Stop-Runner "Could not verify created container $containerId." }

    $stage = 'Disposable container startup'
    $start = Invoke-Docker -Arguments @('start', $containerId) -Operation $stage -TimeoutSeconds 30
    Assert-Exit $start $stage
    $port = Get-OwnedPort
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $readiness = Invoke-Docker -Arguments @('exec', $containerId, 'pg_isready', '-h', '127.0.0.1',
            '-t', '2', '-U', 'team21_bootstrap', '-d', 'postgres') -Operation 'PostgreSQL readiness' -TimeoutSeconds 5
        if ($readiness.ExitCode -eq 0) { break }
        if ($deadline.Elapsed.TotalSeconds -ge 60) { Stop-Runner 'Disposable PostgreSQL did not become ready within 60 seconds.' }
        Start-Sleep -Milliseconds 500
    } while ($true)
    $version = Invoke-Docker -Arguments @('exec', $containerId, 'psql', '-XAt', '-U', 'team21_bootstrap',
        '-d', 'postgres', '-c', 'SHOW server_version_num') -Operation 'PostgreSQL version check'
    Assert-Exit $version 'PostgreSQL version check'
    if ($version.Output -cnotmatch '^17\d{4}$') { Stop-Runner 'The disposable server must be PostgreSQL 17.' }
    Write-Output "Verified PostgreSQL $($version.Output) at 127.0.0.1:$port."

    $selected = if ($Profile -eq 'All') { $profiles.Keys } else { $Profile }
    $passwords = @{}
    foreach ($key in $selected) {
        $stage = "$key database provisioning"
        $passwords[$key] = [Guid]::NewGuid().ToString('N')
        New-TestDatabase $profiles[$key] $passwords[$key]
    }
    foreach ($key in $selected) {
        $stage = "$key PostgreSQL test process"
        $definition = $profiles[$key]
        if ((Get-OwnedPort) -ne $port) { Stop-Runner "Docker port ownership changed before $key tests." }
        $name = $definition.Database
        $connection = [Data.Common.DbConnectionStringBuilder]::new()
        $connection['Host'] = '127.0.0.1'
        $connection['Port'] = $port
        $connection['Database'] = $name
        $connection['Username'] = "$($name)_owner"
        $connection['Password'] = $passwords[$key]
        $environment = $testEnvironment.Clone()
        $environment[$definition.Variable] = $connection.ConnectionString
        $fixture = ($definition.Fixture -split '\.')[-1]
        $rawTrx = Join-Path $rawResults "$key.trx"
        $test = Invoke-Child -Executable $dotnet -Arguments ($testArguments + @('--filter',
            "TestCategory=PostgreSql&FullyQualifiedName~$fixture", '--results-directory', $rawResults,
            '--logger', "trx;LogFileName=$key.trx")) -Operation $stage -TimeoutSeconds $TestTimeoutSeconds `
            -IsolatedEnvironment -Environment $environment
        Assert-Exit $test $stage
        $entries = @(Read-PassingResults $rawTrx $definition)
        Save-PassingResults (Join-Path $results "$key.trx") $definition $entries
        foreach ($entry in $entries) { Write-Output "$key passed $($entry.Name)." }
        Write-Output "$key test process exited with code 0. Sanitized TRX: $results/$key.trx"
    }
    $exitCode = 0
} catch {
    Write-RunnerFailure $_ $stage
} finally {
    if ($creationAttempted) {
        try {
            Remove-OwnedContainer
        } catch {
            Write-RunnerFailure $_ 'Disposable Docker cleanup'
            $exitCode = 1
        }
    }
    if ($rawResults) {
        try {
            $directory = Get-Item -LiteralPath $rawResults
            if ($directory.FullName -cne $rawResults -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                Stop-Runner 'Private scratch directory identity changed.'
            }
            [IO.Directory]::Delete($rawResults, $true)
        } catch {
            [Console]::Error.WriteLine("Could not remove private scratch directory $rawResults.")
            $exitCode = 1
        }
    }
}
exit $exitCode
