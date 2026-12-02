$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if ([Environment]::Is64BitProcess) { throw 'Use 32-bit Windows PowerShell for this test.' }
$binary = (Resolve-Path './opc-server/bin/Release/net48/ModbusOpcServer.exe').Path
$assembly = [Reflection.Assembly]::LoadFrom($binary)
$loader = $assembly.GetType('ModbusOpcServer.ProjectFiles', $true).GetMethod('Load', [Reflection.BindingFlags]'NonPublic,Static')
$arguments = [object[]]::new(1)
$arguments[0] = (Resolve-Path './examples/modbus-simulator-demo.xml').Path
$project = $loader.Invoke($null, $arguments)
$device = $project.Devices[0]
$tag = $device.Tags[0]
if ($project.NetworkEnabled -or $device.Endpoint -ne '127.0.0.1' -or $device.Port -ne 1502 -or
    $device.Unit -ne 1 -or $tag.Address -ne 0 -or $tag.Function -ne 3 -or !$tag.Writable) {
    throw 'Unexpected demo project settings.'
}
foreach ($type in $assembly.GetTypes()) {
    foreach ($method in $type.GetMethods([Reflection.BindingFlags]'Public,NonPublic,Instance,Static,DeclaredOnly')) {
        foreach ($import in $method.GetCustomAttributes([Runtime.InteropServices.DllImportAttribute], $false)) {
            if ($import.Value -match 'iec61850') { throw 'Native IEC 61850 import found.' }
        }
    }
}
Write-Output 'Demo XML and native imports checked.'