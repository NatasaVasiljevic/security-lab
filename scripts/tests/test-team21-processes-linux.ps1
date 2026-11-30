#requires -Version 7.4
[CmdletBinding()]
param([string]$RunnerPath = (Join-Path (Split-Path $PSScriptRoot) 'test-team21-postgres.ps1'))

$ErrorActionPreference = 'Stop'
if (-not $IsLinux) { throw 'This probe requires Linux.' }
$runner = (Resolve-Path -LiteralPath $RunnerPath).Path
$repository = [IO.Path]::GetFullPath((Join-Path (Split-Path $runner) '..'))
$root = Join-Path '/tmp' "team21-linux-probe-$([Guid]::NewGuid().ToString('N'))"
$mode = [IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
$null = [IO.Directory]::CreateDirectory($root, $mode)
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

function Get-Stamp([int]$Id) {
    try { $stat = [IO.File]::ReadAllText("/proc/$Id/stat") }
    catch [IO.IOException] { return }
    $end = $stat.LastIndexOf(') ')
    if ($end -lt 0) { throw "Invalid stat record for PID $Id" }
    $fields = $stat.Substring($end + 2).Split(' ')
    return @{ Start = $fields[19]; State = $fields[0]; Group = $fields[2]; Session = $fields[3] }
}

function Get-Survivors($Tracked) {
    foreach ($member in $Tracked.Values) {
        $current = Get-Stamp $member.Id
        if ($current.Start -ceq $member.Start -and $current.State -cnotin 'Z','X') { $member.Id }
    }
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
    try { Invoke-Child @parameters } catch { @{ Failure = $_.Exception.Message } }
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
    try {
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
                    if ([IO.File]::ReadAllText($path).Trim() -notmatch '^(\d+)\|(\d+)$') { throw "Invalid identity marker $marker" }
                    $idValue = [int]$Matches[1]
                    $start = $Matches[2]
                    $stamp = Get-Stamp $idValue
                    if ($stamp.Start -ceq $start -and $stamp.State -cnotin 'Z','X') {
                        $tracked[$marker] = @{ Id = $idValue; Start = $start; Group = $stamp.Group; Session = $stamp.Session }
                    }
                }
                Start-Sleep -Milliseconds 15
            }
            if ($tracked.Count -ne $markers.Count) {
                $missing = $markers | Where-Object { -not $tracked.ContainsKey($_) }
                throw "$Name did not observe the expected live processes: $($missing -join ', ')"
            }
            $group = $tracked[$Name].Group
            if ($group -ceq (Get-Stamp $PID).Group -or
                @($tracked.Values | Where-Object { $_.Group -cne $group -or $_.Session -cne $group }).Count -ne 0) {
                throw "$Name did not start processes in one owned session and group."
            }
            # Compare pipe identities. A shell may reuse descriptor 3 for its script.
            $controlPipe = [IO.FileInfo]::new("/proc/$group/fd/3").LinkTarget
            if ($controlPipe -notmatch '^pipe:\[\d+\]$') { throw "$Name could not identify the supervisor control pipe." }
            foreach ($member in $tracked.Values) {
                foreach ($descriptor in [IO.Directory]::EnumerateFileSystemEntries("/proc/$($member.Id)/fd")) {
                    if ([IO.FileInfo]::new($descriptor).LinkTarget -ceq $controlPipe) {
                        throw "$Name workload inherited the supervisor control pipe."
                    }
                }
            }
            # Check the supervisor's actual scratch path, without scanning other invocations.
            $argvBytes = [IO.File]::ReadAllBytes("/proc/$group/cmdline")
            $paths = @([Text.Encoding]::UTF8.GetString($argvBytes).Split([char]0) -cmatch '^/tmp/team21-pg-process-[a-f0-9]{32}$')
            if ($paths.Count -ne 1) { throw "$Name could not identify the supervisor scratch directory." }
            $scratch = $paths[0]
        }
        if ($release) {
            [IO.File]::WriteAllText((Join-Path $root "$Name-release"), '')
        }
        if ($Cancel) { $instance.Stop() }
        if (-not $async.AsyncWaitHandle.WaitOne(15000)) { throw "$Name exceeded the lifecycle budget." }
        $results = @()
        try { $results = @($instance.EndInvoke($async)) }
        catch [Management.Automation.PipelineStoppedException] { if (-not $Cancel) { throw } }

        # Compare recorded process identities before disposing the runspace or the test container.
        $survivors = @(Get-Survivors $tracked)
        "Observed $Name before teardown. owned=$($tracked.Count), survivors=$($survivors.Count), controlAlive=$(-not $control.HasExited), elapsedMs=$([int]$clock.Elapsed.TotalMilliseconds)"
        if ($survivors.Count -ne 0 -or $control.HasExited) { throw "$Name failed process verification. $($results[0].Failure)" }
        if ($scratch -and [IO.Directory]::Exists($scratch)) { throw "$Name left its supervisor scratch directory." }
        if ($release -and -not [IO.File]::Exists((Join-Path $root "$Name-exiting"))) {
            throw "$Name parent did not reach its normal exit after readiness release."
        }
        if ($Cancel) {
            if ($instance.InvocationStateInfo.State -ne 'Stopped') { throw 'Cancellation was not observed.' }
        } elseif ($Failure) {
            if ($results.Count -ne 1 -or $results[0].Failure -notlike $Failure) { throw "$Name returned $($results[0].Failure)" }
        } elseif ($results.Count -ne 1 -or $results[0].ExitCode -ne $Exit -or
            ($Kind -eq 'success' -and $results[0].Output -cne "child-value|$argument|$payload")) {
            throw "$Name returned an unexpected status or payload. $($results[0].Failure)"
        }
        "PASS $Name"
    } finally {
        # Release only this probe's fixture processes, and only after observing the runner's result.
        [IO.File]::WriteAllText($stop, '')
        try {
            if ($instance.InvocationStateInfo.State -eq 'Running') { $instance.Stop() }
        } finally { $instance.Dispose() }
        $teardown = [Diagnostics.Stopwatch]::StartNew()
        while (@(Get-Survivors $tracked).Count -ne 0) {
            if ($teardown.ElapsedMilliseconds -ge 2000) { throw "$Name fixture did not settle after emergency stop." }
            Start-Sleep -Milliseconds 25
        }
    }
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
    if ($result.ExitCode -ne 1 -or [IO.File]::Exists($marker) -or
        $result.Output -notlike '*effective Docker endpoint must be a supported local socket*') {
        throw "Startup endpoint gate failed. $($result.Output) $($result.Failure)"
    }
    'PASS runner startup rejects a TCP Docker endpoint before invoking Docker or .NET'
}

