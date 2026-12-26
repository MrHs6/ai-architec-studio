param(
    [string]$Sdk='dotnet',
    [string]$Wix='wix',
    [string]$WixUiExtension='WixToolset.UI.wixext',
    [string[]]$RevitSdkDirectories=@(),
    [switch]$Marketplace,
    [string]$Yak,
    [string]$RhinoBridgeSource,
    [string]$SigningThumbprint,
    [string]$SignTool='signtool.exe'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot/Studio.csproj" -Raw)).Project.PropertyGroup.Version
$rhinoVersion=([xml](Get-Content -LiteralPath "$root/studio-rhino-native/StudioRhino.csproj" -Raw)).Project.PropertyGroup.Version
$stage=Join-Path $root "outputs/Studio-$version-$([guid]::NewGuid().ToString('N'))"
$app=Join-Path $stage 'App'

if ($SigningThumbprint -and $RhinoBridgeSource) {
    throw 'Build the Rhino bridge from source when signing the release payload.'
}
if ($SigningThumbprint) {
    $SignTool=(Get-Command $SignTool).Source
    $certificate=Get-Item -LiteralPath "Cert:/CurrentUser/My/$SigningThumbprint"
    if (!$certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date) -or $certificate.NotBefore -gt (Get-Date)) {throw 'An active code signing certificate with private key is required.'}
    if ($certificate.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') {throw 'The certificate is not valid for code signing.'}
}

function Sign-PublisherFile([string]$File) {
    if (!$SigningThumbprint) { return }
    & $SignTool sign /sha1 $SigningThumbprint /fd SHA256 /tr 'http://timestamp.digicert.com' /td SHA256 $File
    if ($LASTEXITCODE) { throw "Signing failed for $File." }
    & $SignTool verify /pa $File
    if ($LASTEXITCODE) { throw "Signature verification failed for $File." }
}

New-Item -ItemType Directory -Path "$app/Bridges" -Force | Out-Null
& $Sdk publish "$PSScriptRoot/Studio.csproj" -r win-x64 --self-contained true -c Release -o $app -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) {throw 'Desktop build failed.'}
$runtimeSignature=Get-AuthenticodeSignature -LiteralPath "$app/createdump.exe"
if ($runtimeSignature.Status -ne 'Valid' -or
    $runtimeSignature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
    throw 'The bundled .NET diagnostic executable failed Microsoft publisher verification.'
}
if (Test-Path "$app/Microsoft.DiaSymReader.Native.amd64.dll") {throw 'Unexpected Windows PDB reader in release.'}
Sign-PublisherFile "$app/ArchiTecStudio.exe"
Sign-PublisherFile "$app/ArchiTecStudio.dll"
$revitInstallations=Get-ChildItem (Join-Path $env:ProgramFiles 'Autodesk') -Directory -Filter 'Revit *' -ErrorAction SilentlyContinue
$revitDirectories=@($revitInstallations | ForEach-Object FullName)+$RevitSdkDirectories
$revitBundles=@{}
foreach ($directory in $revitDirectories) {
    if (!$directory) {continue}
    $api=Join-Path $directory 'RevitAPI.dll'
    $apiUi=Join-Path $directory 'RevitAPIUI.dll'
    if (!(Test-Path -LiteralPath $api) -or !(Test-Path -LiteralPath $apiUi)) {continue}
    $year=2000+[Reflection.AssemblyName]::GetAssemblyName($api).Version.Major
    if ($year -lt 2022) {continue}
    $framework=if ($year -lt 2025) {'net48'} elseif ($year -lt 2027) {'net8.0-windows'} else {'net10.0-windows'}
    $runtime=Join-Path $directory 'RevitAPI.runtimeconfig.json'
    if (Test-Path -LiteralPath $runtime) {
        $tfm=(Get-Content -LiteralPath $runtime -Raw | ConvertFrom-Json).runtimeOptions.tfm
        if ($tfm -match '^net\d+\.\d+$') {$framework="$tfm-windows"}
    }
    $revitBundles["$year/$framework"]=@{Year=$year; Framework=$framework; Directory=$directory}
}
foreach ($bundle in $revitBundles.Values) {
    $dest="$app/Bridges/Revit$($bundle.Year)/$($bundle.Framework)"
    & $Sdk build "$root/revit-plugin/ArchiTec.Revit.csproj" -c Release "-p:RevitYear=$($bundle.Year)" "-p:RevitFramework=$($bundle.Framework)" "-p:RevitDir=$($bundle.Directory)" -o $dest -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) {throw "Revit $($bundle.Year) $($bundle.Framework) bridge build failed."}
    Sign-PublisherFile "$dest/ArchiTec.Revit.dll"
}
Copy-Item "$PSScriptRoot/Studio.Revit2025.addin" "$app/Bridges" -Force
if (!$Yak -and !$RhinoBridgeSource) {
    $Yak=@("$env:ProgramFiles/Rhino 9/System/Yak.exe","$env:ProgramFiles/Rhino 8/System/Yak.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$Yak) {$Yak=(Get-Command yak -ErrorAction SilentlyContinue).Source}
}
if ($Yak) {$Yak=(Get-Command $Yak).Source}
foreach ($major in 8,9) {
    $dest = "$app/Bridges/Rhino$major"
    if ($RhinoBridgeSource) {
        $package=Get-ChildItem -LiteralPath (Join-Path $RhinoBridgeSource "Rhino$major") -File -Filter "architec-studio-native-$rhinoVersion-rh$major*-win.yak"
        if (@($package).Count -ne 1) {throw "The Rhino $major bridge package is missing or ambiguous."}
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        Copy-Item -LiteralPath $package.FullName -Destination $dest -Force
        continue
    }
    $rhino9System=Join-Path $env:ProgramFiles 'Rhino 9/System'
    $hostArgs = if ($major -eq 9 -and (Test-Path -LiteralPath "$rhino9System/netcore/RhinoCommon.dll")) {
        @("-p:RhinoSystemDir=$rhino9System")
    } elseif ($major -eq 9) {
        @('-p:BuildWithNuGet=true','-p:RhinoSdkVersion=9.0.26300.9401')
    } else {
        @('-p:BuildWithNuGet=true')
    }
    $compiled = "$stage/Native$major"
    & $Sdk build "$root/studio-rhino-native/StudioRhino.csproj" -c Release $hostArgs -p:IncludeSourceRevisionInInformationalVersion=false -o $compiled
    if ($LASTEXITCODE) {throw "Rhino $major connector build failed."}
    $packageDir=Join-Path $stage "Yak$major"
    New-Item -ItemType Directory -Path $dest,$packageDir -Force | Out-Null
    Copy-Item "$compiled/ArchiTecStudioNative.rhp" $packageDir -Force
    Sign-PublisherFile "$packageDir/ArchiTecStudioNative.rhp"
    Set-Content "$packageDir/manifest.yml" "name: architec-studio-native`nversion: $rhinoVersion`nauthors: [AI Archi-Tec]`ndescription: Native document connector for Archi-Tec Studio"
    if ($Yak) {
        Push-Location $packageDir
        try {
            # Yak uses the installed Rhino runtime, independently of the SDK used to build Studio.
            $savedDotnetRoot=$env:DOTNET_ROOT
            try {
                $env:DOTNET_ROOT=$null
                & $Yak build --platform win
                if ($LASTEXITCODE) {throw "Rhino $major package build failed."}
            } finally { $env:DOTNET_ROOT=$savedDotnetRoot }
        } finally {Pop-Location}
    } else {
        # Yak packages are ZIP archives with the manifest and plug-in at the archive root.
        $distribution=if ($major -eq 8) { 'rh8_31' } else { 'rh9' }
        $zip="$stage/architec-studio-native-$rhinoVersion-$distribution-win.yak"
        [IO.Compression.ZipFile]::CreateFromDirectory($packageDir,$zip)
        Move-Item -LiteralPath $zip -Destination $packageDir
    }
    $package=Get-ChildItem -LiteralPath $packageDir -File -Filter "architec-studio-native-$rhinoVersion-rh$major*-win.yak"
    if (@($package).Count -ne 1) {throw "Rhino $major package was not generated as expected."}
    Move-Item -LiteralPath $package.FullName -Destination $dest -Force
}
Copy-Item "$root/LICENSE.md","$PSScriptRoot/Quickstart.md" $app -Force
Add-Type -AssemblyName System.Drawing
$photo=[Drawing.Image]::FromFile("$PSScriptRoot/Assets/studio-entry.jpg")
foreach ($art in @(@('Dialog',493,312,162),@('Banner',493,58,110))) {
    $bmp=[Drawing.Bitmap]::new($art[1],$art[2])
    $g=[Drawing.Graphics]::FromImage($bmp)
    $g.Clear([Drawing.Color]::White)
    $x=if ($art[0] -eq 'Banner') {$art[1]-$art[3]} else {0}
    $dest=[Drawing.Rectangle]::new([int]$x,0,[int]$art[3],[int]$art[2])
    $crop=[Math]::Min($photo.Width,[int]($photo.Height*$art[3]/$art[2]))
    $g.DrawImage($photo,$dest,([Drawing.Rectangle]::new([int](($photo.Width-$crop)/2),0,$crop,$photo.Height)),[Drawing.GraphicsUnit]::Pixel)
    $bmp.Save("$stage/$($art[0]).bmp",[Drawing.Imaging.ImageFormat]::Bmp)
    $g.Dispose(); $bmp.Dispose()
}
$photo.Dispose()
$installerName="AI-Archi-Tec-Studio-$version-x64.msi"
$stagedInstaller=Join-Path $stage $installerName
& $Wix build "$PSScriptRoot/StudioSetup.wxs" -arch x64 -ext $WixUiExtension -d "Version=$version" -d "Payload=$app" -d "BrandIcon=$PSScriptRoot/Assets/Studio.ico" -d "DialogArt=$stage/Dialog.bmp" -d "BannerArt=$stage/Banner.bmp" -o $stagedInstaller
if ($LASTEXITCODE) {throw 'MSI build failed.'}
Sign-PublisherFile $stagedInstaller
Move-Item -LiteralPath $stagedInstaller -Destination "$root/outputs/$installerName" -Force
$hash=(Get-FileHash -LiteralPath "$root/outputs/$installerName" -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$root/outputs/SHA256SUMS.txt" -Value "$hash  $installerName" -Encoding ascii
if ($Marketplace) { & "$root/marketplace/Bundle.ps1" -App $app -Sdk $Sdk -SigningThumbprint $SigningThumbprint -SignTool $SignTool }
