[CmdletBinding()]
param(
    [string]$CacheDirectory = (Join-Path $PSScriptRoot '.build\downloads'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'Build FrameDeck on 64-bit Windows with .NET Framework 4.8 or later.'
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$CacheDirectory = (New-Item -Path $CacheDirectory -ItemType Directory -Force).FullName
$OutputDirectory = (New-Item -Path $OutputDirectory -ItemType Directory -Force).FullName

function Assert-FileHash([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 check failed for $Path. Replace the cached file with the pinned upstream archive."
    }
}

function Get-VerifiedDependency([string]$Name, [string]$Url, [string]$Hash) {
    $cached = Join-Path $CacheDirectory $Name
    if (!(Test-Path -LiteralPath $cached -PathType Leaf)) {
        $partial = $cached + '.' + [Guid]::NewGuid().ToString('N') + '.download'
        try {
            Write-Host "Downloading $Name"
            Invoke-WebRequest -Uri $Url -UseBasicParsing -OutFile $partial
            Assert-FileHash $partial $Hash
            try {
                [System.IO.File]::Move($partial, $cached)
            } catch [System.IO.IOException] {
                if (!(Test-Path -LiteralPath $cached -PathType Leaf)) { throw }
            }
        } finally {
            [System.IO.File]::Delete($partial)
        }
    }
    Assert-FileHash $cached $Hash
    return $cached
}

function Copy-ArchiveEntry($Archive, [string]$Name, [System.IO.Stream]$Target) {
    $entry = $Archive.GetEntry($Name)
    if ($null -eq $entry) { throw "FFmpeg archive is missing $Name." }
    $source = $entry.Open()
    try { $source.CopyTo($Target) }
    finally { $source.Dispose() }
}

$binaryName = 'ffmpeg-9.1-essentials_build'
$sourceName = 'ffmpeg-9.1.tar.xz'
$binaryUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/$binaryName.zip"
$sourceUrl = "https://ffmpeg.org/releases/$sourceName"
$binaryArchive = Get-VerifiedDependency "$binaryName.zip" $binaryUrl 'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'
$sourceArchive = Get-VerifiedDependency $sourceName $sourceUrl '1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433'

$build = (New-Item -Path (Join-Path $OutputDirectory ('.framedeck-' + [Guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
try {
    $engineResource = Join-Path $build 'ffmpeg.exe.gz'
    $noticeResource = Join-Path $build 'FFmpeg-source-and-license.zip'
    $upstream = [System.IO.Compression.ZipFile]::OpenRead($binaryArchive)
    try {
        $resourceFile = [System.IO.File]::Create($engineResource)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new(
                $resourceFile, [System.IO.Compression.CompressionLevel]::Optimal, $true)
            try { Copy-ArchiveEntry $upstream "$binaryName/bin/ffmpeg.exe" $gzip }
            finally { $gzip.Dispose() }
        } finally { $resourceFile.Dispose() }

        $sourceZip = [System.IO.Compression.ZipFile]::Open(
            $noticeResource, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($item in @(@('LICENSE', 'LICENSE'), @('README.txt', 'Gyan-build-README.txt'))) {
                $file = $sourceZip.CreateEntry($item[1]).Open()
                try { Copy-ArchiveEntry $upstream "$binaryName/$($item[0])" $file }
                finally { $file.Dispose() }
            }
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $sourceZip, $sourceArchive, $sourceName, [System.IO.Compression.CompressionLevel]::NoCompression)
        } finally { $sourceZip.Dispose() }
    } finally { $upstream.Dispose() }

    $exe = Join-Path $build 'FrameDeck.exe'
    $src = Join-Path $PSScriptRoot 'src'
    $assets = Join-Path $PSScriptRoot 'assets'
    $compilerArguments = @(
        '/nologo', '/platform:x64', '/target:winexe', '/optimize+', '/warnaserror+',
        "/out:$exe", "/win32icon:$assets\FrameDeck.ico", "/win32manifest:$assets\FrameDeck.manifest",
        "/resource:$assets\theme.xml,FrameDeck.Theme", "/resource:$engineResource,FrameDeck.FFmpeg",
        "/resource:$noticeResource,FrameDeck.FFmpegSource", "/reference:$framework\System.IO.Compression.dll",
        '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll', '/reference:System.Xml.Linq.dll'
    )
    $sourceFiles = (Get-ChildItem -LiteralPath $src -File -Filter '*.cs' | Sort-Object Name).FullName
    & $compiler @compilerArguments @sourceFiles
    if ($LASTEXITCODE) { throw "C# compilation failed with exit code $LASTEXITCODE." }

    $version = [System.Reflection.AssemblyName]::GetAssemblyName($exe).Version
    $label = if ($version.Build -eq 0) { $version.ToString(2) } else { $version.ToString(3) }
    $baseName = "FrameDeck-v$label-Windows-x64"
    $package = Join-Path $build "$baseName.zip"
    $releaseZip = [System.IO.Compression.ZipFile]::Open(
        $package, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $releaseZip, $exe, "$baseName.exe", [System.IO.Compression.CompressionLevel]::Optimal)
    } finally { $releaseZip.Dispose() }

    Move-Item -LiteralPath $exe -Destination (Join-Path $OutputDirectory "$baseName.exe") -Force
    Move-Item -LiteralPath $package -Destination (Join-Path $OutputDirectory "$baseName.zip") -Force
    Write-Host "Built $baseName.exe and $baseName.zip in $OutputDirectory"
} finally {
    Get-ChildItem -LiteralPath $build -File -Force | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    Remove-Item -LiteralPath $build
}
