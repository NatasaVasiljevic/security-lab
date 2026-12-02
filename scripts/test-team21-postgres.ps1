#requires -Version 5.1
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('All', 'Course', 'Identity', 'Acc06', 'LeastPrivilegeAudit', 'DevelopmentMembership', 'GroupAudit', 'EnrollmentLock')]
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
$profiles = [ordered]@{
    Course = @{
        Fixture = 'Team21.Acc.Tests.Courses.CoursePostgreSqlTests'
        Cases = @(
            'MigrationArchiveAndConstraintsWorkOnPostgreSql'
            'ConcurrentCreationWithSameNormalizedCodeReturnsConflict'
            'AuthoritativeAuthorizationUsesCurrentIdentityAndMembership'
            'AuthorizationReportsUnavailableWhenPostgreSqlSourcesAreUnavailable'
            'AuthoritativeMembershipAdapterReadsCurrentAcc02Membership'
            'AuthoritativeMembershipAdapterDeniesWhenAcc02DatabaseIsUnavailable'
            'CourseChangesAndAuditCommitExactlyOnce'
            'CourseChangesRollBackWhenAuditDoesNotConfirmWrite'
            'CourseCommitFailureBeforeCommitReturnsUnavailable'
            'CourseCommitFailureAfterCommitReturnsUnavailableWithoutRetrying'
            'CourseArchiveDenialWritesExactlyOneAuditEvent'
            'CourseArchiveDenialPreservesNotFoundWhenAuditWriteFails'
        )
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
    LeastPrivilegeAudit = @{
        Category = 'LeastPrivilegeAuditPostgreSql'
        Fixtures = [ordered]@{
            'Team21.Acc.Tests.Courses.CoursePostgreSqlTests' = @(
                'CourseAuditEnforcesLeastPrivilege(True)'
                'CourseAuditEnforcesLeastPrivilege(False)'
            )
            'Team21.Acc.Tests.Api.GroupLeastPrivilegeAuditPostgreSqlTests' = @(
                'GroupMutationsEnforceLeastPrivilege(True)'
                'GroupMutationsEnforceLeastPrivilege(False)'
            )
        }
        Variable = 'TEAM21_ACC_TEST_POSTGRES'
        Database = 'team21_m109_audit'
        RestrictedAudit = $true
    }
    DevelopmentMembership = @{
        Project = 'Platform.Tests'
        Fixture = 'Platform.Tests.Team21.Team21CourseMembershipReaderTests'
        Cases = @('DevelopmentHost_ReadsPostgreSqlMembershipAndObservesRevocation')
        Variable = 'TEAM21_DEV_MEMBERSHIP_TEST_POSTGRES'
        Database = 'team21_dev_membership_runner'
    }
    GroupAudit = @{
        Project = 'Platform.Tests'
        Fixture = 'Platform.Tests.Team21.TransactionalGroupAuditTests'
        Cases = @('RealWriter_PersistsGroupAndAuditOnlyWhenCallerCommits')
        Variable = 'TEAM21_GROUP_AUDIT_TEST_POSTGRES'
        Database = 'team21_group_audit_runner'
    }
    EnrollmentLock = @{
        Project = 'Platform.Membership.Tests'
        Category = 'Integration'
        Fixture = 'Platform.Membership.Tests.Persistence.CourseEnrollmentLockPostgresTests'
        Cases = @(
            'Archive_holds_the_row_until_commit_or_waiter_cancellation(False)'
            'Archive_holds_the_row_until_commit_or_waiter_cancellation(True)'
            'Bootstrap_rejects_direct_course_update'
            'Bootstrap_rejects_transitively_inherited_course_update'
            'Bootstrap_rejects_direct_set_role_course_update'
            'Bootstrap_rejects_update_inherited_after_transitive_set_role'
            'Bootstrap_rejects_direct_admin_option'
            'Bootstrap_rejects_inherited_admin_option'
            'Bootstrap_rejects_direct_inheritance_of_membership_execute'
            'Bootstrap_rejects_transitive_set_role_to_membership'
            'Bootstrap_rejects_membership_admin_only_grant'
            'Bootstrap_rejects_extra_owner_column_select'
            'Bootstrap_rejects_extra_owner_column_update'
            'Bootstrap_rejects_owner_column_grant_option'
            'Bootstrap_rejects_runtime_execute_grant_option'
            'Courses_schema_owner_can_roll_back_and_reapply_after_function_ownership_transfer'
            'Enrollment_holds_the_row_until_membership_and_audit_finish(False)'
            'Enrollment_holds_the_row_until_membership_and_audit_finish(True)'
            'Missing_or_deleted_course_cannot_create_membership(False)'
            'Missing_or_deleted_course_cannot_create_membership(True)'
            'Only_membership_runtime_can_execute_function_without_course_update_access'
        )
        SelfManaged = $true
    }
    Acc06 = @{
        Variable = 'TEAM21_ACC_TEST_POSTGRES'
        Database = 'team21_acc06'
        CreateDatabase = $true
        Fixtures = [ordered]@{
            'Team21.Acc.Tests.Api.AttachmentVisibilityHttpTests(True)' = @(
                'AllowedGroupMember_OpensRestrictedAttachment'
                'ArchivedCourse_DeniesStudentButKeepsTeacherAccess'
                'BlockedAccount_CannotOpenOrListAttachments'
                'CourseList_ShowsOnlyVisibleAttachments'
                'CourseWideAttachment_IsVisibleToEveryCourseStudent("synthetic-m2-04-student-a")'
                'CourseWideAttachment_IsVisibleToEveryCourseStudent("synthetic-m2-04-student-b")'
                'CourseWideAttachment_IsVisibleToEveryCourseStudent("synthetic-m2-04-student-c")'
                'CrossCourseAttachment_IsNotReachable'
                'MembershipSourceFailure_FailsClosed'
                'RemovingGroupMembership_RevokesAttachmentOnNextRequest'
                'StudentOfOtherGroup_CannotOpenRestrictedAttachment'
                'StudentWithoutGroup_CannotOpenRestrictedAttachment'
                'UnknownAttachmentOrOtherMaterialType_IsNotFound'
            )
            'Team21.Acc.Tests.Api.GroupHttpSecurityTests(True)' = @(
                'ArchivedCourseAndGroup_RejectChanges'
                'AuditNotConfirmed_Returns503AndCommitsNothing(Create)'
                'AuditNotConfirmed_Returns503AndCommitsNothing(Add)'
                'AuditNotConfirmed_Returns503AndCommitsNothing(Remove)'
                'CommitOutcomeUnknown_Returns503UnconfirmedWithoutRetry(False)'
                'CommitOutcomeUnknown_Returns503UnconfirmedWithoutRetry(True)'
                'DuplicateMembership_ReturnsConflict'
                'GroupBStudent_CannotListOrOpenGroupARestrictedMaterial'
                'GroupServiceDependencyFailure_Returns503WithoutChange'
                'Mutation_WithoutValidCsrfToken_ChangesNothing("forged")'
                'Mutation_WithoutValidCsrfToken_ChangesNothing("missing")'
                'Mutation_WithoutValidCsrfToken_ChangesNothing("other-session")'
                'NonTeacher_CannotCreateGroupOrChangeMembers("synthetic-l4-assistant")'
                'NonTeacher_CannotCreateGroupOrChangeMembers("synthetic-l4-reviewing-assistant")'
                'NonTeacher_CannotCreateGroupOrChangeMembers("synthetic-m2-08-other-teacher")'
                'NonTeacher_CannotCreateGroupOrChangeMembers("synthetic-m2-08-outsider")'
                'NonTeacher_CannotCreateGroupOrChangeMembers("synthetic-m2-08-student-a")'
                'RemovingMembership_RevokesAccessOnNextRequest'
                'ReviewingAssistant_KeepsReviewVisibilityButCannotManageGroups'
                'Teacher_CannotChangeGroupOfAnotherCourse'
                'Teacher_CannotRemoveMemberOfAnotherGroupThroughWrongGroupPath'
                'Teacher_ManagesGroupAndMembers_WithSessionAndCsrf'
            )
            'Team21.Acc.Tests.Groups.AssignmentGroupIntegrationTests(True)' = @(
                'Cancellation_PropagatesThroughAsnServicesAndCreatesNoAttempt'
                'CourseWideAssignment_OpenToEnrolledStudentOnly'
                'DirectAccessById_FollowsGroupMembership'
                'GroupAStudent_SeesAndStartsGroupAAssignment'
                'GroupBStudent_CannotSeeOrStartGroupAAssignment'
                'MembershipInAnotherCoursesGroup_DoesNotGrantAssignment'
                'MembershipLookupFailure_DeniesGroupAssignment'
                'NonGuidGroupId_FailsClosed'
                'RemovingMembership_RevokesVisibilityAndStartImmediately'
            )
            'Team21.Acc.Tests.Groups.AttachmentContentBoundaryTests(True)' = @(
                'AllowedGroupMember_ReceivesContent'
                'AssignmentReference_DoesNotUnlockAttachmentContent'
                'BlockedAccount_ReceivesNoContent'
                'MembershipSourceFailure_ReadsNoContent'
                'RevokedGroupAccess_StopsContentOnNextRequest'
                'StudentOfOtherGroup_ReceivesNoContent'
            )
            'Team21.Acc.Tests.Groups.GroupPostgreSqlTests' = @(
                'AddMember_ConcurrentDuplicate_OneSucceedsOtherReturnsConflict'
                'AssignmentAdapter_RealReader_DeniesRemovedMemberAndArchivedOrDeletedGroups'
                'Migration_EmptyDatabase_CreatesGroupsSchemaKeysAndFilteredUniqueIndexes'
                'ReAddAfterRemoval_KeepsDeletedRowAndIndexAllowsOnlyOneActiveRow'
                'RemoveMember_LoserWaitsOnWinnersRowLock_ReturnsNotFoundAndKeepsWinnersHistory'
                'RemoveMember_SoftDeletedRowIsHistoryOnlyAndRestrictedMaterialIsDenied'
            )
            'Team21.Acc.Tests.Groups.GroupServiceDependencyFailurePostgreSqlTests' = @(
                'WriteWithoutServerAnswer_BeforeCommit_IsNotCommitted(Create)'
                'WriteWithoutServerAnswer_BeforeCommit_IsNotCommitted(Add)'
                'WriteWithoutServerAnswer_BeforeCommit_IsNotCommitted(Remove)'
                'WriteRejectedByServer_IsUnavailable(Create)'
                'WriteRejectedByServer_IsUnavailable(Add)'
                'WriteRejectedByServer_IsUnavailable(Remove)'
                'MemberListQueryFailure_IsUnavailableNotEmpty'
            )
        }
    }
}

foreach ($definition in $profiles.Values) {
    if (-not $definition.Project) { $definition.Project = 'Team21.Acc.Tests' }
    if (-not $definition.Category) { $definition.Category = 'PostgreSql' }
    if (-not $definition.Fixtures) {
        $definition.Fixtures = @{ $definition.Fixture = $definition.Cases }
    }
}

function New-RunnerFailure([string]$Message) {
    return @{ ExitCode = 1; Failure = $Message }
}

function Write-RunnerFailure([string]$Stage) {
    [Console]::Error.WriteLine("$Stage failed. Raw diagnostics are suppressed because they may contain secrets.")
}

function Initialize-ChildContainment {
    if ('Team21.Testing.ContainedProcess' -as [type]) { return }

    # Win32 owns the job membership independently of the direct process handle.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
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
        private bool launchAttempted;
        public bool IsReady { get { return !job.IsInvalid && !job.IsClosed; } }
        public bool Started { get; private set; }
        public StreamWriter StandardInput { get; private set; }
        public StreamReader StandardOutput { get; private set; }
        public StreamReader StandardError { get; private set; }

        public ContainedProcess()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) return;
            var information = new JobLimits();
            information.Basic.LimitFlags = KillOnJobClose;
            bool configured = false;
            try
            {
                configured = SetInformationJobObject(job, ExtendedLimitInformation, ref information,
                    Marshal.SizeOf(typeof(JobLimits)));
            }
            finally { if (!configured) job.Dispose(); }
        }

        public void Start(ProcessStartInfo info)
        {
            Started = false;
            if (!IsReady || launchAttempted) return;
            launchAttempted = true;

            using (var input = new Pipe(true))
            using (var output = new Pipe(false))
            using (var error = new Pipe(false))
            {
                if (!input.IsReady || !output.IsReady || !error.IsReady) return;
                StandardInput = new StreamWriter(input.TakeParentStream(), new UTF8Encoding(false));
                StandardOutput = new StreamReader(output.TakeParentStream(), Encoding.UTF8);
                StandardError = new StreamReader(error.TakeParentStream(), Encoding.UTF8);
                Started = Launch(info, input.Child, output.Child, error.Child);
            }
        }

        private bool Launch(ProcessStartInfo info, SafeFileHandle input, SafeFileHandle output, SafeFileHandle error)
        {
            IntPtr attributeBytes = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref attributeBytes);
            if (attributeBytes == IntPtr.Zero) return false;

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
                if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref attributeBytes)) return false;
                initialized = true;
                handles = Marshal.AllocHGlobal(4 * IntPtr.Size);
                Marshal.WriteIntPtr(handles, 0, input.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size, output.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, error.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 3 * IntPtr.Size, job.DangerousGetHandle());
                if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)HandleList, handles,
                    (IntPtr)(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) return false;
                if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)JobList, IntPtr.Add(handles, 3 * IntPtr.Size),
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) return false;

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
                if (!CreateProcess(info.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                    UnicodeEnvironment | ExtendedStartupInfo | NoWindow, environmentBlock,
                    info.WorkingDirectory, ref startup, out created)) return false;
                process = new SafeFileHandle(created.Process, true);
                using (var thread = new SafeFileHandle(created.Thread, true)) { }
                return true;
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

        public enum WaitOutcome { Exited, Pending, Failed }

        public WaitOutcome WaitForExit(int milliseconds)
        {
            uint state = WaitForSingleObject(process, (uint)milliseconds);
            if (state == WaitSignalled) return WaitOutcome.Exited;
            if (state == WaitTimeout) return WaitOutcome.Pending;
            return WaitOutcome.Failed;
        }

        public bool TryGetExitCode(out int code)
        {
            return GetExitCodeProcess(process, out code);
        }

        public bool StopAndVerify()
        {
            uint active;
            if (!IsReady || !TryGetActiveProcesses(out active)) return false;
            if (active == 0) return true;
            var timer = Stopwatch.StartNew();
            var members = new List<SafeFileHandle>();
            try
            {
                var ids = GetJobProcessIds(timer);
                if (ids == null) return false;
                foreach (uint id in ids)
                {
                    var member = OpenProcess(SynchronizeAndQuery, false, id);
                    if (member.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        member.Dispose();
                        if (error != InvalidProcessId) return false;
                        continue; // This member exited before its handle could be acquired.
                    }
                    members.Add(member);
                    bool belongs;
                    if (!IsProcessInJob(member, job, out belongs)) return false;
                    if (!belongs)
                    {
                        // A recycled PID may identify a different process. Only retain verified handles.
                        members.RemoveAt(members.Count - 1);
                        member.Dispose();
                    }
                }
                if (!TerminateJobObject(job, 1)) return false;
                foreach (var member in members)
                {
                    uint remaining = (uint)Math.Max(0, 5000 - timer.ElapsedMilliseconds);
                    uint state = WaitForSingleObject(member, remaining);
                    if (state != WaitSignalled) return false;
                }
                while (TryGetActiveProcesses(out active))
                {
                    if (active == 0) return true;
                    if (timer.ElapsedMilliseconds >= 5000) return false;
                    Thread.Sleep(25);
                }
                return false;
            }
            finally { foreach (var member in members) member.Dispose(); }
        }

        private uint[] GetJobProcessIds(Stopwatch timer)
        {
            // The job list is used only to obtain exact wait handles. Termination always targets the job.
            for (int capacity = 16; capacity <= (int.MaxValue - 8) / IntPtr.Size &&
                timer.ElapsedMilliseconds < 5000; capacity *= 2)
            {
                int bytes = 8 + capacity * IntPtr.Size;
                IntPtr buffer = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (QueryJobProcessIds(job, BasicProcessIdList, buffer, bytes, IntPtr.Zero))
                    {
                        int count = Marshal.ReadInt32(buffer, 4);
                        if (count < 0 || count > capacity) return null;
                        var ids = new uint[count];
                        for (int i = 0; i < count; i++)
                        {
                            long id = Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt64();
                            if (id <= 0 || id > uint.MaxValue) return null;
                            ids[i] = (uint)id;
                        }
                        return ids;
                    }
                    if (Marshal.GetLastWin32Error() != MoreData) return null;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return null;
        }

        private bool TryGetActiveProcesses(out uint active)
        {
            JobAccounting accounting;
            bool success = QueryInformationJobObject(job, BasicAccountingInformation, out accounting,
                Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero);
            active = accounting.ActiveProcesses;
            return success;
        }

        public void Dispose()
        {
            job.Dispose();
            if (process != null) process.Dispose();
            using (StandardOutput)
            using (StandardError)
            using (StandardInput) { }
        }

        private sealed class Pipe : IDisposable
        {
            private SafeFileHandle parent;
            private readonly FileAccess access;
            public SafeFileHandle Child { get; private set; }
            public bool IsReady { get { return parent != null && Child != null; } }

            public Pipe(bool childReads)
            {
                IntPtr read, write;
                // Win32 leaves both outputs indeterminate on failure.
                if (!CreatePipe(out read, out write, IntPtr.Zero, 0)) return;
                parent = new SafeFileHandle(childReads ? write : read, true);
                Child = new SafeFileHandle(childReads ? read : write, true);
                access = childReads ? FileAccess.Write : FileAccess.Read;
                if (!SetHandleInformation(Child, HandleInherit, HandleInherit))
                    Dispose();
            }

            public FileStream TakeParentStream()
            {
                var stream = new FileStream(parent, access, 4096, false);
                parent = null;
                return stream;
            }

            public void Dispose()
            {
                if (Child != null) Child.Dispose();
                if (parent != null) parent.Dispose();
                Child = null;
                parent = null;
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
        private static extern bool CreatePipe(out IntPtr read, out IntPtr write, IntPtr attributes, int size);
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
            $number = 0
            if ($value -cmatch '^\d{1,10}\n\z' -and [int]::TryParse($value.Trim(), [ref]$number)) {
                return @{ Value = $number }
            }
        }
        if ($Child.WaitForExit(30)) { return New-RunnerFailure "$Operation lost its Linux process supervisor." }
    }
    return New-RunnerFailure "$Operation timed out after $TimeoutSeconds seconds."
}

