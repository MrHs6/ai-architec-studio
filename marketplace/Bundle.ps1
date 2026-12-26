param(
    [Parameter(Mandatory)][string]$App,
    [string]$Sdk='dotnet',
    [string]$SigningThumbprint,
    [string]$SignTool='signtool.exe'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$App=(Resolve-Path -LiteralPath $App).Path
$version=[Reflection.AssemblyName]::GetAssemblyName("$App/ArchiTecStudio.dll").Version.ToString(3)
if ($version -notmatch '^[1-9]\d*\.\d+\.\d+$') {throw 'Expected a nonzero major version.'}
$stage=Join-Path $root "outputs/Market-$([guid]::NewGuid().ToString('N'))"
$bundle=Join-Path $stage 'AIArchiTecStudio.bundle'
$contents=Join-Path $bundle 'Contents'
$studio=Join-Path $contents 'Studio'
New-Item -ItemType Directory -Path "$studio/Bridges" -Force | Out-Null
# The store payload targets 2025-27. Do not copy the legacy .NET Framework adapter or its dependencies.
Get-ChildItem -LiteralPath $App | Where-Object Name -ne 'Bridges' | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $studio -Recurse
}
foreach ($item in 'Rhino8','Rhino9','Studio.Revit2025.addin') {
    Copy-Item -LiteralPath "$App/Bridges/$item" -Destination "$studio/Bridges" -Recurse
}
Copy-Item -LiteralPath "$PSScriptRoot/Help" -Destination $contents -Recurse
$xml=@"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="AutoCAD|Revit" ProductType="Application"
 Name="AI Archi-Tec Studio" Description="Architectural AI workspace" AppVersion="$version"
 ProductCode="{$([guid]::NewGuid())}" UpgradeCode="{8FD9F1DF-4993-4E0C-8E1A-9847495308B6}"
 Icon="./Contents/Studio/Brand/logo.png" HelpFile="./Contents/Help/AutoCAD.html">
 <CompanyDetails Name="AI Archi-Tec" Url="https://ai-arch.ir/" />
"@
foreach ($cad in @(
    @{sdk='25.0.1';min='R25.0';max='R25.1'},
    @{sdk='26.0.0';min='R26.0';max='R26.0'}
)) {
    $out="$stage/build-$($cad.min)"
    & $Sdk build "$PSScriptRoot/AutoCAD.csproj" -c Release "-p:CadRelease=$($cad.sdk)" "-p:Version=$version" -o $out
    if ($LASTEXITCODE) {throw 'AutoCAD launcher build failed.'}
    $dir="Contents/AutoCAD/$($cad.min)"
    New-Item -ItemType Directory -Path "$bundle/$dir" -Force | Out-Null
    $launcher = "$out/ArchiTec.AutoCAD.dll"
    if ($SigningThumbprint) {
        & $SignTool sign /sha1 $SigningThumbprint /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 $launcher
        if ($LASTEXITCODE) {throw "AutoCAD launcher signing failed."}
        & $SignTool verify /pa $launcher
        if ($LASTEXITCODE) {throw "AutoCAD launcher signature verification failed."}
    }
    Copy-Item -LiteralPath $launcher -Destination "$bundle/$dir"
    $xml+=@"
 <Components>
   <RuntimeRequirements OS="Win64" Platform="AutoCAD*" SeriesMin="$($cad.min)" SeriesMax="$($cad.max)" />
   <ComponentEntry AppName="AIArchiTecStudio" Version="$version" AppType=".Net"
      ModuleName="./$dir/ArchiTec.AutoCAD.dll" LoadOnAutoCADStartup="True">
     <Commands GroupName="AIARCHITEC_STUDIO"><Command Global="AIARCHITEC" Local="AIARCHITEC" /></Commands>
   </ComponentEntry>
 </Components>
"@
}
foreach ($year in 2025,2026,2027) {
    $tfm=if($year -eq 2027){'net10.0-windows'}else{'net8.0-windows'}
    $path="Bridges/Revit$year/$tfm"
    $dir="Contents/Studio/$path"
    New-Item -ItemType Directory -Path "$bundle/$dir" -Force | Out-Null
    Copy-Item -LiteralPath "$App/$path/ArchiTec.Revit.dll" -Destination "$bundle/$dir"
    [xml]$addin=Get-Content -Raw -LiteralPath "$App/Bridges/Studio.Revit2025.addin"
    $addin.RevitAddIns.AddIn.Assembly='ArchiTec.Revit.dll'
    $addin.Save("$bundle/$dir/Studio.addin")
    $xml+=@"
 <Components>
   <RuntimeRequirements OS="Win64" Platform="Revit" SeriesMin="R$year" SeriesMax="R$year" />
   <ComponentEntry AppName="AI Archi-Tec Studio" Version="$version" ModuleName="./$dir/Studio.addin" />
 </Components>
"@
}
$xml+='</ApplicationPackage>'
([xml]$xml).Save("$bundle/PackageContents.xml")
& "$PSScriptRoot/Verify.ps1" -Bundle $bundle
[IO.Compression.ZipFile]::CreateFromDirectory($bundle,"$stage/Marketplace.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
$target="$root/outputs/AI-Archi-Tec-Studio-$version-Autodesk.zip"
Move-Item -LiteralPath "$stage/Marketplace.zip" -Destination $target -Force
Get-FileHash -LiteralPath $target -Algorithm SHA256
