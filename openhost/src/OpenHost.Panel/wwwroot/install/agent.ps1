# Installs the OpenHost agent on Windows Server and enrolls it with the panel.
# Usage (elevated PowerShell):
#   & ([scriptblock]::Create((iwr -useb https://PANEL/install/agent.ps1))) -Panel https://PANEL -Token TOKEN [options]
#
# Options:
#   -Insecure        accept the panel's self-signed certificate
#   -Role web,db,dns set up the services for these roles and write providers.json:
#                      web = IIS (+CGI for PHP) and IIS FTP, PHP from C:\PHP\<version>\php-cgi.exe if present,
#                            Let's Encrypt when -Email is given
#                      db  = SQL Server (must already be installed, with sqlcmd); grants the agent (SYSTEM) sysadmin
#                      dns = a PowerDNS server reached over its HTTP API (-PdnsUrl, -PdnsKey)
#   -Email           Let's Encrypt account e-mail (web)
#   -HostingRoot     folder for hosting accounts and website files (default C:\inetpub\openhost), e.g. D:\Hosting
#   -FtpRoot         root of the IIS FTP site (default: <HostingRoot>-ftp, or C:\inetpub\openhost-ftp)
#   -SqlServer       SQL Server instance (default: .\SQLEXPRESS if installed, else localhost)
#   -PdnsUrl, -PdnsKey, -Ns   PowerDNS API and nameservers for new zones (dns)
#   -ConfigureOnly   only set up the roles; do not download, enroll or start the agent
param(
    [string]$Panel,
    [string]$Token,
    [switch]$Insecure,
    [string[]]$Role = @(),
    [string]$Email,
    [string]$HostingRoot,
    [string]$FtpRoot,
    [string]$SqlServer,
    [string]$PdnsUrl,
    [string]$PdnsKey,
    [string[]]$Ns = @(),
    [switch]$ConfigureOnly
)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated (Administrator) PowerShell.'
}
if (-not $ConfigureOnly -and (-not $Panel -or -not $Token)) { throw '-Panel and -Token are required.' }

$dir = Join-Path $env:ProgramFiles 'OpenHost\Agent'
$data = Join-Path $env:ProgramData 'OpenHost\Agent'
$exe = Join-Path $dir 'openhost-agent.exe'
New-Item -ItemType Directory -Force -Path $dir, $data | Out-Null

# Only SYSTEM and Administrators may read the agent's key.
icacls $data /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' | Out-Null

