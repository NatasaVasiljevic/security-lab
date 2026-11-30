#requires -Version 7.4
[CmdletBinding()]
param([string]$RunnerPath = (Join-Path (Split-Path $PSScriptRoot) 'test-team21-postgres.ps1'))

$ErrorActionPreference = 'Stop'
if (-not $IsLinux) {
    [Console]::Error.WriteLine('This probe requires Linux.')
    exit 1
}
$runner = (Resolve-Path -LiteralPath $RunnerPath -ErrorAction SilentlyContinue).Path
if (-not $runner) {
    [Console]::Error.WriteLine('The probe runner could not be resolved.')
    exit 1
}
$repository = [IO.Path]::GetFullPath((Join-Path (Split-Path $runner) '..'))
$root = Join-Path '/tmp' "team21-linux-probe-$([Guid]::NewGuid().ToString('N'))"
$mode = [IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
$workload = Join-Path $root 'workload.sh'
$source = @'
set -f
mode=$1
root=$2
name=$3
pipe=$4
argument=$5
stop=$6
IFS= read -r stat < "/proc/$$/stat" || exit 125
set -- ${stat##*) }
printf '%s|%s\n' "$$" "${20}" > "$root/$name.tmp"
/bin/mv "$root/$name.tmp" "$root/$name" || exit 125
case "$mode" in
    success) printf '%s|%s|' "$TEAM21_D1_MARKER" "$argument"; /bin/cat; exit 0 ;;
    nonzero) exit 23 ;;
    hold)
        if [ "$pipe" = stdout ]; then exec 2>&-; printf '%s\n' stdout; fi
        if [ "$pipe" = stderr ]; then exec 1>&-; printf '%s\n' stderr >&2; fi
        # A fixture-only fallback gives the probe a way to stop its own workload on failure.
        attempts=0
        while [ -d "$root" ] && [ ! -f "$stop" ] && [ "$attempts" -lt 500 ]; do
            attempts=$((attempts + 1))
            /bin/sleep 0.05
        done
        exit 0 ;;
    tree) /bin/sh "$0" level "$root" "$name-child" "$pipe" "$argument" "$stop" & ;;
    *) /bin/sh "$0" hold "$root" "$name-child" "$pipe" "$argument" "$stop" & ;;
esac
case "$mode" in
    timeout|level) wait ;;
    *)
        # The observer releases the parent after verifying every expected live identity.
        attempts=0
        while [ ! -f "$root/$name-release" ]; do
            [ -d "$root" ] && [ ! -f "$stop" ] && [ "$attempts" -lt 400 ] || exit 124
            attempts=$((attempts + 1))
            /bin/sleep 0.025
        done
        : > "$root/$name-exiting" ;;
esac
exit 0
'@

function New-ProbeFailure([string]$Message) {
    return @{ ExitCode = 1; Failure = $Message }
}

function Get-Stamp([int]$Id) {
    try { $stat = [IO.File]::ReadAllText("/proc/$Id/stat") }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return }
    catch [IO.IOException], [UnauthorizedAccessException] {
        $cause = $_.Exception
        if ($cause -is [Management.Automation.MethodInvocationException]) { $cause = $cause.InnerException }
        # .NET preserves the Unix errno. ESRCH (3) means the process exited during the read.
        if ($cause -is [IO.IOException] -and $cause.HResult -eq 3) { return }
        return New-ProbeFailure "Could not read the identity of PID $Id."
    }
    $end = $stat.LastIndexOf(') ')
    if ($end -lt 0) { return New-ProbeFailure "Invalid stat record for PID $Id." }
    $fields = $stat.Substring($end + 2).Split(' ')
    if ($fields.Count -lt 20 -or $fields[19] -cnotmatch '^\d+$') {
        return New-ProbeFailure "Invalid stat record for PID $Id."
    }
    return @{ Start = $fields[19]; State = $fields[0]; Group = $fields[2]; Session = $fields[3] }
}

function Get-Survivors($Tracked) {
    $ids = @()
    foreach ($member in $Tracked.Values) {
        $current = Get-Stamp $member.Id
        if ($current.Failure) { return $current }
        if ($current.Start -ceq $member.Start -and $current.State -cnotin 'Z','X') { $ids += $member.Id }
    }
    return @{ ProcessIds = $ids }
}

