#Requires -Version 7.4
# Runs two short-lived demo instances on the interactive Windows desktop.
# Pass -DotNet to use a locally installed .NET 8 SDK.
param([string]$DotNet = 'dotnet', [string]$RuntimeHost = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$id = [guid]::NewGuid().ToString('N')
$fixtureRoot = [IO.Path]::GetFullPath((Join-Path $root 'bin/settings-menu-qa'))
$fixture = (New-Item -ItemType Directory -Force (Join-Path $fixtureRoot $id)).FullName
foreach ($pattern in '*.cs', '*.xaml', 'StatsOSD.csproj', 'app.manifest') {
    Get-ChildItem -LiteralPath $root -Filter $pattern -File | Copy-Item -Destination $fixture
}
foreach ($folder in 'assets', 'libs') {
    Copy-Item -LiteralPath (Join-Path $root $folder) -Destination $fixture -Recurse
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SettingsMenuProbe.cs.in') -Destination (Join-Path $fixture 'SettingsMenuProbe.cs')

# Isolate configuration, single-instance detection and OS startup synchronization.
# Fail before launching either process if an isolation point moves.
function Replace-FixtureText([string]$File, [string]$Before, [string]$After) {
    $path = Join-Path $fixture $File
    $source = [IO.File]::ReadAllText($path)
    if (!$source.Contains($Before)) { throw "Missing test isolation point in $File ($Before)" }
    [IO.File]::WriteAllText($path, $source.Replace($Before, $After))
}
Replace-FixtureText 'Settings.cs' 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)' 'AppContext.BaseDirectory'
Replace-FixtureText 'App.xaml.cs' '"StatsOSD_SingleInstance"' ('"StatsOSD_MenuQA_' + $id + '"')
Replace-FixtureText 'App.xaml.cs' 'if (!toolMode) _ = UpdateSystemMenuAsync(syncStartup: true);' '// Startup synchronization is disabled in the menu test.'

$project = Join-Path $fixture 'StatsOSD.csproj'
& $DotNet build $project --nologo -p:StartupObject=SettingsMenuProbe -p:OutputType=Exe -p:NuGetAudit=false -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw "Could not build isolated menu test. Fixture: $fixture" }
$dll = Join-Path $fixture 'bin/Debug/net8.0-windows/StatsOSD.dll'
foreach ($phase in 'legacy', 'restart') {
    & $RuntimeHost $dll --demo $phase
    if ($LASTEXITCODE) { throw "Menu test failed in $phase. Fixture: $fixture" }
}
if ((Resolve-Path -LiteralPath $fixture).Path -eq (Join-Path $fixtureRoot $id)) {
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
Write-Output 'PASS menus, independent settings, migration, persistence and monitor fallback'
