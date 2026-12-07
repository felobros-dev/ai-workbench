[CmdletBinding()]
param(
    [ValidatePattern('^AIWorkbenchSmoke[A-Za-z0-9]*$')]
    [string]$RootSuffix = 'AIWorkbenchSmoke',
    [ValidatePattern('^[a-zA-Z0-9-]+$')]
    [string]$Label = 'current',
    [switch]$Deploy,
    [string]$VsixPath
)

# Opt-in integration test. Only a separate experimental profile is used.
# Never pass an empty suffix or attach to an existing user instance.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$installations = & $vswhere -latest -prerelease -products '*' -version '[18.0,19.0)' -format json | ConvertFrom-Json
if (-not $installations) { throw 'Visual Studio 2026 not found.' }
$installation = @($installations)[0]
$devenv = Join-Path $installation.installationPath 'Common7\IDE\devenv.exe'
$msbuild = Join-Path $installation.installationPath 'MSBuild\Current\Bin\MSBuild.exe'
$artifacts = Join-Path $repo 'artifacts'
[IO.Directory]::CreateDirectory($artifacts) | Out-Null
$activityLog = Join-Path $artifacts "ide-smoke-$Label.xml"

if ($Deploy) {
    if (-not $VsixPath) {
        & $msbuild (Join-Path $repo 'AI Workbench.sln') /t:Build /p:Configuration=Release /p:DeployExtension=false /v:minimal /nologo
        if ($LASTEXITCODE -ne 0) { throw 'VSIX build failed.' }
        $VsixPath = Join-Path $repo 'src\AI Workbench\bin\Release\net48\AIWorkbench.vsix'
    }
    $VsixPath = (Resolve-Path -LiteralPath $VsixPath).Path
    $installer = Join-Path $installation.installationPath 'Common7\IDE\VSIXInstaller.exe'
    $installerLog = "AIWorkbenchSmoke-$Label-install.log"
    $installerArguments = '/quiet /rootSuffix:{0} /instanceIds:{1} /logFile:{2} "{3}"' -f $RootSuffix, $installation.instanceId, $installerLog, $VsixPath
    Write-Host "Installing VSIX only in $RootSuffix via VSIXInstaller."
    $install = Start-Process -FilePath $installer -ArgumentList $installerArguments -WindowStyle Hidden -PassThru
    try {
        $installDeadline = [DateTime]::UtcNow.AddSeconds(120)
        while (-not $install.WaitForExit(1000) -and [DateTime]::UtcNow -lt $installDeadline) { }
        if (-not $install.HasExited) { throw 'Experimental VSIX installer timed out. No user processes will be terminated.' }
        if ($install.ExitCode -ne 0) { throw "Experimental VSIX install failed: $($install.ExitCode). Log: $env:TEMP\$installerLog" }
    } finally { $install.Dispose() }
}

# MSBuild development deployment can leave a stale extension cache after a version
# change. Ask the IDE to refresh only the experimental profile, before opening it.
$updateLog = Join-Path $artifacts "ide-smoke-$Label-configuration.xml"
$updateArguments = '/RootSuffix {0} /UpdateConfiguration /NoSplash /Log "{1}"' -f $RootSuffix, $updateLog
$configuration = Start-Process -FilePath $devenv -ArgumentList $updateArguments -WindowStyle Hidden -PassThru
try {
    Write-Host "Refreshing experimental configuration: $RootSuffix."
    $updateDeadline = [DateTime]::UtcNow.AddSeconds(120)
    while (-not $configuration.WaitForExit(1000) -and [DateTime]::UtcNow -lt $updateDeadline) { }
    if (-not $configuration.HasExited) { $configuration.Kill(); throw 'Experimental configuration refresh timed out.' }
    if ($configuration.ExitCode -ne 0) { throw "Experimental configuration refresh failed: $($configuration.ExitCode)" }
} finally { $configuration.Dispose() }

. (Join-Path $PSScriptRoot 'Import-IdeAutomation.ps1')