$entry = {
    param($Runner, $Repository, $ProbeArgs, $Deadline, $Payload, $ProbeEnvironment)
    $ErrorActionPreference = 'Stop'
    $repository = $Repository
    $ast = [Management.Automation.Language.Parser]::ParseFile($Runner, [ref]$null, [ref]$null)
    foreach ($fn in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
        . ([scriptblock]::Create($fn.Extent.Text))
    }
    $environment = @{ TEAM21_D1_MARKER = 'child-value' }
    foreach ($key in $ProbeEnvironment.Keys) { $environment[$key] = $ProbeEnvironment[$key] }
    $parameters = @{
        Executable = '/bin/sh'; Arguments = $ProbeArgs; Operation = 'Linux process probe'; TimeoutSeconds = $Deadline
        IsolatedEnvironment = $true; InputText = $Payload; Environment = $environment
    }
    try { Invoke-Child @parameters } catch { @{ ExitCode = 1; Failure = 'Linux process probe infrastructure failed.' } }
}

function Invoke-Probe {
    param(
        [string]$Name, [string]$Kind, [string]$Pipe = 'both', [int]$Deadline = 10,
        [int]$Exit = -1, [string]$Failure, [string[]]$Descendants = @(), [switch]$Cancel
    )
    $instance = [PowerShell]::Create()
    $tracked = @{}
    $release = $Kind -in 'orphan','tree'
    $scratch = $null
    $argument = 'quoted value "and" \ slash'
    $payload = "input line one$([char]10)input line two"
    $stop = Join-Path $root "$Name-stop"
    $cleanupFailure = $null
    try {
        $outcome = . {
            $argv = [string[]]@($workload, $Kind, $root, $Name, $Pipe, $argument, $stop)
            $null = $instance.AddScript($entry.ToString()).AddArgument($runner).AddArgument($repository).AddArgument($argv)
            $null = $instance.AddArgument($Deadline).AddArgument($(if ($Kind -eq 'success') { $payload } else { '' })).AddArgument(@{})
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $async = $instance.BeginInvoke()
            if ($Descendants.Count -gt 0) {
                $markers = @($Name) + @($Descendants | ForEach-Object { "$Name-$_" })
                while ($tracked.Count -lt $markers.Count -and -not $async.IsCompleted -and $clock.Elapsed.TotalSeconds -lt 8) {
                    foreach ($marker in $markers) {
                        if ($tracked.ContainsKey($marker)) { continue }
                        $path = Join-Path $root $marker
                        if (-not [IO.File]::Exists($path)) { continue }
                        $idValue = 0
                        if ([IO.File]::ReadAllText($path).Trim() -notmatch '^(\d+)\|(\d+)$' -or
                            -not [int]::TryParse($Matches[1], [ref]$idValue) -or $idValue -lt 1) {
                            return New-ProbeFailure "Invalid identity marker $marker."
                        }
                        $start = $Matches[2]
                        $stamp = Get-Stamp $idValue
                        if ($stamp.Failure) { return $stamp }
                        if ($stamp.Start -ceq $start -and $stamp.State -cnotin 'Z','X') {
                            $tracked[$marker] = @{ Id = $idValue; Start = $start; Group = $stamp.Group; Session = $stamp.Session }
                        }
                    }
                    Start-Sleep -Milliseconds 15
                }
                if ($tracked.Count -ne $markers.Count) {
                    $missing = $markers | Where-Object { -not $tracked.ContainsKey($_) }
                    return New-ProbeFailure "$Name did not observe the expected live processes: $($missing -join ', ')."
                }
                $group = $tracked[$Name].Group
                $observer = Get-Stamp $PID
                if ($observer.Failure) { return $observer }
                if (-not $observer -or $group -cnotmatch '^[1-9]\d*$' -or $group -ceq $observer.Group -or
                    @($tracked.Values | Where-Object { $_.Group -cne $group -or $_.Session -cne $group }).Count -ne 0) {
                    return New-ProbeFailure "$Name did not start processes in one owned session and group."
                }
                # Compare pipe identities. A shell may reuse descriptor 3 for its script.
                $controlPipe = [IO.FileInfo]::new("/proc/$group/fd/3").LinkTarget
                if ($controlPipe -notmatch '^pipe:\[\d+\]$') {
                    return New-ProbeFailure "$Name could not identify the supervisor control pipe."
                }
                foreach ($member in $tracked.Values) {
                    foreach ($descriptor in [IO.Directory]::EnumerateFileSystemEntries("/proc/$($member.Id)/fd")) {
                        if ([IO.FileInfo]::new($descriptor).LinkTarget -ceq $controlPipe) {
                            return New-ProbeFailure "$Name workload inherited the supervisor control pipe."
                        }
                    }
                }
                # Check the supervisor's actual scratch path, without scanning other invocations.
                $argvBytes = [IO.File]::ReadAllBytes("/proc/$group/cmdline")
                $paths = @([Text.Encoding]::UTF8.GetString($argvBytes).Split([char]0) -cmatch '^/tmp/team21-pg-process-[a-f0-9]{32}$')
                if ($paths.Count -ne 1) { return New-ProbeFailure "$Name could not identify the supervisor scratch directory." }
                $scratch = $paths[0]
            }
            if ($release) { [IO.File]::WriteAllText((Join-Path $root "$Name-release"), '') }
            if ($Cancel) { $instance.Stop() }
            if (-not $async.AsyncWaitHandle.WaitOne(15000)) { return New-ProbeFailure "$Name exceeded the lifecycle budget." }
            $results = @()
            try { $results = @($instance.EndInvoke($async)) }
            catch [Management.Automation.PipelineStoppedException] {
                if (-not $Cancel) { return New-ProbeFailure "$Name stopped without a cancellation request." }
            }

            # Compare recorded process identities before disposing the runspace or the test container.
            $survivors = Get-Survivors $tracked
            if ($survivors.Failure) { return $survivors }
            Write-Host "Observed $Name before teardown. owned=$($tracked.Count), survivors=$($survivors.ProcessIds.Count), controlAlive=$(-not $control.HasExited), elapsedMs=$([int]$clock.Elapsed.TotalMilliseconds)"
            if ($survivors.ProcessIds.Count -ne 0 -or $control.HasExited) {
                return New-ProbeFailure "$Name failed process verification. $($results[0].Failure)"
            }
            if ($scratch -and [IO.Directory]::Exists($scratch)) { return New-ProbeFailure "$Name left its supervisor scratch directory." }
            if ($release -and -not [IO.File]::Exists((Join-Path $root "$Name-exiting"))) {
                return New-ProbeFailure "$Name parent did not reach its normal exit after readiness release."
            }
            if ($Cancel) {
                if ($instance.InvocationStateInfo.State -ne 'Stopped') { return New-ProbeFailure 'Cancellation was not observed.' }
            } elseif ($Failure) {
                if ($results.Count -ne 1 -or $results[0].ExitCode -ne 1 -or $results[0].Failure -notlike $Failure) {
                    return New-ProbeFailure "$Name had an unexpected failure result. $($results[0].Failure)"
                }
            } elseif ($results.Count -ne 1 -or $results[0].ExitCode -ne $Exit -or $results[0].Failure -or
                ($Kind -eq 'success' -and $results[0].Output -cne "child-value|$argument|$payload")) {
                return New-ProbeFailure "$Name returned an unexpected status or payload. $($results[0].Failure)"
            }
            return @{ ExitCode = 0 }
        }
    } finally {
        # Release only this probe's fixture processes, and only after observing the runner's result.
        try { [IO.File]::WriteAllText($stop, '') }
        catch { $cleanupFailure = "Could not release the fixture for $Name during cleanup." }
        try {
            if ($instance.InvocationStateInfo.State -eq 'Running') { $instance.Stop() }
        } catch {
            $cleanupFailure = "Could not stop the runspace for $Name."
        } finally { $instance.Dispose() }
        $teardown = [Diagnostics.Stopwatch]::StartNew()
        while ($true) {
            $survivors = Get-Survivors $tracked
            if ($survivors.Failure) { $cleanupFailure = $survivors.Failure; break }
            if ($survivors.ProcessIds.Count -eq 0) { break }
            if ($teardown.ElapsedMilliseconds -ge 2000) {
                $cleanupFailure = "$Name fixture did not settle after emergency stop."
                break
            }
            Start-Sleep -Milliseconds 25
        }
    }
    if ($cleanupFailure) { return New-ProbeFailure $cleanupFailure }
    return $outcome
}