function Get-LinuxCleanupFailure($Child, [string]$Group, [string]$Operation) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    if (-not $Child.WaitForExit(5000)) { return "The Linux process supervisor for $Operation did not exit during cleanup." }
    if (-not $Group) { return }

    # The in-group watchdog performs termination. /proc is only used for observation.
    # A reused numeric group can cause a verification failure but cannot receive a signal here.
    do {
        $live = $false
        foreach ($directory in [IO.Directory]::EnumerateDirectories('/proc')) {
            if ($timer.Elapsed.TotalSeconds -ge 5) { return "Could not verify the Linux process group for $Operation terminated." }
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
    $cleanupFailure = $null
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
        # Capture one result while retaining ownership of the resources in this scope.
        $result = . {
            try {
                $started = $child.Start()
            } catch {
                return New-RunnerFailure "$Operation could not start with Linux session containment."
            }
            if (-not $started) { return New-RunnerFailure "$Operation could not start with Linux session containment." }
            $inputPipe = $child.StandardInput.BaseStream
            $stdoutReader = $child.StandardOutput
            $stderrReader = $child.StandardError
            $stdout = $stdoutReader.ReadToEndAsync()
            $stderr = $stderrReader.ReadToEndAsync()
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $marker = Wait-LinuxProcessMarker $child (Join-Path $state 'leader') $timer $TimeoutSeconds $Operation
            if ($marker.Failure) { return $marker }
            $leader = $marker.Value
            $identity = Read-LinuxProcessGroup "/proc/$leader/stat"
            if ($leader -ne $child.Id -or $child.HasExited -or $identity.Group -cne "$leader" -or $identity.Session -cne "$leader") {
                return New-RunnerFailure "$Operation could not establish an owned Linux session."
            }
            $group = "$leader"
            # Only the workload receives the decoded data on stdin. It cannot read the control pipe.
            $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($InputText))
            $child.StandardInput.AutoFlush = $true
            $write = $child.StandardInput.WriteLineAsync($payload)
            while (-not $write.Wait(50)) {
                if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                    return New-RunnerFailure "$Operation timed out after $TimeoutSeconds seconds while writing input."
                }
            }
            $marker = Wait-LinuxProcessMarker $child (Join-Path $state 'exit') $timer $TimeoutSeconds $Operation
            if ($marker.Failure) { return $marker }
            if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 3000)) {
                return New-RunnerFailure "$Operation left its output streams open."
            }
            return @{ ExitCode = $marker.Value; Output = $stdout.Result.Trim() }
        }
    } finally {
        try {
            if ($started) {
                # EOF instructs the watchdog to signal its own group, with no numeric PID target.
                if ($inputPipe) { $inputPipe.Dispose() }
                else { $child.StandardInput.BaseStream.Dispose() }
                $cleanupFailure = Get-LinuxCleanupFailure $child $group $Operation
            }
        } finally {
            if ($stdoutReader) { $stdoutReader.Dispose() }
            if ($stderrReader) { $stderrReader.Dispose() }
            $child.Dispose()
            foreach ($name in 'leader','exit') { [IO.File]::Delete([IO.Path]::Combine($state, $name)) }
            [IO.Directory]::Delete($state)
        }
    }
    if ($cleanupFailure) { return New-RunnerFailure $cleanupFailure }
    return $result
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
    $cleanupFailed = $false
    try {
        $result = . {
            try {
                Initialize-ChildContainment
                $child = [Team21.Testing.ContainedProcess]::new()
                $child.Start($info)
            } catch {
                return New-RunnerFailure "$Operation could not start with Windows Job Object containment."
            }
            if (-not $child.Started) { return New-RunnerFailure "$Operation could not start with Windows Job Object containment." }
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $stdout = $child.StandardOutput.ReadToEndAsync()
            $stderr = $child.StandardError.ReadToEndAsync()
            if ($InputText) {
                $write = $child.WriteInputAsync($InputText)
                while (-not $write.Wait(200)) {
                    if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                        return New-RunnerFailure "$Operation timed out after $TimeoutSeconds seconds while writing input."
                    }
                }
            }
            $child.StandardInput.Close()
            do {
                $wait = $child.WaitForExit(200)
                if ($wait -eq 'Failed') { return New-RunnerFailure "Could not wait for the Windows process for $Operation." }
                if ($wait -eq 'Pending' -and $timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                    return New-RunnerFailure "$Operation timed out after $TimeoutSeconds seconds."
                }
            } while ($wait -eq 'Pending')
            if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 3000)) {
                return New-RunnerFailure "$Operation left its output streams open."
            }
            $code = 0
            if (-not $child.TryGetExitCode([ref]$code)) {
                return New-RunnerFailure "Could not read the Windows process exit code for $Operation."
            }
            return @{ ExitCode = $code; Output = $stdout.Result.Trim() }
        }
    } finally {
        if ($child) {
            try {
                $cleanupFailed = $child.IsReady -and -not $child.StopAndVerify()
            } catch {
                $cleanupFailed = $true
            } finally {
                $child.Dispose()
            }
        }
    }
    if ($cleanupFailed) { return New-RunnerFailure "Could not terminate or verify the Windows Job Object for $Operation." }
    return $result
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

