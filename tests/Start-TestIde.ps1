[CmdletBinding()]
param([string]$Solution)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$suffix = 'AIWorkbenchDev'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -prerelease -products '*' -version '[18.0,19.0)' -format json | ConvertFrom-Json
if (-not $vs) { throw 'Visual Studio 2026 non trovato.' }
$install = @($vs)[0]
$ide = Join-Path $install.installationPath 'Common7\IDE\devenv.exe'
$msbuild = Join-Path $install.installationPath 'MSBuild\Current\Bin\MSBuild.exe'
$solutionFile = Join-Path $repo 'AI Workbench.sln'
if (!$Solution) { $Solution = $solutionFile }
$Solution = (Resolve-Path -LiteralPath $Solution).Path

$running = Get-CimInstance Win32_Process -Filter "Name='devenv.exe'" | Where-Object {
    $_.CommandLine -match '(?i)/RootSuffix\s+"?AIWorkbenchDev"?(?:\s|$)'
}
if ($running) { throw 'Salva il lavoro e chiudi la finestra AIWorkbenchDev prima di aggiornare la build di prova.' }

& $msbuild $solutionFile /restore /t:Build /p:Configuration=Release /p:DeployExtension=false /v:minimal /nologo
if ($LASTEXITCODE) { throw 'Compilazione del pacchetto di prova fallita.' }
# Register the VSIX in this hive. Copying deployment files alone can leave the command unregistered after a version change.
$installer = Join-Path $install.installationPath 'Common7\IDE\VSIXInstaller.exe'
$package = Join-Path $repo 'src\AI Workbench\bin\Release\net48\AIWorkbench.vsix'
$installerArgs = '/quiet /rootSuffix:{0} /instanceIds:{1} /logFile:AIWorkbenchDev-install.log "{2}"' -f $suffix, $install.instanceId, $package
$registration = Start-Process $installer -ArgumentList $installerArgs -WindowStyle Hidden -PassThru -Wait
if ($registration.ExitCode) { throw "Registrazione del VSIX sperimentale fallita ($($registration.ExitCode)). Log: $env:TEMP\AIWorkbenchDev-install.log" }
$refresh = Start-Process $ide -ArgumentList "/RootSuffix $suffix /UpdateConfiguration /NoSplash" -WindowStyle Hidden -PassThru -Wait
if ($refresh.ExitCode) { throw "Aggiornamento del profilo di prova fallito ($($refresh.ExitCode))." }
. (Join-Path $PSScriptRoot 'Import-IdeAutomation.ps1')
$log = Join-Path $repo 'artifacts\ide-dev-activity.xml'
$arguments = '/RootSuffix {0} "{1}" /Log "{2}"' -f $suffix, $Solution, $log
$instance = Start-Process $ide -ArgumentList $arguments -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    $dte = $null
    $requested = $false
    $status = 'In attesa di Visual Studio.'
    while ([DateTime]::UtcNow -lt $deadline -and -not $instance.HasExited) {
        try {
            if (!$dte) { $dte = [WorkbenchIdeSmokeRot]::Find($instance.Id) }
            if ($dte -and $dte.Solution.IsOpen) {
                $command = $dte.Commands.Item('{f01358c3-76da-4825-8c99-6fb57d69e765}', 0x0100)
                if ($command.IsAvailable) {
                    if (!$requested) {
                        $dte.ExecuteCommand($command.Name)
                        $requested = $true
                        $status = 'Comando eseguito, in attesa del pannello.'
                    }
                    if ([WorkbenchIdeSmokeRot]::WorkbenchVisible($dte)) {
                        Write-Host "Pannello AI Workbench aperto in Visual Studio 2026 ($suffix)."
                        return
                    }
                } else { $status = 'Il comando AI Workbench risulta disabilitato.' }
            }
        } catch { $status = $_.Exception.Message }
        Start-Sleep -Milliseconds 500
    }
    throw "Apertura di AI Workbench non confermata. $status Log: $log"
} finally { $instance.Dispose() }