$control = $null
$saved = [Environment]::GetEnvironmentVariable('TEAM21_D1_MARKER')
try {
    [IO.File]::WriteAllText($workload, $source.Replace([string][char]13, ''))
    $controlInfo = [Diagnostics.ProcessStartInfo]::new('/bin/sh')
    $controlInfo.UseShellExecute = $false
    $controlInfo.RedirectStandardInput = $true
    $controlInfo.ArgumentList.Add('-c')
    $controlInfo.ArgumentList.Add('IFS= read -r ignored || :')
    $control = [Diagnostics.Process]::Start($controlInfo)
    [Environment]::SetEnvironmentVariable('TEAM21_D1_MARKER', 'caller-value')
    "PowerShell $($PSVersionTable.PSVersion); Linux $(uname -r)"
    Invoke-Probe -Name 'success-argv-stdin-environment' -Kind success -Exit 0
    Invoke-Probe -Name 'nonzero' -Kind nonzero -Exit 23
    Invoke-Probe -Name 'orphan-stdout' -Kind orphan -Pipe stdout -Descendants 'child' -Failure '*output streams open*'
    Invoke-Probe -Name 'orphan-stderr' -Kind orphan -Pipe stderr -Descendants 'child' -Failure '*output streams open*'
    Invoke-Probe -Name 'nested-descendants' -Kind tree -Descendants @('child','child-child') -Failure '*output streams open*'
    Invoke-Probe -Name 'timeout' -Kind timeout -Descendants 'child' -Deadline 2 -Failure '*timed out after 2 seconds*'
    Invoke-Probe -Name 'cancellation' -Kind timeout -Descendants 'child' -Cancel
    Test-StartupEndpointGate
    if ([Environment]::GetEnvironmentVariable('TEAM21_D1_MARKER') -cne 'caller-value') { throw 'Caller environment changed.' }
    'PASS caller environment preserved'
} finally {
    [Environment]::SetEnvironmentVariable('TEAM21_D1_MARKER', $saved)
    if ($control) {
        $control.StandardInput.Close()
        if (-not $control.WaitForExit(5000)) { throw 'Control process did not exit after its stdin closed.' }
        $control.Dispose()
    }
    if ((Get-Item -LiteralPath $root).FullName -ceq $root) { [IO.Directory]::Delete($root, $true) }
}
