#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or $PSVersionTable.PSEdition -ne 'Desktop') {
    [Console]::Error.WriteLine('This probe requires Windows PowerShell 5.1 to compile its console fixture.')
    exit 1
}
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runner = Join-Path $repository 'scripts/test-team21-postgres.ps1'
$temp = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) "team21-win-probe-$([Guid]::NewGuid().ToString('N'))"))
$exe = Join-Path $temp 'OwnedChildProbe.exe'
$source = @'
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

public class OwnedChildProbe
{
    public static int Main(string[] args)
    {
        string mode = args[0], directory = args[1], marker = args[2], pipe = args[3];
        using (var self = Process.GetCurrentProcess())
        {
            string path = Path.Combine(directory, marker);
            File.WriteAllText(path + ".tmp", self.Id + "|" + self.StartTime.ToUniversalTime().ToFileTimeUtc());
            File.Move(path + ".tmp", path);
        }
        if (mode == "success")
        {
            Console.Write(Environment.GetEnvironmentVariable("TEAM21_C1_MARKER") + "|" +
                args[5] + "|" + Console.In.ReadToEnd());
            return 0;
        }
        if (mode == "nonzero") return 23;
        if (mode == "control") { Thread.Sleep(120000); return 0; }
        if (mode == "hold")
        {
            if (pipe == "stdout") { CloseHandle(GetStdHandle(-12)); Console.WriteLine("stdout retained"); }
            if (pipe == "stderr") { CloseHandle(GetStdHandle(-11)); Console.Error.WriteLine("stderr retained"); }
            Thread.Sleep(25000);
            return 0;
        }
        string release = args[4];
        var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            (mode == "tree" ? "level" : "hold") + " \"" + directory + "\" " + marker + "-child " + pipe + " " + release);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        using (Process child = Process.Start(start)) { }
        if (mode == "timeout" || mode == "level")
        {
            Thread.Sleep(25000);
            return 0;
        }
        // The observer releases the parent only after checking every expected live identity.
        using (var gate = EventWaitHandle.OpenExisting(release))
            return gate.WaitOne(15000) ? 0 : 124;
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int index);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
'@

function New-ProbeFailure([string]$Message) {
    return @{ ExitCode = 1; Failure = $Message }
}

function Get-PinnedProcess([string]$Marker) {
    $path = Join-Path $temp $Marker
    if (-not (Test-Path -LiteralPath $path)) { return }
    $id = 0
    $start = 0L
    if ((Get-Content -LiteralPath $path -Raw) -notmatch '^(\d+)\|(\d+)$' -or
        -not [int]::TryParse($Matches[1], [ref]$id) -or -not [long]::TryParse($Matches[2], [ref]$start) -or $id -lt 1) {
        return New-ProbeFailure "Invalid identity marker $Marker."
    }
    $process = Get-Process -Id $id -ErrorAction SilentlyContinue
    if (-not $process) { return }
    $pinned = $false
    try {
        $null = $process.Handle
        $pinned = $process.StartTime.ToUniversalTime().ToFileTimeUtc() -eq $start -and $process.Path -ceq $exe
        if ($pinned) { return @{ Process = $process } }
    } catch [InvalidOperationException], [ComponentModel.Win32Exception] {
        # A process that cannot be pinned is never eligible for cleanup.
    } finally {
        if (-not $pinned) { $process.Dispose() }
    }
}

function New-ProbeStartInfo([string]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $exe
    $info.Arguments = $Arguments
    $info.WorkingDirectory = $repository
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    return $info
}

$entry = {
    param($Path, $RepositoryPath, $Probe, $ProbeArgs, $Timeout, $Payload)
    $ErrorActionPreference = 'Stop'
    $repository = $RepositoryPath
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$null)
    foreach ($fn in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
        . ([scriptblock]::Create($fn.Extent.Text))
    }
    $parameters = @{
        Executable = $Probe; Arguments = $ProbeArgs; Operation = 'Controlled process probe'
        TimeoutSeconds = $Timeout; IsolatedEnvironment = $true; InputText = $Payload
        Environment = @{ TEAM21_C1_MARKER = 'child-value' }
    }
    try { Invoke-Child @parameters } catch { @{ ExitCode = 1; Failure = 'Controlled process probe infrastructure failed.' } }
}