function Test-StartupEndpointGate {
    # A simulated executable would leave a marker if the real runner invoked it.
    $shim = Join-Path $root 'shim'
    $null = [IO.Directory]::CreateDirectory($shim, $mode)
    $marker = Join-Path $root 'external-command-invoked'
    foreach ($name in 'docker','dotnet') {
        $file = Join-Path $shim $name
        [IO.File]::WriteAllText($file, '#!/bin/sh' + [char]10 +
            'printf "%s\n" "$0" > "$TEAM21_D1_STARTUP_MARKER"' + [char]10 + 'exit 77' + [char]10)
        [IO.File]::SetUnixFileMode($file, $mode)
    }
    $pwsh = (Get-Process -Id $PID).Path
    $arguments = @('-c','exec "$@" 2>&1','team21-endpoint-probe',$pwsh,'-NoLogo','-NoProfile','-File',$runner,
        '-DotnetPath',(Join-Path $shim 'dotnet'))
    $environment = @{
        PATH = "$($shim):/usr/bin:/bin"; DOCKER_HOST = 'tcp://127.0.0.1:1'
        DOCKER_CONTEXT = $null; TEAM21_D1_STARTUP_MARKER = $marker
    }
    $result = & $entry $runner $repository $arguments 15 '' $environment
    if ($result.ExitCode -ne 1 -or $result.Failure -or [IO.File]::Exists($marker) -or
        $result.Output -notlike '*effective Docker endpoint must be a supported local socket*') {
        return New-ProbeFailure 'Startup endpoint gate did not reject TCP before invoking Docker or .NET.'
    }
    return @{ ExitCode = 0 }
}

