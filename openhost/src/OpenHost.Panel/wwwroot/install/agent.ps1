# Installs the OpenHost agent on Windows Server and enrolls it with the panel.
# Usage (elevated PowerShell):
#   & ([scriptblock]::Create((iwr -useb https://PANEL/install/agent.ps1))) -Panel https://PANEL -Token TOKEN
param(
    [Parameter(Mandatory = $true)][string]$Panel,
    [Parameter(Mandatory = $true)][string]$Token,
    [switch]$Insecure
)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated (Administrator) PowerShell.'
}

$dir = Join-Path $env:ProgramFiles 'OpenHost\Agent'
$data = Join-Path $env:ProgramData 'OpenHost\Agent'
$exe = Join-Path $dir 'openhost-agent.exe'
New-Item -ItemType Directory -Force -Path $dir, $data | Out-Null

# Only SYSTEM and Administrators may read the agent's key.
icacls $data /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' | Out-Null

$rid = if ([Environment]::Is64BitOperatingSystem -and $env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
Write-Host "Downloading agent ($rid)..."
$params = @{ Uri = "$Panel/downloads/openhost-agent-$rid.exe"; OutFile = "$exe.new"; UseBasicParsing = $true }
if ($Insecure) { $params.SkipCertificateCheck = $true }
$existing = Get-Service -Name OpenHostAgent -ErrorAction SilentlyContinue
if ($existing) { Stop-Service OpenHostAgent -Force }
Invoke-WebRequest @params
Move-Item -Force "$exe.new" $exe

$enrollArgs = @('enroll', '--panel', $Panel, '--token', $Token, '--data-dir', $data)
if ($Insecure) { $enrollArgs += '--insecure' }
& $exe @enrollArgs
if ($LASTEXITCODE -ne 0) { throw "Enrollment failed with exit code $LASTEXITCODE" }

if (-not $existing) {
    New-Service -Name OpenHostAgent -DisplayName 'OpenHost Agent' -StartupType Automatic `
        -BinaryPathName "`"$exe`" run --data-dir `"$data`"" | Out-Null
    sc.exe failure OpenHostAgent reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
}
Start-Service OpenHostAgent
Write-Host 'OpenHost agent installed and running.'
