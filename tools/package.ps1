param(
    [Parameter(Mandatory)] [string] $Binary,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$build = Get-Item -LiteralPath $Binary -ErrorAction Stop
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($build.VersionInfo.ProductVersion -ne $version) { throw 'The binary version does not match Directory.Build.props.' }
$prefix = "GTNH-Updater-v$version"
if (Test-Path -LiteralPath $Destination) { throw 'Use a new folder for each release.' }
$out = (New-Item -ItemType Directory -Path $Destination).FullName
Copy-Item -LiteralPath $build.FullName -Destination (Join-Path $out "$prefix-win-x64.exe")
foreach ($doc in 'README.md','RELEASE.md') {
    Copy-Item -LiteralPath (Join-Path $root $doc) -Destination $out
}

# An allowlist keeps machine settings, real ZIPs, user data and build outputs out of the source ZIP.
$files = @(
    '.gitignore','Directory.Build.props','README.md','RELEASE.md',
    'Core/Core.csproj','Core/Catalog.cs','Core/Choices.cs','Core/ConfigMerge.cs','Core/Downloads.cs',
    'Core/Instances.cs','Core/Launcher.cs','Core/Migration.cs','Core/Models.cs','Core/PackArchive.cs',
    'Core/Paths.cs','Core/Planner.cs','Core/ServerProperties.cs','Core/Updater.cs','Core/UpdateControl.cs','Core/versions.json',
    'Desktop/Desktop.csproj','Desktop/Home.cs','Desktop/Launchers.cs','Desktop/Program.cs',
    'Desktop/Operations.cs','Desktop/Preferences.cs','Desktop/Ui.cs','Desktop/Theme.xaml',
    'Desktop/Properties/PublishProfiles/Windows.pubxml','Desktop/Art/factory.svg','Desktop/Art/icon.ico','Desktop/Art/paths.json',
    'Tests/MemoryChecks.cs','Tests/NetworkTests.cs','Tests/Program.cs','Tests/Sandbox.cs','Tests/Tests.csproj',
    'tools/icon.mjs','tools/factory.mjs','tools/package.ps1',
    'CloudTests/Program.cs','CloudTests/CloudTests.csproj',
    '.github/workflows/windows.yml','.github/scripts/Test-Window.ps1'
)
$archive = [IO.Compression.ZipFile]::Open((Join-Path $out "$prefix-source.zip"), 'Create')
try {
    foreach ($item in $files) {
        $path = Join-Path $root $item
        if ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Source file is a link: $item"
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$path,"$prefix/$item",[IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $archive.Dispose() }
$hashes = Get-ChildItem -LiteralPath $out -File | Sort-Object Name | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name
}
[IO.File]::WriteAllLines((Join-Path $out 'SHA256SUMS.txt'),[string[]]$hashes,[Text.UTF8Encoding]::new($false))
Get-ChildItem -LiteralPath $out -File | Select-Object Name,Length
