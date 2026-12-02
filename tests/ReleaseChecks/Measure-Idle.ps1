param(
    [Parameter(Mandatory)]
    [string] $App,
    [ValidateRange(1, 10)]
    [int] $Rounds = 5,
    [ValidateRange(1, 120)]
    [int] $Seconds = 60
)

$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DockIdleCounters
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Size, Faults;
        public UIntPtr PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged,
            PageFile, PeakPageFile, PrivateCommit, PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool Read(nint process, ref Memory memory, uint size);

    public static ulong PrivateWorkingSet(IntPtr process)
    {
        uint size = (uint)Marshal.SizeOf<Memory>();
        var memory = new Memory { Size = size };
        return Read(process, ref memory, size) ? memory.PrivateWorkingSet.ToUInt64() : 0;
    }
}
'@

$appPath = (Resolve-Path -LiteralPath $App).ProviderPath
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$profile = [IO.Path]::GetFullPath((Join-Path $tempRoot ('QingzhouDock-Idle-' + [Guid]::NewGuid().ToString('N'))))
$start = [Diagnostics.ProcessStartInfo]::new($appPath)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
[void]$start.ArgumentList.Add('--isolated-profile')
$start.Environment['QINGZHOU_DOCK_PROFILE_DIRECTORY'] = $profile
$process = [Diagnostics.Process]::Start($start)
$gpuClass = 'Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine'
$gpuKnown = $null -ne (Get-CimClass -ClassName $gpuClass -ErrorAction SilentlyContinue)
$sampleInterval = [Math]::Min(10, $Seconds)

try {
    Start-Sleep -Seconds 5
    if ($process.HasExited) { throw 'The isolated app exited during startup.' }
    $firstCpu = $process.TotalProcessorTime.TotalSeconds
    for ($round = 1; $round -le $Rounds; $round++) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $peakPrivate = 0
        $peakWorkingSet = 0
        $gpuSamples = 0
        $gpuMaximum = 0
        while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
            $remaining = $Seconds - $clock.Elapsed.TotalSeconds
            if ($remaining -gt 0) {
                Start-Sleep -Milliseconds ([Math]::Min($sampleInterval, $remaining) * 1000)
            }
            $process.Refresh()
            if ($process.HasExited) { throw 'The isolated app exited during idle measurement.' }
            $peakPrivate = [Math]::Max($peakPrivate, [DockIdleCounters]::PrivateWorkingSet($process.Handle))
            $peakWorkingSet = [Math]::Max($peakWorkingSet, $process.WorkingSet64)
            if ($gpuKnown) {
                try {
                    $gpu = @(Get-CimInstance -ClassName $gpuClass -Filter ("Name LIKE 'pid_" + $process.Id + "_%'"))
                    $gpuSamples++
                    foreach ($engine in $gpu) {
                        $gpuMaximum = [Math]::Max($gpuMaximum, $engine.UtilizationPercentage)
                    }
                }
                catch { $gpuKnown = $false }
            }
        }

        $lastCpu = $process.TotalProcessorTime.TotalSeconds
        $elapsed = $clock.Elapsed.TotalSeconds
        [pscustomobject] @{
            Round = $round
            Seconds = [Math]::Round($elapsed, 2)
            CpuMachinePercent = [Math]::Round(100 * ($lastCpu - $firstCpu) / ($elapsed * [Environment]::ProcessorCount), 4)
            PeakPrivateWorkingMiB = if ($peakPrivate -gt 0) { [Math]::Round($peakPrivate / 1MB, 2) } else { 'unavailable' }
            PeakWorkingMiB = [Math]::Round($peakWorkingSet / 1MB, 2)
            GpuEngineMaxPercent = if ($gpuSamples -gt 0) { $gpuMaximum } else { 'unavailable' }
            GpuSamples = $gpuSamples
        } | ConvertTo-Json -Compress
        $firstCpu = $lastCpu
    }
}
finally {
    if (-not $process.HasExited) {
        $process.Kill()
        $process.WaitForExit()
    }
    $process.Dispose()
    if ([IO.Path]::GetDirectoryName($profile) -eq $tempRoot -and (Test-Path -LiteralPath $profile)) {
        Remove-Item -LiteralPath $profile -Recurse -Force
    }
}