function Get-ChildFailure($Result, [string]$Operation) {
    if ($Result.Failure) { return $Result.Failure }
    if ($Result.ExitCode -ne 0) { return "$Operation exited with code $($Result.ExitCode)." }
}

function Resolve-LocalDocker {
    if ($env:DOCKER_CONTEXT -or -not $env:DOCKER_HOST) {
        $context = $env:DOCKER_CONTEXT
        if (-not $context) {
            $selection = Invoke-Docker -Arguments @('context', 'show') -Operation 'Docker context selection'
            $failure = Get-ChildFailure $selection 'Docker context selection'
            if ($failure) { return New-RunnerFailure $failure }
            $context = $selection.Output
        }
        if ($context -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_.-]*$') {
            return New-RunnerFailure 'The effective Docker context is indeterminate.'
        }
        $inspect = Invoke-Docker -Arguments @('context', 'inspect', '--format',
            '{{.Endpoints.docker.Host}}', $context) -Operation 'Docker context inspection'
        $failure = Get-ChildFailure $inspect 'Docker context inspection'
        if ($failure) { return New-RunnerFailure $failure }
        $endpoint = $inspect.Output
    } else {
        $endpoint = $env:DOCKER_HOST
    }
    $allowed = if ($windowsHost) {
        'npipe:////./pipe/dockerDesktopLinuxEngine', 'npipe:////./pipe/docker_engine'
    } else {
        'unix:///var/run/docker.sock', 'unix:///run/docker.sock'
    }
    if ($endpoint -cnotin $allowed) { return New-RunnerFailure 'The effective Docker endpoint must be a supported local socket.' }
    return @{ Endpoint = $endpoint }
}