# ---------------------------------------------------------------- roles
# -Role web,db arrives as one string when the script is run through scriptblock::Create.
$roles = @($Role | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
if ($roles -contains 'all') { $roles = @('web', 'db', 'dns') }
foreach ($r in $roles) { if (@('web', 'db', 'mssql', 'dns') -notcontains $r) { throw "Unknown role '$r' (expected web, db, dns)." } }

function Install-Features([string[]]$serverNames, [string[]]$clientNames) {
    if (Get-Command Install-WindowsFeature -ErrorAction SilentlyContinue) {
        $res = Install-WindowsFeature -Name $serverNames
        if ($res.RestartNeeded -eq 'Yes') { Write-Warning 'Windows needs a restart to finish installing features.' }
    } else {
        Enable-WindowsOptionalFeature -Online -All -NoRestart -FeatureName $clientNames | Out-Null
    }
}

$providers = [ordered]@{}

foreach ($p in @(@('HostingRoot', $HostingRoot), @('FtpRoot', $FtpRoot))) {
    if (-not $p[1]) { continue }
    if ($roles.Count -eq 0) { throw "-$($p[0]) needs -Role (or set it in providers.json yourself)." }
    if ($p[1] -notmatch '^[A-Za-z]:\\[^<>:"/|?*]+$' -or $p[1] -match '\.\.') { throw "-$($p[0]) must be a full folder path such as D:\Hosting." }
    if ($p[1].TrimEnd('\') -match '^[A-Za-z]:\\(Windows|Program Files( \(x86\))?|ProgramData|Users)(\\|$)') { throw "-$($p[0]) $($p[1]) is a system folder; pick another." }
}
if ($HostingRoot) {
    $HostingRoot = $HostingRoot.TrimEnd('\')
    New-Item -ItemType Directory -Force -Path $HostingRoot | Out-Null
    $providers['os'] = [ordered]@{ hostingRoot = $HostingRoot }
    if (-not $FtpRoot) { $FtpRoot = "$HostingRoot-ftp" }
}
if ($FtpRoot) { $FtpRoot = $FtpRoot.TrimEnd('\') }

if ($roles -contains 'web') {
    Write-Host 'Installing IIS, CGI (PHP) and FTP...'
    Install-Features @('Web-Server', 'Web-CGI', 'Web-Ftp-Server', 'Web-Ftp-Service', 'Web-Mgmt-Console') `
                     @('IIS-WebServerRole', 'IIS-WebServer', 'IIS-CGI', 'IIS-FTPServer', 'IIS-FTPSvc', 'IIS-ManagementConsole')
    Set-Service ftpsvc -StartupType Automatic
    Start-Service ftpsvc

    $php = [ordered]@{}
    foreach ($cgi in @(Get-ChildItem 'C:\PHP\*\php-cgi.exe' -ErrorAction SilentlyContinue)) {
        $out = (& $cgi.FullName -n -v 2>$null | Select-Object -First 1)
        if ($out -match 'PHP (\d+\.\d+)') { $php[$Matches[1]] = $cgi.FullName }
    }
    if ($php.Count -eq 0) { Write-Warning 'No PHP found in C:\PHP\<version>\php-cgi.exe: websites will run without PHP until you add it and run this again.' }
    else { Write-Host "PHP: $($php.Keys -join ', ')" }

    $providers['iis'] = [ordered]@{ enabled = $true; phpVersions = $php }
    $providers['iisFtp'] = [ordered]@{ enabled = $true }
    if ($FtpRoot) { $providers['iisFtp']['root'] = $FtpRoot }
    if ($Email) { $providers['letsEncrypt'] = [ordered]@{ enabled = $true; email = $Email } }
}

if ($roles -contains 'db' -or $roles -contains 'mssql') {
    if (-not $SqlServer) {
        $SqlServer = if (Get-Service 'MSSQL$SQLEXPRESS' -ErrorAction SilentlyContinue) { '.\SQLEXPRESS' } else { 'localhost' }
    }
    if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
        Write-Warning 'sqlcmd was not found: install SQL Server and its command line tools, then run this again.'
    } else {
        # The agent service runs as SYSTEM and creates logins and databases.
        $grant = "IF SUSER_ID(N'NT AUTHORITY\SYSTEM') IS NULL CREATE LOGIN [NT AUTHORITY\SYSTEM] FROM WINDOWS; " +
                 "IF IS_SRVROLEMEMBER(N'sysadmin', N'NT AUTHORITY\SYSTEM') = 0 ALTER SERVER ROLE sysadmin ADD MEMBER [NT AUTHORITY\SYSTEM];"
        & sqlcmd -S $SqlServer -E -b -Q $grant
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not grant SYSTEM sysadmin on $SqlServer; do it by hand." }
        else { Write-Host "SQL Server $SqlServer ready (SYSTEM is sysadmin)." }
    }
    $providers['msSql'] = [ordered]@{ enabled = $true; server = $SqlServer }
}

if ($roles -contains 'dns') {
    if (-not $PdnsUrl -or -not $PdnsKey) { throw 'The dns role needs -PdnsUrl and -PdnsKey (PowerDNS HTTP API).' }
    $nsList = @($Ns | ForEach-Object { $_ -split ',' } | Where-Object { $_ } | ForEach-Object { if ($_.EndsWith('.')) { $_ } else { "$_." } })
    $providers['powerDns'] = [ordered]@{ enabled = $true; apiUrl = $PdnsUrl; apiKey = $PdnsKey; nameservers = $nsList }
}

if ($roles.Count -gt 0) {
    $file = Join-Path $data 'providers.json'
    if (Test-Path $file) { Copy-Item $file "$file.bak.$(Get-Date -Format yyyyMMddHHmmss)" }
    $json = $providers | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText($file, $json, (New-Object Text.UTF8Encoding($false)))
    Write-Host "Wrote $file (roles: $($roles -join ', '))"
}
if ($ConfigureOnly) { return }

# ---------------------------------------------------------------- agent
$rid = if ([Environment]::Is64BitOperatingSystem -and $env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
Write-Host "Downloading agent ($rid)..."
$params = @{ Uri = "$Panel/downloads/openhost-agent-$rid.exe"; OutFile = "$exe.new"; UseBasicParsing = $true }
if ($Insecure) {
    if ($PSVersionTable.PSVersion.Major -ge 6) { $params.SkipCertificateCheck = $true }
    else { [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true } }
}
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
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
