#Requires -Version 7.4
# Run with pwsh -STA on Windows. Pass -Baseline to check against v1.5 or later.
param(
    [string]$Dll = (Join-Path $PSScriptRoot '../release/StatsOSD.dll'),
    [string]$Baseline,
    [switch]$EmitTextHashes
)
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
function Get-Frame($Control, $Style, [double]$Scale, [switch]$CompareOnly) {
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
    if (!$CompareOnly) {
        Assert-True ([Array]::FindIndex($pixels, [Predicate[byte]]{param($b) $b -gt 0}) -ge 0) 'Empty reading'
    }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pixels))
}

$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$reserve = [StatsOSD.OutlinedText].GetMethod('ReserveReadingSpace', $flags)
# Use a separate STA process for the old assembly. Comparing both builds on
# this system avoids checking machine-specific font rasterization into Git.
if ($Baseline -or $EmitTextHashes) {
    if (!$EmitTextHashes) {
        $reference = @(& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -STA -File $PSCommandPath -Dll $Baseline -EmitTextHashes)
        Assert-True ($LASTEXITCODE -eq 0 -and $reference.Count -gt 0) 'Could not render the baseline'
    }
    $index = 0
    foreach ($family in 'Consolas','Segoe UI','Microsoft YaHei UI') {
        foreach ($scale in 1, 1.25, 1.5, 1.75, 2) {
            foreach ($size in 10, 12, 13.6, 16, 21) {
                foreach ($bold in $false, $true) {
                    $reader = [StatsOSD.OutlinedText]::new()
                    $reader.FontName = $family
                    $reader.FontSize = $size
                    $reader.SmallScale = 0.78
                    $reader.Alignment = 'Right'
                    $reader.FontWeight = if ($bold) { [Windows.FontWeights]::Bold } else { [Windows.FontWeights]::Normal }
                    $reader.StrokeThickness = if ($bold) { 1.5 } else { 2 }
                    $reader.StrokeBrush = [Windows.Media.Brushes]::Black
                    $reserve.Invoke($reader, @('88888', '°C'))
                    foreach ($n in '0','5','8','17','23','58','99','100','510','70','1200','3456','99999','--','5.2','15.4/32','9','58','85','17','0') {
                        $reader.Text = $n
                        $reader.Suffix = if ($n -eq '--') { '' } else { '°C' }
                        $reader.TextBrush = if ($n -eq '85') { [Windows.Media.Brushes]::Orange } else { [Windows.Media.Brushes]::White }
                        $hash = Get-Frame $reader @{} $scale -CompareOnly
                        if ($EmitTextHashes) { Write-Output $hash }
                        else { Assert-True ($reference[$index] -eq $hash) "Outline changed: $family $scale $size bold=$bold text=$n" }
                        $index++
                    }
                }
            }
        }
    }
    if ($EmitTextHashes) { return }
    Assert-True ($index -eq $reference.Count) 'Inconsistent number of baseline frames'
    Write-Output "PASS $index outlines match the reference build pixel-for-pixel"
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

# Refresh the same fixed-width reader repeatedly. The last frames recombine digits
# captured in different runs, change threshold colors and then return to the first value.
$cachedFrames = 0
foreach ($family in 'Consolas', 'Segoe UI') {
    foreach ($scale in 1, 1.25, 1.5, 1.75, 2) {
        foreach ($bold in $false, $true) {
            $reader = [StatsOSD.OutlinedText]::new()
            $reserve.Invoke($reader, @('888.8/888.8', 'GB'))
            foreach ($n in '9', '18', '28', '19', '29', '100', '987', '187', '187.8/256', '87.8/256', '--', '29', '9') {
                $style = @{
                    Text = $n; Suffix = $(if ($n -eq '--') { '' } else { 'GB' })
                    FontName = $family; FontSize = 14.4; SmallScale = 0.78; Alignment = 'Right'
                    FontWeight = $(if ($bold) { [Windows.FontWeights]::Bold } else { [Windows.FontWeights]::Normal })
                    StrokeBrush = [Windows.Media.Brushes]::Black; StrokeThickness = 1.6
                    TextBrush = $(if ($cachedFrames % 3) { [Windows.Media.Brushes]::White } else { [Windows.Media.Brushes]::OrangeRed })
                }
                $fresh = [StatsOSD.OutlinedText]::new()
                $reserve.Invoke($fresh, @('888.8/888.8', 'GB'))
                $actual = Get-Frame $reader $style $scale
                $expected = Get-Frame $fresh $style $scale
                Assert-True ($actual -eq $expected) "Incorrect cached outline: $family $scale $bold $n"
                $cachedFrames++
            }
        }
    }
}
Write-Output "PASS $cachedFrames fixed-width frames with changing values and foreground brushes"

$osd = [StatsOSD.OverlayWindow]::new()
$hostPanel = [Windows.Controls.StackPanel]::new()
$hostPanel.Orientation = 'Horizontal'
$cfg = [StatsOSD.Settings]::new()
$cfg.LayoutPreset = 'standard'
$cfg.Metrics = [StatsOSD.Metrics]::DefaultSelection()
$osd.ApplyConfig($cfg)
$osd.SetModels('Test CPU', 'Test GPU', 'Test MEM')
$tableType = $product.GetType('StatsOSD.TaskbarTable', $true)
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
    # On a vertical taskbar, used memory and total capacity occupy two rows.
    # The unused row must keep its space without displaying a second placeholder.
    $hostPanel.Orientation = 'Vertical'
    $tableType.GetMethod('SetVertical', $flags).Invoke($table, @($true))
    $sizes = foreach ($total in @(32, $null, [double]::NaN, 0, 32)) {
        $sample.MemTotalGb = $total
        $tableType.GetMethod('Update', $flags).Invoke($table, @($sample))
        $hostPanel.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
        $hostPanel.Arrange([Windows.Rect]::new($hostPanel.DesiredSize))
        $memory = Get-Readings $hostPanel | Where-Object Tag -eq 'mem.used'
        $capacity = Get-Readings $hostPanel | Where-Object Tag -eq 'mem.total'
        if ($total -eq 32) {
            Assert-True ($capacity.Visibility -eq 'Visible' -and $capacity.Text -eq '32' -and $memory.Suffix.Trim() -eq '/') 'Total memory did not recover'
        } else {
            Assert-True ($capacity.Visibility -eq 'Hidden' -and $memory.Suffix.Trim() -eq 'GB') 'Missing memory total left a second placeholder'
        }
        $hostPanel.DesiredSize
    }
    Assert-True (@($sizes | Select-Object -Unique).Count -eq 1) 'Vertical memory changed size on missing total'
    $hostPanel.Orientation = 'Horizontal'
    $tableType.GetMethod('SetVertical', $flags).Invoke($table, @($false))
    Write-Output 'PASS vertical memory, missing and restored capacity'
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
    $limit = [Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity)
    $stripType = $product.GetType('StatsOSD.CompactStrip', $true)
    $strip = $stripType.GetConstructors($flags)[0].Invoke(@())
    foreach ($selection in @(
        ,@('cpu.temp','gpu.temp','mem.percent')
        ,@('cpu.load','gpu.clock','gpu.vram')
        ,@('gpu.fan','gpu.hotspot','mem.used')
    )) {
        $cfg.CompactMetrics = $selection
        $stripType.GetMethod('Configure', $flags).Invoke($strip, @($osd))
        foreach ($vertical in $false, $true) {
            $stripType.GetMethod('SetVertical', $flags).Invoke($strip, @($vertical))
            $sizes = foreach ($n in @(9, 99, 100, 9999, $null, 9)) {
                $sample.CpuTemp = $sample.GpuTemp = $sample.MemPercent = $n
                $sample.CpuLoad = $sample.GpuClock = $sample.GpuVram = $n
                $sample.GpuFan = $sample.GpuHotspot = $sample.MemUsedGb = $n
                $stripType.GetMethod('Update', $flags).Invoke($strip, @($sample))
                $strip.Measure($limit)
                $strip.Arrange([Windows.Rect]::new($strip.DesiredSize))
                $strip.UpdateLayout()
                $readings = @(Get-Readings $strip | Where-Object Tag)
                $expected = if ($null -eq $n) { '--' } else { [string]$n }
                Assert-True ($readings.Count -eq 3 -and ($readings.Tag -join ',') -eq ($selection -join ',')) 'Compact metric order'
                Assert-True (@($readings | Where-Object Text -ne $expected).Count -eq 0) 'Stale compact slot'
                $strip.DesiredSize
            }
            Assert-True (@($sizes | Select-Object -Unique).Count -eq 1) "Compact size changed: $selection vertical=$vertical"
        }
    }
    foreach ($layout in 'mini', 'standard', 'detailed') {
        foreach ($horizontal in $true, $false) {
            $cfg.LayoutPreset = $layout
            $cfg.HorizontalGroups = $horizontal
            $osd.ApplyConfig($cfg)
            $sizes = foreach ($n in @(9, 99, 100, $null, 9)) {
                $sample.CpuTemp = $sample.GpuTemp = $sample.CpuPower = $sample.GpuPower = $n
                $sample.CpuLoad = $sample.GpuLoad = $sample.MemUsedGb = $n
                $osd.Update($sample)
                $rows.Measure($limit)
                $rows.Arrange([Windows.Rect]::new($rows.DesiredSize))
                $rows.UpdateLayout()
                $rows.DesiredSize
            }
            Assert-True (@($sizes | Select-Object -Unique).Count -eq 1) "Desktop size changed: $layout horizontal=$horizontal"
        }
    }
    Write-Output 'PASS fixed compact and desktop layouts in both orientations with missing values'
    Write-Output 'PASS live taskbar readings, fixed width, hidden settings and first desktop snapshot'
}
finally {
    $table.Dispose()
    $osd.Close()
    if ([IO.File]::Exists($snapshot)) { [IO.File]::Delete($snapshot) }
}