function Get-OwnedContainer([string]$Reference) {
    # Query only fields that cannot expose container credentials.
    $format = '[' + (@('{{json .Id}}', '{{json .Name}}', '{{json .Config.Labels}}', '{{json .HostConfig.Tmpfs}}',
        '{{json .HostConfig.Privileged}}', '{{json .Mounts}}', '{{json .NetworkSettings.Ports}}') -join ',') + ']'
    $inspect = Invoke-Docker -Arguments @('inspect', '--type', 'container', '--format', $format, $Reference) `
        -Operation 'Disposable container inspection'
    if ($inspect.Failure) { return $inspect }
    if ($inspect.ExitCode -ne 0) { return $null }
    $details = ConvertFrom-Json -InputObject ('{"fields":' + $inspect.Output + '}')
    $id, $name, $labels, $tmpfs, $privileged, $mounts, $ports = $details.fields
    if ($id -cnotmatch '^[a-f0-9]{64}$' -or ($Reference -cne $containerName -and $id -cne $Reference) -or
        $name -cne "/$containerName" -or $labels.'org.securitylab.team21.pg-run' -cne $runId) {
        return New-RunnerFailure "Container ownership verification failed for $Reference."
    }
    return @{ Id = $id; Tmpfs = $tmpfs; Privileged = $privileged; Mounts = $mounts; Ports = $ports }
}

function Get-OwnedPort {
    $owned = Get-OwnedContainer $containerId
    if ($owned.Failure) { return $owned }
    if (-not $owned) { return New-RunnerFailure "Could not inspect the disposable container $containerId." }
    if ($owned.Privileged -ne $false -or -not $owned.Tmpfs.PSObject.Properties['/var/lib/postgresql/data'] -or
        @($owned.Mounts | Where-Object { $_ -and $_.Type -ne 'tmpfs' }).Count -ne 0) {
        return New-RunnerFailure "Unexpected storage or privileges on container $containerId."
    }
    $bindings = @($owned.Ports.'5432/tcp')
    if (@($owned.Ports.PSObject.Properties).Count -ne 1 -or $bindings.Count -ne 1 -or
        $bindings[0].HostIp -cne '127.0.0.1' -or $bindings[0].HostPort -notmatch '^[0-9]{1,5}$' -or
        [int]$bindings[0].HostPort -lt 1 -or [int]$bindings[0].HostPort -gt 65535) {
        return New-RunnerFailure "Expected one IPv4 loopback PostgreSQL binding on container $containerId."
    }
    return @{ Port = [int]$bindings[0].HostPort }
}

function Remove-OwnedContainer {
    $reference = if ($containerId) { $containerId } else { $containerName }
    try {
        $owned = Get-OwnedContainer $reference
        if ($owned.Failure) { return $owned }
        if ($owned) {
            $remove = Invoke-Docker -Arguments @('rm', '--force', '--volumes', $owned.Id) -Operation 'Disposable container removal'
            if ($remove.Failure) { return $remove }
            if ($remove.ExitCode -eq 0) {
                return @{ Message = "Removed disposable container $($owned.Id)." }
            }
            $reference = $owned.Id
        }
        # A stopped --rm container may already be gone. An unavailable daemon cannot prove this.
        $filter = if ($containerId) { "id=$containerId" } else { "name=^/$containerName$" }
        $remaining = Invoke-Docker -Arguments @('ps', '--all', '--no-trunc', '--filter', $filter,
            '--format', '{{.ID}}') -Operation 'Disposable container cleanup check'
        if ($remaining.Failure) { return $remaining }
        if ($remaining.ExitCode -eq 0 -and -not $remaining.Output) {
            return @{ Message = "No disposable container remains for $reference." }
        }
        if ($remaining.ExitCode -eq 0 -and $remaining.Output -cmatch '^[a-f0-9]{64}$') {
            $reference = $remaining.Output
        }
    } catch {
        return New-RunnerFailure "Cleanup could not verify or remove container $reference (ownership label $runId)."
    }
    return New-RunnerFailure "Cleanup could not verify or remove container $reference (ownership label $runId)."
}

function New-TestDatabase($Definition, [hashtable]$Passwords) {
    # Names are fixed internal identifiers. Passwords are generated hexadecimal values.
    $name = $Definition.Database
    $role = "$($name)_owner"
    $password = $Passwords[$role]
    $create = if ($Definition.CreateDatabase) { 'CREATEDB' } else { 'NOCREATEDB' }
    $canCreate = if ($Definition.CreateDatabase) { 'true' } else { 'false' }
    $sql = @"
CREATE ROLE $role LOGIN NOSUPERUSER $create NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD '$password';
CREATE DATABASE $name OWNER $role;
REVOKE ALL ON DATABASE $name FROM PUBLIC;
"@
    if ($Definition.RestrictedAudit) {
        foreach ($auditRole in $auditVariables.Keys) {
            $sql += "`nCREATE ROLE $auditRole LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD '$($Passwords[$auditRole])';"
            $sql += "`nGRANT CONNECT ON DATABASE $name TO $auditRole;"
        }
    }
    $psql = @('exec', '-i', $containerId, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-U', 'team21_bootstrap', '-d', 'postgres')
    $provision = Invoke-Docker -Arguments $psql -InputText $sql -Operation "$name provisioning"
    $failure = Get-ChildFailure $provision "$name provisioning"
    if ($failure) { return New-RunnerFailure $failure }

    $check = @"
SELECT current_database() = '$name' AND current_user = '$role' AND
       rolcanlogin AND rolcreatedb = $canCreate AND NOT (rolsuper OR rolcreaterole OR rolinherit OR rolreplication OR rolbypassrls) AND
       d.datdba = r.oid AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid)
