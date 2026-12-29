#Requires -Version 7.4
# Run each build in a separate process so assemblies, typefaces and caches cannot mix.
param(
    [string]$Dll = (Join-Path $PSScriptRoot '../release/StatsOSD.dll'),
    [string]$Baseline,
    [string]$DotNet = 'dotnet',
    [string]$RuntimeHost = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$testRoot = [IO.Path]::GetFullPath((Join-Path $root 'bin/render-qa'))
foreach ($source in $Baseline, $Dll) {
    if (!$source) { continue }
    $assemblyDir = Split-Path -Parent (Resolve-Path -LiteralPath $source).Path
    $id = [guid]::NewGuid().ToString('N')
    $fixture = (New-Item -ItemType Directory -Force (Join-Path $testRoot $id)).FullName
    $project = Join-Path $fixture 'Measure.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>
    <PlatformTarget>x64</PlatformTarget>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="StatsOSD" HintPath="$(AssemblyDir)/StatsOSD.dll" />
    <Reference Include="LibreHardwareMonitorLib" HintPath="$(AssemblyDir)/LibreHardwareMonitorLib.dll" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'RenderingProbe.cs.in') -Destination (Join-Path $fixture 'RenderingProbe.cs')
    & $DotNet build $project -c Release --nologo -v:q "-p:AssemblyDir=$assemblyDir" -p:NuGetAudit=false -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "Unable to build the rendering probe at $fixture" }
    & $RuntimeHost (Join-Path $fixture 'bin/Release/net8.0-windows/Measure.dll')
    if ($LASTEXITCODE) { throw "Rendering probe failed at $fixture" }
    if ((Resolve-Path -LiteralPath $fixture).Path -eq (Join-Path $testRoot $id)) {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
