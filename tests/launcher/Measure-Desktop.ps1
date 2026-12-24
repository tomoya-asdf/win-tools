# No private COM operations. Compare process + ping round trip to a warm ping.
param([string]$Launcher = '.\bin\WinTools.Launcher.exe', [ValidateRange(5,1000)][int]$Count = 30)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Launcher).ProviderPath
function Start-DesktopProbe([string]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($exe, $Arguments)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    return [Diagnostics.Process]::Start($info)
}
function Read-DesktopProbe($Process, [string]$Expected) {
    $read = $Process.StandardOutput.ReadLineAsync()
    if (!$read.Wait(5000) -or $read.Result -ne $Expected) { throw 'Unexpected ping reply or timeout' }
}
function Close-DesktopProbe($Process) {
    try {
        $Process.StandardInput.Close()
        if (!$Process.WaitForExit(1000)) { $Process.Kill(); throw 'Worker did not exit on EOF' }
        if ($Process.ExitCode -ne 0) { throw "Exit code $($Process.ExitCode)" }
    } finally { $Process.Dispose() }
}
foreach ($mode in 'one-shot','resident') {
    $child = $null
    try {
        if ($mode -eq 'resident') { $child = Start-DesktopProbe '--desktop-host' }
        $times = for ($i=0; $i -le $Count; $i++) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            if ($mode -eq 'resident') {
                $child.StandardInput.WriteLine('["test-ping"]')
                $child.StandardInput.Flush()
                Read-DesktopProbe $child '0 true'
            } else {
                $single = Start-DesktopProbe '--desktop-helper test-ping'
                try { Read-DesktopProbe $single 'true' } finally { Close-DesktopProbe $single }
            }
            $watch.Stop()
            if ($i -gt 0) { $watch.Elapsed.TotalMilliseconds }
        }
        $values = @($times | Sort-Object)
        [pscustomobject]@{
            Mode = $mode
            Samples = $Count
            MedianMs = ($values[[math]::Floor(($Count-1)/2)] + $values[[math]::Floor($Count/2)]) / 2
            P95Ms = $values[[math]::Ceiling(0.95*$Count)-1]
        }
    } finally { if ($null -ne $child) { Close-DesktopProbe $child } }
}