FROM pg_roles r JOIN pg_database d ON d.datname = current_database()
WHERE r.rolname = current_user;
"@
    $verify = Invoke-Docker -Arguments @('exec', '-i', '--env', 'PGPASSWORD', $containerId, 'psql', '-XAt',
        '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1', '-U', $role, '-d', $name) -InputText $check `
        -Environment @{ PGPASSWORD = $password } -Operation "$name role and ownership verification"
    $failure = Get-ChildFailure $verify "$name role and ownership verification"
    if ($failure) { return New-RunnerFailure $failure }
    if ($verify.Output -cne 't') { return New-RunnerFailure "Unexpected role privileges or database ownership for $name." }
    return @{ Message = "Verified $name and $role (owner, NOSUPERUSER, $create, NOCREATEROLE)." }
}

function Get-TestProject([string]$Name) {
    Join-Path $repository "backend/$Name/$Name.csproj"
}

function Get-TestArguments([string]$Project) {
    @('test', (Get-TestProject $Project), '--configuration', 'Release', '--no-build', '--no-restore', '--nologo')
}

function Get-ProfileFilter($Definition, [string[]]$Fixtures) {
    $selectors = @($Fixtures | ForEach-Object { 'FullyQualifiedName~' + $_.Split('(')[0] })
    "TestCategory=$($Definition.Category)&($($selectors -join '|'))"
}

function Get-HostSettingsFailure([string[]]$Projects) {
    # Default or Testing JSON could silently configure another module's database during host startup.
    $roots = @($repository, (Join-Path $repository 'backend'), (Join-Path $repository 'backend/Platform.Api'))
    foreach ($name in $Projects) {
        $projectRoot = Split-Path (Get-TestProject $name)
        $roots += @($projectRoot, (Join-Path $projectRoot 'bin/Release/net10.0'))
    }
    foreach ($root in $roots) {
        foreach ($file in 'appsettings.json', 'appsettings.Testing.json') {
            if (Test-Path -LiteralPath (Join-Path $root $file)) {
                return "Unexpected $file in a host startup directory. Verify its isolation before running PostgreSQL tests."
            }
        }
    }
}

function Get-TestDiscovery([string]$Project) {
    # Older NUnit adapters ignore VSTest's discovery filter. Explore the full NUnit tree instead.
    # The adapter writes its dump next to the assembly, so discover from a private copy.
    $stage = "$Project test discovery"
    $output = Join-Path (Split-Path (Get-TestProject $Project)) 'bin/Release/net10.0'
    $privateOutput = Join-Path $rawResults $Project
    $null = New-Item -ItemType Directory -Path $privateOutput
    Get-ChildItem -LiteralPath $output -Force | Where-Object Name -ne 'Dump' |
        Copy-Item -Destination $privateOutput -Recurse
    $assembly = Join-Path $privateOutput "$Project.dll"
    $list = Invoke-Child -Executable $dotnet -Arguments @('vstest', $assembly, '/ListTests', '--',
        'NUnit.DumpXmlTestDiscovery=true', "NUnit.WorkDirectory=$privateOutput") `
        -Operation $stage -TimeoutSeconds 60 -IsolatedEnvironment -Environment $testEnvironment
    $failure = Get-ChildFailure $list $stage
    if ($failure) { return New-RunnerFailure $failure }
    try {
        $dump = Join-Path $privateOutput "Dump/D_$Project.dll.dump"
        $settings = [Xml.XmlReaderSettings]::new()
        $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
        $settings.MaxCharactersInDocument = 16000000
        $reader = [Xml.XmlReader]::Create($dump, $settings)
        try {
            $report = [Xml.XmlDocument]::new()
            $report.Load($reader)
        } finally {
            $reader.Dispose()
        }
        $tree = $report.SelectSingleNode('/NUnitXml/test-run/test-suite[@type="Assembly"]')
        if (-not $tree -or $tree.GetAttribute('fullname') -ne $assembly -or -not $tree.SelectSingleNode('.//test-case')) {
            return New-RunnerFailure "No readable discovery inventory for $Project."
        }
        return @{ Tree = $tree }
    } catch {
        return New-RunnerFailure "No readable discovery inventory for $Project."
    }
}

