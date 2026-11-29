#Requires -Version 7.4
# Interactive Windows desktop test. Briefly opens its own test window in the taskbar.
# Run from a fresh PowerShell 7 process with -STA.
param([string]$Dll = (Join-Path $PSScriptRoot '../release/StatsOSD.dll'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName UIAutomationClient
$product = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Dll).Path)
$type = $product.GetType('StatsOSD.TaskbarChangeMonitor', $true)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$taskbar = $product.GetType('StatsOSD.TaskbarLayout', $true).GetMethod('CurrentTaskbar').Invoke($null, $null)
if ($taskbar -eq [IntPtr]::Zero) { throw 'This test needs a visible Explorer taskbar.' }

# UI Automation delivers events on a background thread without a PowerShell runspace.
Add-Type -TypeDefinition @'
using System;
using System.Threading;
public sealed class TaskbarEventCount
{
    private int count;
    public int Count => Volatile.Read(ref count);
    public Action Callback => () => Interlocked.Increment(ref count);
}
'@
$events = [TaskbarEventCount]::new()
$monitor = $type.GetConstructors($flags)[0].Invoke(@($events.Callback))
$watch = $type.GetMethod('Watch', $flags)
$watching = $type.GetProperty('IsWatching', $flags)

function Wait-Until([scriptblock]$Condition, [string]$Failure) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $Condition)) {
        if ($timer.Elapsed.TotalSeconds -gt 5) { throw $Failure }
        [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke(
            [Action]{}, [Windows.Threading.DispatcherPriority]::Background)
        Start-Sleep -Milliseconds 50
    }
}

$probe = [Windows.Window]::new()
$probe.Title = 'StatsOSD taskbar event test'
$probe.ShowInTaskbar = $true
$probe.ShowActivated = $false
$probe.Width = 210
$probe.Height = 60
try {
    $watch.Invoke($monitor, @($taskbar))
    Wait-Until { $watching.GetValue($monitor) } 'Explorer event subscription failed'
    for ($i = 0; $i -lt 8; $i++) {
        $watch.Invoke($monitor, @([IntPtr]::Zero))
        $watch.Invoke($monitor, @($taskbar))
        Wait-Until { $watching.GetValue($monitor) } 'Lost the subscription after re-enabling the same taskbar'
    }
    Start-Sleep -Milliseconds 400
    $before = $events.Count
    $probe.Show()
    Wait-Until { $events.Count -gt $before } 'No invalidation after showing a taskbar button'
    Start-Sleep -Milliseconds 600
    $before = $events.Count
    $probe.Hide()
    Wait-Until { $events.Count -gt $before } 'No invalidation after hiding a taskbar button'
    $monitor.Dispose()
    if ($watching.GetValue($monitor)) { throw 'Subscription remained active after disposal' }
    Write-Output 'PASS taskbar invalidation on show/hide, repeated disable/enable and disposal'
}
finally {
    $probe.Close()
    $monitor.Dispose()
}
