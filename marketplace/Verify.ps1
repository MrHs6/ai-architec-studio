param([Parameter(Mandatory)][string]$Bundle)
$ErrorActionPreference='Stop'
[xml]$manifest=Get-Content -Raw -LiteralPath "$Bundle/PackageContents.xml"
$root=$manifest.ApplicationPackage
$studio="$Bundle/Contents/Studio"
function Assert-File([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) {throw "Missing file: $Path"}
}
foreach($file in $root.Icon,$root.HelpFile,'Contents/Help/Revit.html','Contents/Studio/ArchiTecStudio.exe') {
    Assert-File "$Bundle/$file"
}
if ($root.Components.Count -ne 5) {throw 'Expected two CAD and three Revit components.'}
foreach ($component in $root.Components) {
    $module=Join-Path $Bundle $component.ComponentEntry.ModuleName
    Assert-File $module
    if ($module.EndsWith('.addin')) {
        [xml]$addin=Get-Content -Raw -LiteralPath $module
        $module=Join-Path (Split-Path $module) $addin.RevitAddIns.AddIn.Assembly
        Assert-File $module
        $parent=(Get-Item -LiteralPath $module).Directory.Parent.Parent.Parent
        if ($parent.FullName -ne (Get-Item -LiteralPath $studio).FullName) {throw 'Revit launcher path mismatch.'}
    } elseif (!(Test-Path -LiteralPath "$(Split-Path $module)/../../Studio/ArchiTecStudio.exe")) {
        throw 'AutoCAD launcher path mismatch.'
    }
    if ([Reflection.AssemblyName]::GetAssemblyName($module).Version.ToString(3) -ne $root.AppVersion) {
        throw "Version mismatch: $module"
    }
}
$config=Get-Content -Raw -LiteralPath "$studio/ArchiTecStudio.runtimeconfig.json" | ConvertFrom-Json
if ($config.runtimeOptions.includedFrameworks.Count -ne 2) {throw 'Missing runtime.'}
foreach ($framework in $config.runtimeOptions.includedFrameworks) {
    if ([version]$framework.version -lt [version]'11.0.1') {throw 'Update the Studio runtime.'}
}
foreach ($file in Get-ChildItem -LiteralPath $Bundle -File -Recurse -Include *.dll,*.exe) {
    if ($file.Name -match '^(RevitAPI(UI)?|AdWindows|Ac(Core|Db)?Mgd|Microsoft\.DiaSymReader\.Native\.amd64)\.dll$') {throw "Unexpected file: $file"}
    $body=[Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($file.FullName))
    if ($body -match '(inflate|deflate|zlib) 1\.2\.13') {throw "Old zlib identified: $file"}
}
Write-Host "PASS manifest, five component paths and versions, help, brand, runtime and legacy payload checks"
