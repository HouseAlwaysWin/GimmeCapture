# Packs a published GimmeCapture folder as the Microsoft Store package. The Store signs it: it is uploaded to Partner
# Center as it is, and Windows does not install it before.
#
#   dotnet publish src/GimmeCapture/GimmeCapture.csproj -c Release -f net10.0-windows10.0.19041.0 -p:PublishProfile=win-x64 -o publish
#   powershell -ExecutionPolicy Bypass -File scripts/build-msix.ps1 -SourceDir publish       # version from the csproj
#
# packaging/msix/store-identity.json takes the three values Partner Center shows under Product identity once the name is
# reserved. They are no secret. While they are empty the package gets a test identity and says so in its file name.
#
# The Store takes no version starting with 0, so the first part goes up by one: 0.78.0 is 1.78.0.0 there, 1.0.0 is 2.0.0.0.
param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [string]$Version = "",
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$packaging = Join-Path $root "packaging\msix"
if (-not $OutputDir) { $OutputDir = Join-Path $root "artifacts\msix" }

if (-not $Version) {
    $csproj = Get-Content (Join-Path $root "src\GimmeCapture\GimmeCapture.csproj") -Raw
    if ($csproj -match "<Version>([^<]+)</Version>") { $Version = $Matches[1].Trim() }
    else { throw "Could not read <Version> from the csproj" }
}
if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(-.*)?$') { throw "Version must be major.minor.patch: $Version" }
$storeVersion = "$([int]$Matches[1] + 1).$($Matches[2]).$($Matches[3]).0"

if (-not (Test-Path (Join-Path $SourceDir "GimmeCapture.exe"))) { throw "No GimmeCapture.exe in $SourceDir" }
$SourceDir = (Resolve-Path $SourceDir).Path

$kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
$tools = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^10\.' -and (Test-Path (Join-Path $_.FullName "x64\makeappx.exe")) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $tools) { throw "The Windows SDK (makeappx.exe) was not found under $kits" }
$makeappx = Join-Path $tools.FullName "x64\makeappx.exe"
$makepri = Join-Path $tools.FullName "x64\makepri.exe"

New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path
$work = Join-Path $OutputDir "layout"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null

$manifest = New-Object System.Xml.XmlDocument
$manifest.PreserveWhitespace = $true
$manifest.Load((Join-Path $packaging "AppxManifest.xml"))
$identity = Get-Content (Join-Path $packaging "store-identity.json") -Raw | ConvertFrom-Json
$forStore = [bool]($identity.Name -and $identity.Publisher -and $identity.PublisherDisplayName)
if ($forStore) {
    $manifest.Package.Identity.SetAttribute("Name", $identity.Name)
    $manifest.Package.Identity.SetAttribute("Publisher", $identity.Publisher)
    $manifest.Package.Properties.PublisherDisplayName = $identity.PublisherDisplayName
}
$manifest.Package.Identity.SetAttribute("Version", $storeVersion)
$manifestPath = Join-Path $work "AppxManifest.xml"
$manifest.Save($manifestPath)

# The index of the logos' sizes, without which Windows only knows the plain names in the manifest.
Copy-Item (Join-Path $packaging "Assets") (Join-Path $work "Assets") -Recurse
$priConfig = Join-Path $OutputDir "priconfig.xml"
& $makepri createconfig /cf $priConfig /dq en-US /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed ($LASTEXITCODE)" }
# Its <packaging> part puts the larger logos in indexes of their own, for a bundle's resource packages; one package does
# not read those.
$config = New-Object System.Xml.XmlDocument
$config.Load($priConfig)
$split = $config.SelectSingleNode("/resources/packaging")
if ($split) { [void]$split.ParentNode.RemoveChild($split); $config.Save($priConfig) }
$pri = Join-Path $work "resources.pri"
& $makepri new /pr $work /cf $priConfig /mn $manifestPath /of $pri /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri new failed ($LASTEXITCODE)" }
if (@(Get-ChildItem $work -Filter *.pri).Count -ne 1) { throw "makepri should have written resources.pri alone" }

# The app's files are packed from where they are, named one by one, not copied first: they are 480 MB. Without the sign-in
# launcher, which only a Run value starts, and debug symbols.
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("[Files]")
foreach ($folder in $SourceDir, $work) {
    $prefix = $folder.TrimEnd('\').Length + 1
    foreach ($file in Get-ChildItem $folder -Recurse -File) {
        $name = $file.FullName.Substring($prefix)
        if ($file.Extension -eq ".pdb" -or $name -eq "config.json" -or $name -like "GimmeCapture.Launcher.*") { continue }
        $lines.Add("`"$($file.FullName)`" `"$name`"")
    }
}
$mapping = Join-Path $OutputDir "files.txt"
[System.IO.File]::WriteAllLines($mapping, $lines, (New-Object System.Text.UTF8Encoding($true)))

$suffix = if ($forStore) { "" } else { "_TestIdentity" }
$package = Join-Path $OutputDir "GimmeCapture_Store_$Version$suffix.msix"
& $makeappx pack /f $mapping /p $package /o | Select-Object -Last 3
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }

Write-Host "Done: $package (Store version $storeVersion)"
if (-not $forStore) { Write-Host "Test identity: fill in packaging/msix/store-identity.json before uploading it to Partner Center." }
