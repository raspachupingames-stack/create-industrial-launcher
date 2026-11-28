[CmdletBinding()]
param([string]$Destination = (Join-Path $PSScriptRoot '../..'))

$ErrorActionPreference = 'Stop'
$Destination = (Resolve-Path -LiteralPath $Destination).ProviderPath
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$references = @('/r:System.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    '/r:System.Web.Extensions.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$resources = @('pack.json','catalog.json','overrides.zip','firma-publica.json','actualizacion-base.json','actualizacion-installer.json') |
    ForEach-Object { "/resource:$_,$_" }
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:Create_Industrial_Autonomo.exe @references @resources Launcher.cs Standalone.cs Updates.cs AssemblyInfo.cs
    if ($LASTEXITCODE) { throw 'Falló la compilación del launcher de Windows.' }
} finally { Pop-Location }

Add-Type -AssemblyName System.IO.Compression
function New-LauncherArchive([string]$Name, [System.Collections.IDictionary]$Files, [switch]$Unix) {
    $output = Join-Path $Destination $Name
    $memory = [IO.MemoryStream]::new()
    $archive = [IO.Compression.ZipArchive]::new($memory, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($path in $Files.Keys) {
            $entry = $archive.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
            $source = Join-Path $PSScriptRoot $Files[$path]
            if ($path.EndsWith('/Jugar.command') -or $path.EndsWith('/MacOS/create-industrial')) {
                $entry.ExternalAttributes = 0x81ed -shl 16
                $bytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($source).Replace("`r`n","`n"))
            } else {
                if ($Unix) { $entry.ExternalAttributes = 0x81a4 -shl 16 }
                $bytes = [IO.File]::ReadAllBytes($source)
            }
            $stream = $entry.Open()
            try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
    $bytes = $memory.ToArray()
    $memory.Dispose()
    if ($Unix) {
        $position = [BitConverter]::ToInt32($bytes, $bytes.Length - 6)
        foreach ($path in $Files.Keys) {
            if ([BitConverter]::ToUInt32($bytes, $position) -ne 0x02014b50) { throw 'Directorio ZIP no válido.' }
            $bytes[$position + 5] = 3
            $position += 46 + [BitConverter]::ToUInt16($bytes, $position + 28) +
                [BitConverter]::ToUInt16($bytes, $position + 30) + [BitConverter]::ToUInt16($bytes, $position + 32)
        }
    }
    [IO.File]::WriteAllBytes($output, $bytes)
    Get-Item -LiteralPath $output
}
New-LauncherArchive 'Create_Industrial_Launcher_Autonomo_Windows.zip' ([ordered]@{
    'Create_Industrial_Autonomo.exe' = 'Create_Industrial_Autonomo.exe'
    'LEEME.md' = 'LEEME-Autonomo.md'
})
New-LauncherArchive 'Create_Industrial_Launcher_Mac.zip' ([ordered]@{
    'LEEME.md' = 'mac/LEEME.md'
    'Create Industrial.app/Contents/Info.plist' = 'mac/Info.plist'
    'Create Industrial.app/Contents/MacOS/create-industrial' = 'mac/abrir-macos.sh'
    'Create Industrial.app/Contents/Resources/Jugar.command' = 'mac/Jugar.command'
    'Create Industrial.app/Contents/Resources/Launcher/launcher.mjs' = 'mac/launcher.mjs'
    'Create Industrial.app/Contents/Resources/Launcher/firma-publica.json' = 'firma-publica.json'
    'Create Industrial.app/Contents/Resources/Launcher/actualizacion-base.json' = 'actualizacion-base.json'
    'Create Industrial.app/Contents/Resources/Launcher/actualizacion-installer.json' = 'actualizacion-installer.json'
}) -Unix
