# Only for the disposable GitHub-hosted Windows runner.
$ErrorActionPreference = 'Stop'
if ($env:STUDIO_TEST_RUNNER -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This installer test requires an isolated GitHub Windows runner.'
}
$version = ([xml](Get-Content "$PSScriptRoot/../desktop/Studio.csproj" -Raw)).Project.PropertyGroup.Version
$msi = (Resolve-Path "$PSScriptRoot/../outputs/AI-Archi-Tec-Studio-$version-x64.msi").Path
$folder = Join-Path $env:LOCALAPPDATA 'AIArchiTec/Studio Desktop'
if (Test-Path $folder) { throw 'Expected a clean runner.' }
function Invoke-StudioMsi([string]$action) {
    $log = Join-Path $env:RUNNER_TEMP 'StudioMsi.log'
    $result = Start-Process msiexec.exe -ArgumentList "$action `"$msi`" /qn /norestart /l*v `"$log`"" -Wait -PassThru
    if ($result.ExitCode -ne 0) {
        Get-Content $log -Tail 35
        throw "MSI $action failed: $($result.ExitCode)"
    }
}
Invoke-StudioMsi '/i'
try {
    foreach ($file in 'ArchiTecStudio.exe','ArchiTecStudio.dll','Connectors/StudioScene.py','Connectors/StudioScene.FCMacro',
        'Connectors/StudioStart.ms','Connectors/architec_studio.rb','Bridges/Studio.Revit2025.addin',
        'Bridges/Revit2024/net48/ArchiTec.Revit.dll','Bridges/Revit2025/net8.0-windows/ArchiTec.Revit.dll',
        'Bridges/Revit2026/net8.0-windows/ArchiTec.Revit.dll','Bridges/Rhino8/*.yak','Bridges/Rhino9/*.yak') {
        if (!(Test-Path (Join-Path $folder $file))) { throw "Missing installed file: $file" }
    }
    $installed = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $folder 'ArchiTecStudio.dll')).Version.ToString(3)
    if ($installed -ne $version) { throw 'MSI version mismatch' }
} finally { Invoke-StudioMsi '/x' }
if (Test-Path "$folder/ArchiTecStudio.exe") { throw 'Uninstall left the executable installed.' }
Write-Host "PASS per-user MSI $version install, bridge payload and uninstall"