$instance = $null
$dte = $null
$passed = $false
try {
    $launchArguments = '/RootSuffix {0} /ResetSettings General /NoSplash /Log "{1}"' -f $RootSuffix, $activityLog
    $instance = Start-Process -FilePath $devenv -ArgumentList $launchArguments -WindowStyle Hidden -PassThru
    Write-Host "Started isolated VS PID $($instance.Id), profile $RootSuffix. No solution or account is opened."
    $deadline = [DateTime]::UtcNow.AddSeconds(180)
    while ([DateTime]::UtcNow -lt $deadline -and -not $instance.HasExited) {
        $dte = [WorkbenchIdeSmokeRot]::Find($instance.Id)
        if ($null -ne $dte) {
            try { $null = $dte.Commands.Count; break } catch { $dte = $null }
        }
        Start-Sleep -Milliseconds 1000
    }
    if ($null -eq $dte) { throw "VS automation unavailable (exited=$($instance.HasExited)). Inspect $activityLog." }
    Write-Host "Connected to isolated VS $($dte.Version); $($dte.Commands.Count) commands."
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    $command = $null
    $commandError = ''
    while ([DateTime]::UtcNow -lt $deadline) {
        try { $command = $dte.Commands.Item('{f01358c3-76da-4825-8c99-6fb57d69e765}', 0x0100); if ($null -ne $command) { break } } catch { $commandError = $_.Exception.Message }
        Start-Sleep -Milliseconds 1000
    }
    if ($null -eq $command) {
        $dte.Commands | Where-Object { $_.Name -match 'AIWorkbench' -or $_.Guid -match 'f01358c3' } | Select-Object Name,Guid,ID | Format-List
        throw "AIWorkbench command GUID/ID is NOT registered in the actual IDE. $commandError"
    }
    Write-Host "Registered command: $($command.Name)"
    if ([string]::IsNullOrWhiteSpace($command.Name)) { throw 'AIWorkbench command is registered WITHOUT a canonical name (0.2.0 regression).' }
    if ($command.Name -ne 'View.AIWorkbench') { throw "Unexpected canonical command name: $($command.Name)" }
    $dte.ExecuteCommand($command.Name)
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    $windowVisible = $false
    $windowError = ''
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $windowVisible = [WorkbenchIdeSmokeRot]::WorkbenchVisible($dte)
            if ($windowVisible) { break }
        } catch { $windowError = $_.Exception.Message }
        Start-Sleep -Milliseconds 1000
    }
    if (-not $windowVisible) {
        try { [WorkbenchIdeSmokeRot]::WindowReport($dte) | ForEach-Object { Write-Host "Window: $_" } } catch { Write-Warning $_.Exception.Message }
        throw "AIWorkbench tool window did not open after executing the command. $windowError"
    }
    Write-Host 'PASS actual IDE: command registered and tool window opened (AIWorkbench).'
    $menuPaths = @([WorkbenchIdeSmokeRot]::WorkbenchMenuPaths($dte))
    $menuPaths | ForEach-Object { Write-Host "AIWorkbench menu: $_" }
    if ($menuPaths.Count -lt 2) { throw 'Expected AIWorkbench entries in both Other Windows and Tools menus.' }
    Write-Host 'PASS actual IDE: both AIWorkbench menu entries are visible and enabled.'
    $passed = $true
} finally {
    if ($null -ne $dte) { try { $dte.Quit() } catch { Write-Warning 'Could not close test instance via DTE.' } }
    if ($null -ne $instance) {
        if ($instance.HasExited) { Write-Host "Isolated VS exit code: $($instance.ExitCode)" }
        if (-not $instance.WaitForExit(15000)) {
            # Only the exact process created by this test; never another devenv.
            Write-Warning "Stopping only the isolated test PID $($instance.Id)."
            $instance.Kill()
            $instance.WaitForExit(5000) | Out-Null
        }
        $instance.Dispose()
    }
    Write-Host "Activity log: $activityLog"
    Write-Host "Experimental profile retained: $RootSuffix. Normal profile was not installed/uninstalled."
}
if (-not $passed) { exit 1 }
