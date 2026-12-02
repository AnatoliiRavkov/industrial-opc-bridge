[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Project,
    [string]$PackageRoot
)

$ErrorActionPreference = 'Stop'
$serviceName = 'ModbusOpcBridge'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script in Windows PowerShell as administrator.'
}
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    throw 'The ModbusOpcBridge service already exists.'
}

$package = if ($PackageRoot) { $PackageRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$projectFile = Get-Item -LiteralPath $Project
$binary = 'ModbusOpcServer.exe'
$binaryPath = Join-Path $package $binary
if ($projectFile.PSIsContainer -or -not (Test-Path -LiteralPath $binaryPath -PathType Leaf)) {
    throw 'Specify a saved XML project and run this script from the extracted release package.'
}

$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$destination = Join-Path $programFiles 'Modbus OPC Bridge Service'
if (Test-Path -LiteralPath $destination) {
    throw "Installation folder already exists: $destination"
}
$data = Join-Path $destination 'service-data'
$sc = Join-Path ([Environment]::SystemDirectory) 'sc.exe'
$icacls = Join-Path ([Environment]::SystemDirectory) 'icacls.exe'
function Invoke-Native {
    param([string]$File, [string[]]$Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE." }
}

New-Item -ItemType Directory -Path $destination, $data | Out-Null
Get-ChildItem -LiteralPath $package | Where-Object {
    -not $_.PSIsContainer -and @('.exe', '.dll', '.config') -contains $_.Extension
} | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $destination }
Copy-Item -LiteralPath $projectFile.FullName -Destination (Join-Path $destination 'project.xml')

$image = '"{0}" --service' -f (Join-Path $destination $binary)
New-Service -Name $serviceName -BinaryPathName $image -DisplayName 'Industrial OPC Bridge' -StartupType Manual | Out-Null
try {
    Invoke-Native $sc @('config', $serviceName, 'obj=', 'NT AUTHORITY\LocalService')
    Invoke-Native $sc @('sidtype', $serviceName, 'unrestricted')
    $identity = "NT SERVICE\$serviceName"
    Invoke-Native $icacls @($destination, '/grant:r', "${identity}:(OI)(CI)RX")
    Invoke-Native $icacls @($data, '/grant:r',
        '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', "${identity}:(OI)(CI)M")
    Invoke-Native $icacls @($data, '/inheritance:r')
    Set-Service -Name $serviceName -StartupType Automatic
} catch {
    & $sc delete $serviceName
    throw
}
Write-Output "Installed: $destination"
Write-Output "Start when ready: Start-Service $serviceName"
