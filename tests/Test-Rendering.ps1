#Requires -Version 7.4
# Run with pwsh -STA on Windows. Pass -Dll to test a specific build.
param([string]$Dll = (Join-Path $PSScriptRoot '../release/StatsOSD.dll'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$product = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Dll).Path)

function Assert-True([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

function Get-Readings([Windows.DependencyObject]$Element) {
    if ($Element -is [StatsOSD.OutlinedText]) { ,$Element }
    for ($i = 0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($Element); $i++) {
        Get-Readings ([Windows.Media.VisualTreeHelper]::GetChild($Element, $i))
    }
}

# Compare a reused control against a newly constructed one, in the same font and DPI
# environment. Changes of metrics, layout or appearance must not leave a stale outline.
function Get-Frame($Control, $Style, [double]$Scale) {
    foreach ($key in $Style.Keys) { $Control.$key = $Style[$key] }
    [Windows.Media.VisualTreeHelper]::SetRootDpi($Control, [Windows.DpiScale]::new($Scale, $Scale))
    $Control.InvalidateMeasure()
    $Control.InvalidateVisual()
    $size = [Windows.Size]::new(145, 42)
    $Control.Measure($size)
    $Control.Arrange([Windows.Rect]::new($size))
    $Control.UpdateLayout()
    $width = [int][Math]::Ceiling($size.Width * $Scale)
    $height = [int][Math]::Ceiling($size.Height * $Scale)
    $image = [Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96 * $Scale,
        96 * $Scale, [Windows.Media.PixelFormats]::Pbgra32)
    $image.Render($Control)
    $pixels = [byte[]]::new($width * $height * 4)
    $image.CopyPixels($pixels, $width * 4, 0)
    Assert-True ([Array]::FindIndex($pixels, [Predicate[byte]]{param($b) $b -gt 0}) -ge 0) 'Empty reading'
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pixels))
}

$reused = [StatsOSD.OutlinedText]::new()
$frames = 0
foreach ($scale in 1, 1.75, 1) {
    foreach ($bold in $false, $true) {
        foreach ($stroke in @([Windows.Media.Brushes]::Black, $null, [Windows.Media.Brushes]::DarkRed)) {
            foreach ($n in '9', '100', '--', '58') {
                $style = @{
                    Text = $n; Suffix = $(if ($n -eq '--') { '' } elseif ($n -eq '100') { '%' } else { '°C' })
                    Prefix = $(if ($n -eq '--') { '' } else { 'GPU ' }); FontName = 'Consolas'
                    FontSize = $(if ($bold) { 21 } else { 16 }); SmallScale = 0.78
                    FontWeight = $(if ($bold) { [Windows.FontWeights]::Bold } else { [Windows.FontWeights]::Normal })
                    StrokeBrush = $stroke; StrokeThickness = $(if ($bold) { 1.5 } else { 2 })
                    Alignment = $(if ($n -eq '9') { 'Left' } else { 'Right' })
                    SuffixBrush = $(if ($n -eq '100') { [Windows.Media.Brushes]::Gold } else { [Windows.Media.Brushes]::Gray })
                }
                $actual = Get-Frame $reused $style $scale
                $expected = Get-Frame ([StatsOSD.OutlinedText]::new()) $style $scale
                Assert-True ($actual -eq $expected) "Changed glyph pixels at scale=$scale bold=$bold value=$n"
                $frames++
            }
        }
    }
}
Write-Output "PASS $frames rendered frames match freshly constructed controls"

$osd = [StatsOSD.OverlayWindow]::new()
$hostPanel = [Windows.Controls.StackPanel]::new()
$hostPanel.Orientation = 'Horizontal'
$cfg = [StatsOSD.Settings]::new()
$cfg.LayoutPreset = 'standard'
$cfg.Metrics = [StatsOSD.Metrics]::DefaultSelection()
$osd.ApplyConfig($cfg)
$osd.SetModels('Test CPU', 'Test GPU', 'Test MEM')
$tableType = $product.GetType('StatsOSD.TaskbarTable', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$table = $tableType.GetConstructors($flags)[0].Invoke(@($osd, $hostPanel))
$snapshot = Join-Path ([IO.Path]::GetTempPath()) ("StatsOSD-test-" + [guid]::NewGuid() + '.png')
try {
    $sample = [StatsOSD.Sample]::new()
    $sample.MemUsedGb = 14.4
    $sample.MemTotalGb = 32
    $sizes = foreach ($n in @(9, 99, 100, $null, 9)) {
        $sample.CpuTemp = $sample.GpuTemp = $n
        $sample.CpuPower = $sample.GpuPower = $n
        $sample.CpuLoad = $sample.GpuLoad = $n
        $osd.Update($sample)
        $tableType.GetMethod('Update', $flags).Invoke($table, @($sample))
        $hostPanel.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
        $hostPanel.Arrange([Windows.Rect]::new($hostPanel.DesiredSize))
        $values = @(Get-Readings $hostPanel | Where-Object Tag -eq 'cpu.temp')
        $expected = if ($null -eq $n) { '--' } else { [string]$n }
        Assert-True ($values.Count -eq 1 -and $values[0].Text -eq $expected) 'Stale taskbar reading'
        $hostPanel.DesiredSize
    }
    Assert-True (@($sizes | Select-Object -Unique).Count -eq 1) 'Taskbar size changed with digit count'
    $rows = $osd.FindName('RowsPanel')
    Assert-True ($rows.Children.Count -eq 0) 'Hidden desktop metric groups were built'
    $cfg.TaskbarAppearance.TextBold = $true
    $tableType.GetMethod('ApplySettings', $flags).Invoke($table, @())
    Assert-True ($rows.Children.Count -eq 0) 'Changing taskbar typography built desktop groups'
    $boldValues = @(Get-Readings $hostPanel | Where-Object FontWeight -eq ([Windows.FontWeights]::Bold))
    Assert-True ($boldValues.Count -gt 0) 'Taskbar typography did not update'
    $osd.SaveSnapshot($snapshot)
    Assert-True ((Get-Item -LiteralPath $snapshot).Length -gt 100 -and $rows.Children.Count -eq 3) 'First desktop snapshot missing'
    Assert-True (!$osd.IsVisible -and @(Get-Readings $rows | Where-Object Text -eq '9').Count -gt 0) 'Offscreen snapshot missed the latest readings'
    $desktopValues = @(Get-Readings $rows | Where-Object Text -eq '9')
    Assert-True ($desktopValues.Count -gt 0 -and
        @($desktopValues | Where-Object FontWeight -ne ([Windows.FontWeights]::Normal)).Count -eq 0) 'Taskbar font weight leaked into desktop'
    Write-Output 'PASS live taskbar readings, fixed width, hidden settings and first desktop snapshot'
}
finally {
    $table.Dispose()
    $osd.Close()
    if ([IO.File]::Exists($snapshot)) { [IO.File]::Delete($snapshot) }
}