function Invoke-Probe {
    param(
        [string]$Name, [string]$Mode, [string]$Pipe = 'both', [int]$Timeout = 10,
        [int]$ExpectedExit = -1, [string]$ExpectedFailure, [string[]]$Descendants = @(), [switch]$Cancel
    )
    $hostRunspace = [PowerShell]::Create()
    $owned = @{}
    $markers = @($Name) + @($Descendants | ForEach-Object { "$Name-$_" })
    $releaseName = 'Local\Team21Probe-' + [Guid]::NewGuid().ToString('N')
    $release = $null
    $argument = 'quoted value "and" \ slash\'
    $payload = "input line one$([char]10)input line two"
    $cleanupFailure = $null
    try {
        $outcome = . {
            if ($Mode -in 'orphan','tree') {
                $release = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $releaseName)
            }
            $argsForProbe = [string[]]@($Mode, $temp, $Name, $Pipe, $releaseName, $argument)
            $null = $hostRunspace.AddScript($entry.ToString()).AddArgument($runner).AddArgument($repository).AddArgument($exe)
            $null = $hostRunspace.AddArgument($argsForProbe).AddArgument($Timeout).AddArgument($(if ($Mode -eq 'success') { $payload } else { '' }))
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $pending = $hostRunspace.BeginInvoke()
            if ($Descendants.Count -gt 0) {
                while ($owned.Count -lt $markers.Count -and -not $pending.IsCompleted -and $clock.Elapsed.TotalSeconds -lt 8) {
                    foreach ($marker in $markers) {
                        if ($owned.ContainsKey($marker)) { continue }
                        $pin = Get-PinnedProcess $marker
                        if ($pin.Failure) { return $pin }
                        if ($pin.Process) { $owned[$marker] = $pin.Process }
                    }
                    Start-Sleep -Milliseconds 15
                }
                if ($owned.Count -ne $markers.Count) {
                    $missing = $markers | Where-Object { -not $owned.ContainsKey($_) }
                    return New-ProbeFailure "$Name could not pin the expected processes: $($missing -join ', ')."
                }
            }
            if ($release) {
                if ($owned[$Name].WaitForExit(0)) { return New-ProbeFailure "$Name parent exited before the readiness release." }
                $null = $release.Set()
            }
            if ($Cancel) { $hostRunspace.Stop() }
            if (-not $pending.AsyncWaitHandle.WaitOne(15000)) { return New-ProbeFailure "$Name exceeded the verification bound." }
            $result = @()
            try { $result = @($hostRunspace.EndInvoke($pending)) }
            catch [Management.Automation.PipelineStoppedException] {
                if (-not $Cancel) { return New-ProbeFailure "$Name stopped without a cancellation request." }
            }

            # Measure the exact pinned handles before any emergency cleanup.
            $survivors = @($owned.Keys | Where-Object { -not $owned[$_].WaitForExit(0) })
            Write-Host "Observed $Name before teardown. owned=$($owned.Count), survivors=$($survivors.Count), controlAlive=$(-not $control.WaitForExit(0)), elapsedMs=$([int]$clock.Elapsed.TotalMilliseconds)"
            if ($survivors.Count -gt 0 -or $control.WaitForExit(0)) {
                return New-ProbeFailure "$Name failed process ownership verification. Active markers $($survivors -join ', '). Result $($result[0].Failure)"
            }
            if ($release -and $owned[$Name].ExitCode -ne 0) { return New-ProbeFailure "$Name parent did not exit normally after readiness release." }
            if ($Cancel) {
                if ($hostRunspace.InvocationStateInfo.State -ne 'Stopped') { return New-ProbeFailure "$Name was not cancelled." }
            } elseif ($ExpectedFailure) {
                if ($result.Count -ne 1 -or $result[0].ExitCode -ne 1 -or $result[0].Failure -notlike $ExpectedFailure) {
                    return New-ProbeFailure "$Name had an unexpected failure result."
                }
            } elseif ($result.Count -ne 1 -or $result[0].ExitCode -ne $ExpectedExit -or $result[0].Failure -or
                ($Mode -eq 'success' -and $result[0].Output -cne "child-value|$argument|$payload")) {
                return New-ProbeFailure "$Name returned an unexpected exit code or output."
            }
            return @{ ExitCode = 0 }
        }
    } finally {
        try {
            if ($hostRunspace.InvocationStateInfo.State -eq 'Running') { $hostRunspace.Stop() }
        } catch {
            $cleanupFailure = "Could not stop the runspace for $Name."
        } finally {
            $hostRunspace.Dispose()
            if ($release) { $release.Dispose() }
        }
        # A readiness failure may have left a valid marker we had not reached yet.
        foreach ($marker in $markers) {
            if ($owned.ContainsKey($marker)) { continue }
            try {
                $pin = Get-PinnedProcess $marker
                if ($pin.Process) { $owned[$marker] = $pin.Process }
                if ($pin.Failure) { $cleanupFailure = $pin.Failure }
            } catch {
                $cleanupFailure = "Could not verify the process marker $marker during cleanup."
            }
        }
        foreach ($process in $owned.Values) {
            try {
                if (-not $process.WaitForExit(0)) {
                    $process.Kill()
                    if (-not $process.WaitForExit(5000)) { $cleanupFailure = "$Name fixture did not exit after emergency cleanup." }
                }
            } catch {
                $cleanupFailure = "Could not clean up a pinned fixture process for $Name."
            } finally { $process.Dispose() }
        }
    }
    if ($cleanupFailure) { return New-ProbeFailure $cleanupFailure }
    return $outcome
}