$control = $null
$ownsRoot = $false
$exitCode = 1
$saved = [Environment]::GetEnvironmentVariable('TEAM21_D1_MARKER')
try {
    $outcome = . {
        if (Test-Path -LiteralPath $root) { return New-ProbeFailure 'The probe scratch directory already exists.' }
        $null = [IO.Directory]::CreateDirectory($root, $mode)
        $ownsRoot = $true
        [IO.File]::WriteAllText($workload, $source.Replace([string][char]13, ''))
        $controlInfo = [Diagnostics.ProcessStartInfo]::new('/bin/sh')
        $controlInfo.UseShellExecute = $false
        $controlInfo.RedirectStandardInput = $true
        $controlInfo.ArgumentList.Add('-c')
        $controlInfo.ArgumentList.Add('IFS= read -r ignored || :')
        $control = [Diagnostics.Process]::Start($controlInfo)
        if (-not $control) { return New-ProbeFailure 'Could not start the control fixture.' }
        [Environment]::SetEnvironmentVariable('TEAM21_D1_MARKER', 'caller-value')
        Write-Host "PowerShell $($PSVersionTable.PSVersion); Linux $(uname -r)"

        $cases = @(
            @{ Name = 'success-argv-stdin-environment'; Kind = 'success'; Exit = 0 }
            @{ Name = 'nonzero'; Kind = 'nonzero'; Exit = 23 }
            @{ Name = 'orphan-stdout'; Kind = 'orphan'; Pipe = 'stdout'; Descendants = 'child'; Failure = '*output streams open*' }
            @{ Name = 'orphan-stderr'; Kind = 'orphan'; Pipe = 'stderr'; Descendants = 'child'; Failure = '*output streams open*' }
            @{ Name = 'nested-descendants'; Kind = 'tree'; Descendants = @('child','child-child'); Failure = '*output streams open*' }
            @{ Name = 'timeout'; Kind = 'timeout'; Deadline = 2; Descendants = 'child'; Failure = '*timed out after 2 seconds*' }
            @{ Name = 'cancellation'; Kind = 'timeout'; Descendants = 'child'; Cancel = $true }
        )
        foreach ($case in $cases) {
            $result = Invoke-Probe @case
            if ($result.ExitCode -ne 0) { return $result }
            Write-Host "PASS $($case.Name)"
        }
        $gate = Test-StartupEndpointGate
        if ($gate.ExitCode -ne 0) { return $gate }
        Write-Host 'PASS runner startup rejects a TCP Docker endpoint before invoking Docker or .NET'
        if ([Environment]::GetEnvironmentVariable('TEAM21_D1_MARKER') -cne 'caller-value') {
            return New-ProbeFailure 'Caller environment changed.'
        }
        Write-Host 'PASS caller environment preserved'
        return @{ ExitCode = 0 }
    }
    $exitCode = $outcome.ExitCode
    if ($outcome.Failure) { [Console]::Error.WriteLine($outcome.Failure) }
} catch {
    [Console]::Error.WriteLine('Linux probe infrastructure failed.')
} finally {
    [Environment]::SetEnvironmentVariable('TEAM21_D1_MARKER', $saved)
    if ($control) {
        try {
            $control.StandardInput.Close()
            if (-not $control.WaitForExit(5000)) {
                [Console]::Error.WriteLine('Control process did not exit after its stdin closed.')
                $exitCode = 1
            }
        } catch {
            [Console]::Error.WriteLine('Could not clean up the control fixture.')
            $exitCode = 1
        } finally { $control.Dispose() }
    }
    if ($ownsRoot) {
        try {
            $directory = Get-Item -LiteralPath $root
            if ($directory.FullName -cne $root -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                [Console]::Error.WriteLine('Probe scratch directory identity changed.')
                $exitCode = 1
            } else {
                [IO.Directory]::Delete($root, $true)
            }
        } catch {
            [Console]::Error.WriteLine('Could not remove the probe scratch directory.')
            $exitCode = 1
        }
    }
}
exit $exitCode