function Test-PostgresInventory($Tree, [string]$Category, $Fixtures, [string]$Scope, [switch]$WholeCategory) {
    $expected = @(foreach ($fixture in $Fixtures.Keys) {
        foreach ($case in $Fixtures[$fixture]) { "${fixture}.$case" }
    })
    $classNames = @($Fixtures.Keys | ForEach-Object { $_.Split('(')[0] })
    $actual = @(foreach ($case in $Tree.SelectNodes(".//test-case[ancestor-or-self::*[properties/property[@name='Category' and @value='$Category']]]")) {
        if ($WholeCategory -or $case.GetAttribute('classname') -cin $classNames) {
            $case.GetAttribute('fullname')
        }
    })
    $differences = @(Compare-Object -ReferenceObject $Expected -DifferenceObject $actual -CaseSensitive)
    if ($differences.Count -ne 0) {
        $missing = @($differences | Where-Object SideIndicator -eq '<=' | ForEach-Object InputObject)
        $extra = @($differences | Where-Object SideIndicator -eq '=>').Count
        return New-RunnerFailure "$Scope inventory mismatch. Expected $($Expected.Count), discovered $($actual.Count). Missing: $($missing -join ', '). Unexpected or duplicate: $extra."
    }
    return @{ Count = $actual.Count }
}