$control = $null
$ownsTemp = $false
$exitCode = 1
$saved = [Environment]::GetEnvironmentVariable('TEAM21_C1_MARKER')
try {
    $outcome = . {
        $null = New-Item -ItemType Directory -Path $temp
        $ownsTemp = $true
        Add-Type -TypeDefinition $source -OutputType ConsoleApplication -OutputAssembly $exe
        $warmup = & $entry $runner $repository $exe @('success', $temp, 'warmup', 'both', 'unused', 'warmup') 8 ''
        if ($warmup.ExitCode -ne 0 -or $warmup.Failure) { return New-ProbeFailure "Warmup failed. $($warmup.Failure)" }
        $control = [Diagnostics.Process]::Start((New-ProbeStartInfo "control ""$temp"" control both"))
        if (-not $control) { return New-ProbeFailure 'Could not start the control fixture.' }
        $null = $control.Handle
        [Environment]::SetEnvironmentVariable('TEAM21_C1_MARKER', 'caller-value')

        $cases = @(
            @{ Name = 'success'; Mode = 'success'; ExpectedExit = 0 }
            @{ Name = 'nonzero'; Mode = 'nonzero'; ExpectedExit = 23 }
            @{ Name = 'orphan-stdout'; Mode = 'orphan'; Pipe = 'stdout'; Descendants = 'child'; ExpectedFailure = '*output streams open*' }
            @{ Name = 'orphan-stderr'; Mode = 'orphan'; Pipe = 'stderr'; Descendants = 'child'; ExpectedFailure = '*output streams open*' }
            @{ Name = 'nested-descendants'; Mode = 'tree'; Descendants = @('child','child-child'); ExpectedFailure = '*output streams open*' }
            @{ Name = 'direct-timeout'; Mode = 'timeout'; Timeout = 2; Descendants = 'child'; ExpectedFailure = '*timed out after 2 seconds*' }
            @{ Name = 'cancellation'; Mode = 'timeout'; Descendants = 'child'; Cancel = $true }
        )
        foreach ($case in $cases) {
            $result = Invoke-Probe @case
            if ($result.ExitCode -ne 0) { return $result }
            Write-Host "PASS $($case.Name)"
        }

        $job = [Team21.Testing.ContainedProcess]::new()
        $member = $null
        try {
            $job.Start((New-ProbeStartInfo "hold ""$temp"" repeat both"))
            if (-not $job.Started) { return New-ProbeFailure 'Could not start the repeated cleanup fixture.' }
            for ($attempt = 0; -not $member -and $attempt -lt 100; $attempt++) {
                $pin = Get-PinnedProcess 'repeat'
                if ($pin.Failure) { return $pin }
                $member = $pin.Process
                if (-not $member) { Start-Sleep -Milliseconds 20 }
            }
            if (-not $member -or -not $job.StopAndVerify() -or -not $job.StopAndVerify() -or
                -not $member.WaitForExit(0) -or $control.WaitForExit(0)) { return New-ProbeFailure 'Repeated cleanup failed.' }
            Write-Host 'PASS repeated cleanup returned verified empty twice'
        } finally {
            $job.Dispose()
            if ($member) { $member.Dispose() }
        }

        "$($control.Id)|$($control.StartTime.ToUniversalTime().ToFileTimeUtc() - 1)" |
            Set-Content -NoNewline -LiteralPath (Join-Path $temp 'mismatched-identity')
        $mismatched = Get-PinnedProcess 'mismatched-identity'
        if ($mismatched.Failure) { return $mismatched }
        if ($mismatched.Process) {
            $mismatched.Process.Dispose()
            return New-ProbeFailure 'Mismatched identity was accepted.'
        }
        if ($control.WaitForExit(0)) { return New-ProbeFailure 'The unowned control process did not remain live.' }
        Write-Host 'PASS synthetic PID reuse and ownership mismatch rejected without touching control'
        if ([Environment]::GetEnvironmentVariable('TEAM21_C1_MARKER') -cne 'caller-value') {
            return New-ProbeFailure 'Caller environment changed.'
        }
        Write-Host 'PASS caller environment preserved'
        return @{ ExitCode = 0 }
    }
    $exitCode = $outcome.ExitCode
    if ($outcome.Failure) { [Console]::Error.WriteLine($outcome.Failure) }
} catch {
    [Console]::Error.WriteLine('Windows probe infrastructure failed.')
} finally {
    [Environment]::SetEnvironmentVariable('TEAM21_C1_MARKER', $saved)
    if ($control) {
        try {
            if (-not $control.WaitForExit(0)) {
                $control.Kill()
                if (-not $control.WaitForExit(5000)) {
                    [Console]::Error.WriteLine('The control fixture did not exit during cleanup.')
                    $exitCode = 1
                }
            }
        } catch {
            [Console]::Error.WriteLine('Could not clean up the control fixture.')
            $exitCode = 1
        } finally { $control.Dispose() }
    }
    if ($ownsTemp) {
        try {
            $directory = Get-Item -LiteralPath $temp
            if ($directory.FullName -cne $temp -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                [Console]::Error.WriteLine('Probe scratch directory identity changed.')
                $exitCode = 1
            } else {
                [IO.Directory]::Delete($temp, $true)
            }
        } catch {
            [Console]::Error.WriteLine('Could not remove the probe scratch directory.')
            $exitCode = 1
        }
    }
}
exit $exitCode
