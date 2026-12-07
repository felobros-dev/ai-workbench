[CmdletBinding()]
param(
    [switch]$NoRestore,
    [switch]$ProtocolSmoke,
    [string]$VisualStudioPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = $PSScriptRoot

function Assert-ExitCode([string]$Step) {
    if ($LASTEXITCODE -ne 0) { throw "$Step failed (exit $LASTEXITCODE)." }
}

if (-not $VisualStudioPath) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'vswhere not found. Specify -VisualStudioPath.' }
    $VisualStudioPath = & $vswhere -latest -prerelease -products '*' -version '[18.0,19.0)' -property installationPath
    if (-not $VisualStudioPath) { throw 'Visual Studio 2026 not found.' }
}
$msbuild = Join-Path $VisualStudioPath 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild)) { throw "MSBuild not found: $msbuild" }
$buildArgs = @('/t:Build', '/p:Configuration=Release', '/v:minimal', '/nologo')
if (-not $NoRestore) { $buildArgs += '/restore' }

Push-Location $projectRoot
try {
    & $msbuild 'AI Workbench.sln' @buildArgs
    Assert-ExitCode 'VSIX build'
    $testArgs = @('run', '--project', 'tests\AIWorkbench.Tests', '-c', 'Release')
    if ($NoRestore) { $testArgs += '--no-restore' }
    if ($ProtocolSmoke) { $testArgs += @('--', '--smoke') }
    & dotnet @testArgs
    Assert-ExitCode 'Core/protocol tests'
    & $msbuild 'tests\AIWorkbench.UiSmoke\AIWorkbench.UiSmoke.csproj' @buildArgs
    Assert-ExitCode 'UI smoke build'
    & '.\tests\AIWorkbench.UiSmoke\bin\Release\net48\AIWorkbench.UiSmoke.exe' (Join-Path $VisualStudioPath 'Common7\IDE')
    Assert-ExitCode 'UI smoke'

    $package = Join-Path $projectRoot 'src\AI Workbench\bin\Release\net48\AIWorkbench.vsix'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $names = @($archive.Entries | ForEach-Object { $_.FullName })
        foreach ($required in @('extension.vsixmanifest', 'AIWorkbench.dll', 'AIWorkbench.pkgdef', 'Newtonsoft.Json.dll', 'Microsoft.Terminal.Wpf.dll', 'Microsoft.Terminal.Control.dll', 'THIRD-PARTY-NOTICES.txt', 'LICENSE', 'ThirdPartyNotices/WindowsTerminal-LICENSE.txt', 'ThirdPartyNotices/WindowsTerminal-NOTICE.txt', 'ThirdPartyNotices/Apache-2.0.txt')) {
            if ($names -notcontains $required) { throw "VSIX is missing $required" }
        }
        foreach ($culture in @('it', 'es', 'fr')) {
            if ($names -notcontains "$culture/AIWorkbench.resources.dll") { throw "VSIX is missing $culture translations" }
        }
    } finally { $archive.Dispose() }
    [xml]$project = Get-Content -LiteralPath 'src\AI Workbench\AI Workbench.csproj' -Raw
    $version = $project.Project.PropertyGroup.Version
    $outputDirectory = Join-Path $projectRoot 'artifacts'
    [IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
    $outputPackage = Join-Path $outputDirectory "AIWorkbench-$version.vsix"
    Copy-Item -LiteralPath $package -Destination $outputPackage -Force
    $hash = (Get-FileHash -LiteralPath $outputPackage -Algorithm SHA256).Hash
    "$hash  $([IO.Path]::GetFileName($outputPackage))" | Set-Content -LiteralPath "$outputPackage.sha256" -Encoding ascii
    Write-Host 'PASS: package contents validated.'
    Write-Host "VSIX: $outputPackage"
    Write-Host "SHA256: $hash"
    Write-Host 'No extension was installed; no authenticated inference was performed.'
} finally {
    Pop-Location
}