function Read-ProfileResults([string]$Path, $ProfileDefinition, [string]$Name) {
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
        return New-RunnerFailure "Missing or invalid TRX for $Name."
    }
    $ns = [Xml.XmlNamespaceManager]::new($report.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $summary = $report.SelectSingleNode('/t:TestRun/t:ResultSummary', $ns)
    $counters = $report.SelectSingleNode('/t:TestRun/t:ResultSummary/t:Counters', $ns)
    $results = $report.SelectNodes('/t:TestRun/t:Results/*', $ns)
    $definitions = $report.SelectNodes('/t:TestRun/t:TestDefinitions/*', $ns)
    $count = @($ProfileDefinition.Fixtures.Values | ForEach-Object { $_ }).Count
    if ($summary.outcome -cnotin @('Completed', 'Failed') -or
        $counters.total -ne "$count" -or $results.Count -ne $count -or $definitions.Count -ne $count) {
        return New-RunnerFailure "TRX does not contain the $count expected cases for $Name (found $($results.Count))."
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $outcomes = @{ Passed = 0; Failed = 0; NotExecuted = 0 }
    $entries = @()
    foreach ($result in $results) {
        $name = $result.GetAttribute('testName')
        $testId = $result.GetAttribute('testId')
        $executionId = $result.GetAttribute('executionId')
        $test = @($definitions | Where-Object { $_.GetAttribute('id') -ceq $testId })
        $fixture = $test[0].TestMethod.className
        $outcome = $result.outcome
        $guidPattern = '^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$'
        if ($result.LocalName -cne 'UnitTestResult' -or $outcome -cnotin $outcomes.Keys -or
            $fixture -cnotin $ProfileDefinition.Fixtures.Keys -or $name -cnotin $ProfileDefinition.Fixtures[$fixture] -or
            $test.Count -ne 1 -or -not $seen.Add("${fixture}::$name") -or
            $test[0].LocalName -cne 'UnitTest' -or $test[0].name -cne $name -or
            $test[0].TestMethod.name -cne $name -or
            $test[0].Execution.id -cne $executionId -or $testId -cnotmatch $guidPattern -or
            $executionId -cnotmatch $guidPattern) {
            return New-RunnerFailure "TRX contains an unexpected or duplicate test identity or outcome for $Name."
        }
        $outcomes[$outcome]++
        $entries += @{ Name = $name; Fixture = $fixture; Outcome = $outcome; TestId = $testId; ExecutionId = $executionId }
    }
    if ($counters.executed -ne ($outcomes.Passed + $outcomes.Failed) -or
        $counters.passed -ne $outcomes.Passed -or $counters.failed -ne $outcomes.Failed -or
        $counters.notExecuted -ne $outcomes.NotExecuted) {
        return New-RunnerFailure "TRX counters do not match case outcomes for $Name."
    }
    return @{ Entries = $entries; Outcomes = $outcomes; Summary = $summary.outcome }
}

function Save-ProfileResults([string]$Path, $Report) {
    # Project only known-safe fields. Raw output and stack traces stay outside TestResults.
    $summary = [Xml.XmlDocument]::new()
    $summary.LoadXml('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results/>' +
        '<TestDefinitions/><ResultSummary outcome="Completed"><Counters failed="0" notExecuted="0"/></ResultSummary></TestRun>')
    $root = $summary.DocumentElement
    $root.SetAttribute('id', [Guid]::NewGuid().ToString())
    $root['ResultSummary'].SetAttribute('outcome', $Report.Summary)
    foreach ($entry in $Report.Entries) {
        $result = $summary.CreateElement('UnitTestResult', $root.NamespaceURI)
        $result.SetAttribute('testName', $entry.Name)
        $result.SetAttribute('testId', $entry.TestId)
        $result.SetAttribute('executionId', $entry.ExecutionId)
        $result.SetAttribute('outcome', $entry.Outcome)
        $null = $root['Results'].AppendChild($result)
        $test = $summary.CreateElement('UnitTest', $root.NamespaceURI)
        $test.SetAttribute('id', $entry.TestId)
        $test.SetAttribute('name', $entry.Name)
        $method = $summary.CreateElement('TestMethod', $root.NamespaceURI)
        $method.SetAttribute('className', $entry.Fixture)
        $method.SetAttribute('name', $entry.Name)
        $null = $test.AppendChild($method)
        $execution = $summary.CreateElement('Execution', $root.NamespaceURI)
        $execution.SetAttribute('id', $entry.ExecutionId)
        $null = $test.AppendChild($execution)
        $null = $root['TestDefinitions'].AppendChild($test)
    }
    $counts = @{
        total = $Report.Entries.Count; executed = $Report.Outcomes.Passed + $Report.Outcomes.Failed
        passed = $Report.Outcomes.Passed; failed = $Report.Outcomes.Failed; notExecuted = $Report.Outcomes.NotExecuted
    }
    foreach ($counter in $counts.Keys) {
        $root['ResultSummary']['Counters'].SetAttribute($counter, [string]$counts[$counter])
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
$selected = if ($Profile -eq 'All') { @($profiles.Keys) } else { @($Profile) }
$projects = @($selected | ForEach-Object { $profiles[$_].Project } | Select-Object -Unique)
$auditVariables = @{
    team21_audit_runtime = 'TEAM21_ACC_TEST_AUDIT_RUNTIME'
    team21_audit_no_insert = 'TEAM21_ACC_TEST_AUDIT_NO_INSERT'
    team21_audit_reader = 'TEAM21_ACC_TEST_AUDIT_READER'
}

try {
    if (-not ($windowsHost -or ($PSVersionTable.PSEdition -eq 'Core' -and $IsLinux))) {
        [Console]::Error.WriteLine('This runner requires Windows or Linux process containment.')
        exit 1
    }
    if ($PSVersionTable.PSEdition -eq 'Core' -and $PSVersionTable.PSVersion -lt [version]'7.4') {
        [Console]::Error.WriteLine('Use Windows PowerShell 5.1 or PowerShell 7.4+.')
        exit 1
    }
    if (-not $windowsHost) {
        foreach ($path in '/usr/bin/setsid','/bin/sh','/usr/bin/base64','/proc/self/stat') {
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
                [Console]::Error.WriteLine("Linux process containment requires $path.")
                exit 1
            }
        }
        # Prove the startup handshake, group cleanup and readable /proc before invoking Docker or .NET.
        $probe = Invoke-Child -Executable '/bin/sh' -Arguments @('-c','exit 0') -Operation 'Linux containment preflight' -TimeoutSeconds 10
        $failure = Get-ChildFailure $probe 'Linux containment preflight'
        if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
    }
    $dotnet = (Get-Command -Name $DotnetPath -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue).Source
    $docker = (Get-Command -Name docker -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue).Source
    if (-not $dotnet -or -not $docker) {
        [Console]::Error.WriteLine('The .NET and Docker executables must be available.')
        exit 1
    }
    $endpoint = Resolve-LocalDocker
    if ($endpoint.Failure) { [Console]::Error.WriteLine($endpoint.Failure); exit 1 }
    $dockerEndpoint = $endpoint.Endpoint
    $engine = Invoke-Docker -Arguments @('version', '--format', '{{.Server.Os}}') -Operation 'Local Docker engine check'
    $failure = Get-ChildFailure $engine 'Local Docker engine check'
    if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
    if ($engine.Output -cne 'linux') { [Console]::Error.WriteLine('The Docker engine must run Linux containers.'); exit 1 }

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
    $failure = Get-ChildFailure $sdk '.NET SDK check'
    if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
    if ($sdk.Output -cnotmatch '^10\.0\.\d+$') { [Console]::Error.WriteLine('A stable .NET 10 SDK is required.'); exit 1 }
    Write-Output "Verified local Linux Docker engine and .NET SDK $($sdk.Output)."

    foreach ($projectName in $projects) {
        $project = Get-TestProject $projectName
        if (-not $NoBuild) {
            $stage = "$projectName Release build"
            $build = Invoke-Child -Executable $dotnet -Arguments @('build', $project, '--configuration', 'Release',
                '--nologo', '--disable-build-servers') -Operation $stage -TimeoutSeconds 600 -Environment $testEnvironment
            $failure = Get-ChildFailure $build $stage
            if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
        }
        if (-not (Test-Path -LiteralPath (Join-Path (Split-Path $project) "bin/Release/net10.0/$projectName.dll") -PathType Leaf)) {
            [Console]::Error.WriteLine("Release artifacts are missing for $projectName. Build successfully before using -NoBuild.")
            exit 1
        }
    }
    $stage = 'PostgreSQL discovery and host configuration'
    $failure = Get-HostSettingsFailure $projects
    if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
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
    $trees = @{}
    foreach ($projectName in $projects) {
        $discovery = Get-TestDiscovery $projectName
        if ($discovery.Failure) { [Console]::Error.WriteLine($discovery.Failure); exit 1 }
        $trees[$projectName] = $discovery.Tree
    }
    foreach ($key in $selected) {
        $definition = $profiles[$key]
        $inventory = Test-PostgresInventory $trees[$definition.Project] $definition.Category $definition.Fixtures $key
        if ($inventory.Failure) { [Console]::Error.WriteLine($inventory.Failure); exit 1 }
        Write-Output "$key discovered $($inventory.Count) expected cases."
    }
    if ($Profile -eq 'All') {
        # Integration is a shared category. Other fixtures in it are outside the runner's scope.
        foreach ($projectName in $projects) {
            foreach ($category in 'PostgreSql', 'LeastPrivilegeAuditPostgreSql') {
                $approved = @{}
                foreach ($definition in $profiles.Values) {
                    if ($definition.Project -cne $projectName -or $definition.Category -cne $category) { continue }
                    foreach ($fixture in $definition.Fixtures.Keys) { $approved[$fixture] = $definition.Fixtures[$fixture] }
                }
                $inventory = Test-PostgresInventory $trees[$projectName] $category $approved "$projectName/$category" -WholeCategory
                if ($inventory.Failure) { [Console]::Error.WriteLine($inventory.Failure); exit 1 }
            }
        }
    }
    $null = New-Item -ItemType Directory -Path $results

    $databaseProfiles = @($selected | Where-Object { -not $profiles[$_].SelfManaged })
    if ($databaseProfiles.Count -gt 0) {
        $stage = 'Disposable container creation'
        Write-Output "Run $runId uses $containerName with org.securitylab.team21.pg-run=$runId."
        $creationAttempted = $true
        $create = Invoke-Docker -Arguments @('create', '--pull=never', '--rm', '--name', $containerName,
            '--label', "org.securitylab.team21.pg-run=$runId", '--publish', '127.0.0.1::5432',
            '--tmpfs', '/var/lib/postgresql/data', '--env', 'POSTGRES_USER=team21_bootstrap',
            '--env', 'POSTGRES_DB=postgres', '--env', 'POSTGRES_PASSWORD',
            '--env', 'POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256 --auth-local=trust',
            '--env', 'POSTGRES_HOST_AUTH_METHOD=scram-sha-256', 'postgres:17-alpine') `
            -Environment @{ POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N') } -Operation $stage -TimeoutSeconds 180
        $failure = Get-ChildFailure $create $stage
        if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
        if ($create.Output -cnotmatch '^[a-f0-9]{64}$') {
            [Console]::Error.WriteLine('Docker did not return a full container ID.')
            exit 1
        }
        $containerId = $create.Output
        Write-Output "Created disposable container $containerId."
        $owned = Get-OwnedContainer $containerId
        if ($owned.Failure) { [Console]::Error.WriteLine($owned.Failure); exit 1 }
        if (-not $owned) { [Console]::Error.WriteLine("Could not verify created container $containerId."); exit 1 }

        $stage = 'Disposable container startup'
        $start = Invoke-Docker -Arguments @('start', $containerId) -Operation $stage -TimeoutSeconds 30
        $failure = Get-ChildFailure $start $stage
        if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
        $binding = Get-OwnedPort
        if ($binding.Failure) { [Console]::Error.WriteLine($binding.Failure); exit 1 }
        $port = $binding.Port
        $deadline = [Diagnostics.Stopwatch]::StartNew()
        do {
            $readiness = Invoke-Docker -Arguments @('exec', $containerId, 'pg_isready', '-h', '127.0.0.1',
                '-t', '2', '-U', 'team21_bootstrap', '-d', 'postgres') -Operation 'PostgreSQL readiness' -TimeoutSeconds 5
            if ($readiness.Failure) { [Console]::Error.WriteLine($readiness.Failure); exit 1 }
            if ($readiness.ExitCode -eq 0) { break }
            if ($deadline.Elapsed.TotalSeconds -ge 60) {
                [Console]::Error.WriteLine('Disposable PostgreSQL did not become ready within 60 seconds.')
                exit 1
            }
            Start-Sleep -Milliseconds 500
        } while ($true)
        $version = Invoke-Docker -Arguments @('exec', $containerId, 'psql', '-XAt', '-U', 'team21_bootstrap',
            '-d', 'postgres', '-c', 'SHOW server_version_num') -Operation 'PostgreSQL version check'
        $failure = Get-ChildFailure $version 'PostgreSQL version check'
        if ($failure) { [Console]::Error.WriteLine($failure); exit 1 }
        if ($version.Output -cnotmatch '^17\d{4}$') {
            [Console]::Error.WriteLine('The disposable server must be PostgreSQL 17.')
            exit 1
        }
        Write-Output "Verified PostgreSQL $($version.Output) at 127.0.0.1:$port."

        $passwords = @{}
        foreach ($key in $databaseProfiles) {
            $stage = "$key database provisioning"
            $definition = $profiles[$key]
            $passwords["$($definition.Database)_owner"] = [Guid]::NewGuid().ToString('N')
            if ($definition.RestrictedAudit) {
                foreach ($role in $auditVariables.Keys) { $passwords[$role] = [Guid]::NewGuid().ToString('N') }
            }
            $database = New-TestDatabase $definition $passwords
            if ($database.Failure) { [Console]::Error.WriteLine($database.Failure); exit 1 }
            Write-Output $database.Message
        }
    }
    $exitCode = 0
    foreach ($key in $selected) {
        $stage = "$key PostgreSQL test process"
        $definition = $profiles[$key]
        $environment = $testEnvironment.Clone()
        if ($definition.SelfManaged) {
            # Docker CLI uses four slashes. Docker.DotNet needs the same pipe as a URI with host ".".
            $environment['DOCKER_HOST'] = $dockerEndpoint -creplace '^npipe:////\./pipe/', 'npipe://./pipe/'
        } else {
            $binding = Get-OwnedPort
            if ($binding.Failure) { [Console]::Error.WriteLine($binding.Failure); exit 1 }
            if ($binding.Port -ne $port) {
                [Console]::Error.WriteLine("Docker port ownership changed before $key tests.")
                exit 1
            }
            $name = $definition.Database
            $connection = [Data.Common.DbConnectionStringBuilder]::new()
            $connection['Host'] = '127.0.0.1'
            $connection['Port'] = $port
            $connection['Database'] = $name
            $connection['Username'] = "$($name)_owner"
            $connection['Password'] = $passwords["$($name)_owner"]
            $environment[$definition.Variable] = $connection.ConnectionString
            if ($definition.RestrictedAudit) {
                foreach ($role in $auditVariables.Keys) {
                    $connection['Username'] = $role
                    $connection['Password'] = $passwords[$role]
                    $environment[$auditVariables[$role]] = $connection.ConnectionString
                }
            }
        }
        $rawTrx = Join-Path $rawResults "$key.trx"
        $test = Invoke-Child -Executable $dotnet -Arguments ((Get-TestArguments $definition.Project) + @('--filter',
            (Get-ProfileFilter $definition @($definition.Fixtures.Keys)), '--results-directory', $rawResults,
            '--logger', "trx;LogFileName=$key.trx")) -Operation $stage -TimeoutSeconds $TestTimeoutSeconds `
            -IsolatedEnvironment -Environment $environment
        if ($test.Failure) { [Console]::Error.WriteLine($test.Failure); exit 1 }
        $report = Read-ProfileResults $rawTrx $definition $key
        if ($report.Failure) {
            [Console]::Error.WriteLine("$($report.Failure) Test process exit code: $($test.ExitCode).")
            $exitCode = 1
            continue
        }
        Save-ProfileResults (Join-Path $results "$key.trx") $report
        $outcome = $report.Outcomes
        Write-Output "$key passed=$($outcome.Passed) failed=$($outcome.Failed) skipped=$($outcome.NotExecuted). Sanitized TRX: $results/$key.trx"
        if ($test.ExitCode -ne 0 -or $report.Summary -cne 'Completed' -or $outcome.Failed -ne 0 -or $outcome.NotExecuted -ne 0) {
            foreach ($entry in $report.Entries | Where-Object { $_.Outcome -ne 'Passed' }) {
                Write-Output "$key $($entry.Outcome) $($entry.Fixture)::$($entry.Name)"
            }
            [Console]::Error.WriteLine("$key did not pass (test process exit code $($test.ExitCode)).")
            $exitCode = 1
        }
    }
} catch {
    Write-RunnerFailure $stage
    $exitCode = 1
} finally {
    if ($creationAttempted) {
        try {
            $cleanup = Remove-OwnedContainer
            if ($cleanup.Failure) {
                [Console]::Error.WriteLine($cleanup.Failure)
                $exitCode = 1
            } else {
                Write-Output $cleanup.Message
            }
        } catch {
            Write-RunnerFailure 'Disposable Docker cleanup'
            $exitCode = 1
        }
    }
    if ($rawResults) {
        try {
            $directory = Get-Item -LiteralPath $rawResults
            if ($directory.FullName -cne $rawResults -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                [Console]::Error.WriteLine("Could not remove private scratch directory $rawResults because its identity changed.")
                $exitCode = 1
            } else {
                [IO.Directory]::Delete($rawResults, $true)
            }
        } catch {
            [Console]::Error.WriteLine("Could not remove private scratch directory $rawResults.")
            $exitCode = 1
        }
    }
}
exit $exitCode
