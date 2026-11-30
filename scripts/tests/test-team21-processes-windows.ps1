#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or $PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'This probe requires Windows PowerShell 5.1 to compile its console fixture.'
}
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runner = Join-Path $repository 'scripts/test-team21-postgres.ps1'
$temp = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) "team21-win-probe-$([Guid]::NewGuid().ToString('N'))"))
$null = New-Item -ItemType Directory -Path $temp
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

function Get-PinnedProcess([string]$Marker) {
    $path = Join-Path $temp $Marker
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    if ((Get-Content -LiteralPath $path -Raw) -notmatch '^(\d+)\|(\d+)$') { throw "Invalid identity marker $Marker" }
    $id = [int]$Matches[1]
    $start = [long]$Matches[2]
    $process = Get-Process -Id $id -ErrorAction SilentlyContinue
    if (-not $process) { return $null }
    try {
        $null = $process.Handle
        if ($process.StartTime.ToUniversalTime().ToFileTimeUtc() -eq $start -and $process.Path -ceq $exe) {
            return $process
        }
    } catch { }
    $process.Dispose()
    return $null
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
    try { Invoke-Child @parameters } catch { @{ Failure = $_.Exception.Message } }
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
    try {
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
                    if (-not $owned.ContainsKey($marker)) {
                        $process = Get-PinnedProcess $marker
                        if ($process) { $owned[$marker] = $process }
                    }
                }
                Start-Sleep -Milliseconds 15
            }
            if ($owned.Count -ne $markers.Count) {
                $missing = $markers | Where-Object { -not $owned.ContainsKey($_) }
                throw "$Name could not pin the expected processes: $($missing -join ', ')"
            }
        }
        if ($release) {
            if ($owned[$Name].WaitForExit(0)) { throw "$Name parent exited before the readiness release." }
            $null = $release.Set()
        }
        if ($Cancel) { $hostRunspace.Stop() }
        if (-not $pending.AsyncWaitHandle.WaitOne(15000)) { throw "$Name exceeded the verification bound." }
        $result = @()
        try { $result = @($hostRunspace.EndInvoke($pending)) }
        catch [Management.Automation.PipelineStoppedException] { if (-not $Cancel) { throw } }

        # Measure the exact pinned handles before any emergency cleanup.
        $survivors = @($owned.Keys | Where-Object { -not $owned[$_].WaitForExit(0) })
        "Observed $Name before teardown. owned=$($owned.Count), survivors=$($survivors.Count), controlAlive=$(-not $control.WaitForExit(0)), elapsedMs=$([int]$clock.Elapsed.TotalMilliseconds)"
        if ($survivors.Count -gt 0 -or $control.WaitForExit(0)) {
            throw "$Name failed process ownership verification. Active markers $($survivors -join ', '). Result $($result[0].Failure)"
        }
        if ($release -and $owned[$Name].ExitCode -ne 0) { throw "$Name parent did not exit normally after readiness release." }
        if ($Cancel) {
            if ($hostRunspace.InvocationStateInfo.State -ne 'Stopped') { throw "$Name was not cancelled." }
        } elseif ($ExpectedFailure) {
            if ($result.Count -ne 1 -or $result[0].Failure -notlike $ExpectedFailure) { throw "$Name had an unexpected failure result." }
        } elseif ($result.Count -ne 1 -or $result[0].ExitCode -ne $ExpectedExit -or
            ($Mode -eq 'success' -and $result[0].Output -cne "child-value|$argument|$payload")) {
            throw "$Name returned an unexpected exit code or output."
        }
        "PASS $Name"
    } finally {
        if ($hostRunspace.InvocationStateInfo.State -eq 'Running') { $hostRunspace.Stop() }
        $hostRunspace.Dispose()
        if ($release) { $release.Dispose() }
        # A readiness failure may have left a valid marker we had not reached yet.
        foreach ($marker in $markers) {
            if (-not $owned.ContainsKey($marker)) {
                $process = Get-PinnedProcess $marker
                if ($process) { $owned[$marker] = $process }
            }
        }
        foreach ($process in $owned.Values) {
            try {
                if (-not $process.WaitForExit(0)) { $process.Kill(); $null = $process.WaitForExit(5000) }
            } finally { $process.Dispose() }
        }
    }
}

$control = $null
$saved = [Environment]::GetEnvironmentVariable('TEAM21_C1_MARKER')
try {
    Add-Type -TypeDefinition $source -OutputType ConsoleApplication -OutputAssembly $exe
    $warmup = & $entry $runner $repository $exe @('success', $temp, 'warmup', 'both', 'unused', 'warmup') 8 ''
    if ($warmup.ExitCode -ne 0) { throw "Warmup failed. $($warmup.Failure)" }
    $control = [Diagnostics.Process]::Start((New-ProbeStartInfo "control ""$temp"" control both"))
    $null = $control.Handle
    [Environment]::SetEnvironmentVariable('TEAM21_C1_MARKER', 'caller-value')

    Invoke-Probe -Name 'success' -Mode success -ExpectedExit 0
    Invoke-Probe -Name 'nonzero' -Mode nonzero -ExpectedExit 23
    Invoke-Probe -Name 'orphan-stdout' -Mode orphan -Pipe stdout -Descendants 'child' -ExpectedFailure '*output streams open*'
    Invoke-Probe -Name 'orphan-stderr' -Mode orphan -Pipe stderr -Descendants 'child' -ExpectedFailure '*output streams open*'
    Invoke-Probe -Name 'nested-descendants' -Mode tree -Descendants @('child','child-child') -ExpectedFailure '*output streams open*'
    Invoke-Probe -Name 'direct-timeout' -Mode timeout -Timeout 2 -Descendants 'child' -ExpectedFailure '*timed out after 2 seconds*'
    Invoke-Probe -Name 'cancellation' -Mode timeout -Descendants 'child' -Cancel

    $job = [Team21.Testing.ContainedProcess]::new()
    $member = $null
    try {
        $job.Start((New-ProbeStartInfo "hold ""$temp"" repeat both"))
        for ($attempt = 0; -not $member -and $attempt -lt 100; $attempt++) {
            $member = Get-PinnedProcess 'repeat'
            if (-not $member) { Start-Sleep -Milliseconds 20 }
        }
        if (-not $member -or -not $job.StopAndVerify() -or -not $job.StopAndVerify() -or
            -not $member.WaitForExit(0) -or $control.WaitForExit(0)) { throw 'Repeated cleanup failed.' }
        'PASS repeated cleanup returned verified empty twice'
    } finally {
        $job.Dispose()
        if ($member) { $member.Dispose() }
    }

    "$($control.Id)|$($control.StartTime.ToUniversalTime().ToFileTimeUtc() - 1)" |
        Set-Content -NoNewline -LiteralPath (Join-Path $temp 'mismatched-identity')
    if ((Get-PinnedProcess 'mismatched-identity') -or $control.WaitForExit(0)) { throw 'Mismatched identity was accepted.' }
    'PASS synthetic PID reuse and ownership mismatch rejected without touching control'
    if ([Environment]::GetEnvironmentVariable('TEAM21_C1_MARKER') -cne 'caller-value') { throw 'Caller environment changed.' }
    'PASS caller environment preserved'
} finally {
    [Environment]::SetEnvironmentVariable('TEAM21_C1_MARKER', $saved)
    if ($control) {
        try { if (-not $control.WaitForExit(0)) { $control.Kill(); $null = $control.WaitForExit(5000) } }
        finally { $control.Dispose() }
    }
    if ((Get-Item -LiteralPath $temp).FullName -ceq $temp) { [IO.Directory]::Delete($temp, $true) }
}
