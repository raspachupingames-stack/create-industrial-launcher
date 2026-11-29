[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$Revision,
    [Parameter(Mandatory)][string]$Version,
    [string]$Catalog = "$PSScriptRoot/catalog.json",
    [string]$Manifest = "$PSScriptRoot/pack.json",
    [string]$Overrides = "$PSScriptRoot/overrides.zip",
    [string]$Output = "$PSScriptRoot/actualizacion.json",
    [ValidateRange(2,2147483647)][int]$LauncherRevision,
    [string]$LauncherWindows,
    [string]$LauncherMac,
    [string]$AuthMenu,
    [string]$BundledMod,
    [switch]$CompressPayload,
    [string]$TexturePacks,
    [string]$ShaderPacks,
    [switch]$CatalogOnly,
    [string]$PriorManifest = $Output,
    [string]$SigningKeyPath = "$PSScriptRoot/firma-local.dpapi"
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$utf8 = [Text.UTF8Encoding]::new($false)
$privateFile = $SigningKeyPath
$publicFile = Join-Path $PSScriptRoot 'firma-publica.json'
$entropy = $utf8.GetBytes('Create Industrial actualizaciones 1')
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$rsa = [Security.Cryptography.RSA]::Create(3072)
try {
    if (Test-Path -LiteralPath $privateFile) {
        [byte[]]$secret = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($privateFile), $entropy, $scope)
        try {
            $count = 0
            $rsa.ImportPkcs8PrivateKey($secret, [ref]$count)
        } finally { [Array]::Clear($secret, 0, $secret.Length) }
    } else {
        if (Test-Path -LiteralPath $publicFile) { throw 'Falta la clave privada original de este canal.' }
        [byte[]]$secret = $rsa.ExportPkcs8PrivateKey()
        try {
            [IO.File]::WriteAllBytes($privateFile, [Security.Cryptography.ProtectedData]::Protect($secret, $entropy, $scope))
        } finally { [Array]::Clear($secret, 0, $secret.Length) }
    }

    $pub = $rsa.ExportParameters($false)
    $public = @{
        modulus = [Convert]::ToBase64String($pub.Modulus)
        exponent = [Convert]::ToBase64String($pub.Exponent)
    } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($publicFile, $public, $utf8)

    $catalogData = Get-Content -Raw -LiteralPath $Catalog | ConvertFrom-Json -AsHashtable
    $manifestData = Get-Content -Raw -LiteralPath $Manifest | ConvertFrom-Json -AsHashtable
    if ($manifestData.minecraft.version -ne '1.21.1' -or
        $manifestData.minecraft.modLoaders[0].id -ne 'neoforge-21.1.265') {
        throw 'Este canal usa Minecraft 1.21.1 con NeoForge 21.1.265.'
    }
    $pins = @{}
    foreach ($pin in $manifestData.files) { $pins[[int]$pin.fileID] = [int]$pin.projectID }
    if ($pins.Count -ne $catalogData.files.Count) { throw 'El manifiesto y el catálogo deben incluir los mismos archivos.' }
    foreach ($file in $catalogData.files) {
        if ($file.page -notmatch '^https://www\.curseforge\.com/minecraft/[^/]+/[^/]+/files/([0-9]+)$') {
            throw "Ficha inválida para $($file.file)."
        }
        $file.id = [int]$Matches[1]
        if (-not $pins.ContainsKey($file.id)) { throw "Falta el ID de $($file.file) en el manifiesto." }
        $file.project = $pins[$file.id]
        $pins.Remove($file.id)
        if ($file.sha1 -notmatch '^[0-9a-f]{40}$' -or $file.file -notmatch '^[^\\/:\x00-\x1f]+\.(jar|zip)$') {
            throw "Nombre o hash inválido para $($file.file)."
        }
    }
    $bundle = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Overrides).ProviderPath)
    try {
        $config = @{}
        foreach ($entry in $bundle.Entries) {
            if (!$entry.Name) { continue }
            $path = $entry.FullName.Replace('\','/')
            if ($path -notmatch '^(?:options\.txt|(?:config|defaultconfigs|kubejs)/.+)$' -or
                $path -match '[:\x00-\x1f]' -or ($path.Split('/') | Where-Object { $_ -in @('','.','..') })) {
                throw "Ruta inválida para $path."
            }
            if ($config.ContainsKey($path)) { throw "Configuración duplicada: $path." }
            $buffer = [IO.MemoryStream]::new()
            $stream = $entry.Open()
            try {
                $stream.CopyTo($buffer)
                $config.Add($path,[Convert]::ToBase64String($buffer.ToArray()))
            } finally { $stream.Dispose(); $buffer.Dispose() }
        }
    } finally { $bundle.Dispose() }

    $release = @{ protocol = 1; revision = $Revision; version = $Version
        minecraft = '1.21.1'; loader = 'neoforge-21.1.265'; files = $catalogData.files; config = $config
    }
    $names = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $catalogData.files) { [void]$names.Add($file.file) }
    foreach ($set in @(
        @{ key = 'texturePacks'; path = $TexturePacks; kind = 'resourcepack' },
        @{ key = 'shaderPacks'; path = $ShaderPacks; kind = 'shader' }
    )) {
        if (!$set.path) { continue }
        $entries = @(Get-Content -Raw -LiteralPath $set.path | ConvertFrom-Json -AsHashtable)
        foreach ($file in $entries) {
            $url = $null
            if ($file.file -cnotmatch '^[^\\/:\x00-\x1f]+\.zip$' -or
                $file.page -cnotmatch ('^https://modrinth\.com/' + $set.kind + '/[a-z0-9-]+/version/[A-Za-z0-9]+$') -or
                ![uri]::TryCreate($file.directUrl, [UriKind]::Absolute, [ref]$url) -or
                $url.Scheme -ne 'https' -or $url.Host -ne 'cdn.modrinth.com' -or
                !$url.IsDefaultPort -or $url.UserInfo -or
                $file.sha1 -cnotmatch '^[0-9a-f]{40}$' -or !$names.Add($file.file)) {
                throw "Paquete visual inválido: $($file.file)."
            }
        }
        $release[$set.key] = $entries
    }
    if ($BundledMod) {
        $mod = Get-Item -LiteralPath $BundledMod
        if ($mod.Name -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._+-]*\.jar$' -or
            $mod.Length -le 0 -or $mod.Length -gt 2MB -or !$names.Add($mod.Name)) {
            throw 'El mod incluido en el catálogo no es válido.'
        }
        $release.bundledMod = @{
            file = $mod.Name
            name = $mod.BaseName
            sha1 = (Get-FileHash -LiteralPath $mod.FullName -Algorithm SHA1).Hash.ToLowerInvariant()
            content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($mod.FullName))
        }
    }
    $previous = $null
    if (Test-Path -LiteralPath $PriorManifest) {
        $existing = Get-Content -Raw -LiteralPath $PriorManifest | ConvertFrom-Json
        $existingBytes = [Convert]::FromBase64String($existing.payload)
        if (!$rsa.VerifyData($existingBytes, [Convert]::FromBase64String($existing.signature),
                [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
            throw 'La publicación anterior no tiene una firma válida.'
        }
        if ($existing.encoding -eq 'gzip') {
            $input = [IO.MemoryStream]::new($existingBytes)
            $gzip = [IO.Compression.GZipStream]::new($input, [IO.Compression.CompressionMode]::Decompress)
            $decoded = [IO.MemoryStream]::new()
            try {
                $buffer = [byte[]]::new(16384)
                while (($read = $gzip.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    if ($decoded.Length + $read -gt 8MB) { throw 'La publicación anterior supera 8 MiB descomprimida.' }
                    $decoded.Write($buffer, 0, $read)
                }
                $existingBytes = $decoded.ToArray()
            } finally { $gzip.Dispose(); $input.Dispose(); $decoded.Dispose() }
        } elseif ($existing.encoding) { throw 'Codificación anterior desconocida.' }
        $previous = $utf8.GetString($existingBytes) | ConvertFrom-Json
        if ($Revision -lt $previous.revision) { throw 'La revisión del modpack no puede retroceder.' }
    }
    if (!$TexturePacks -and $previous.texturePacks) {
        $release.texturePacks = @($previous.texturePacks)
    }
    if (!$ShaderPacks -and $previous.shaderPacks) {
        $release.shaderPacks = @($previous.shaderPacks)
    }
    if ($AuthMenu) {
        $mod = Get-Item -LiteralPath $AuthMenu
        if ($mod.Name -cnotmatch '^create-industrial-auth-menu-\d+\.\d+\.\d+\.jar$' -or
            $mod.Length -le 0 -or $mod.Length -gt 128KB) { throw 'El archivo del menú de acceso no es válido.' }
        $release.authMenu = @{
            file = $mod.Name
            sha1 = (Get-FileHash -LiteralPath $mod.FullName -Algorithm SHA1).Hash.ToLowerInvariant()
            content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($mod.FullName))
        }
    } elseif ($previous.authMenu) {
        $release.authMenu = $previous.authMenu
    }
    if ($CatalogOnly -and ($LauncherWindows -or $LauncherMac -or $LauncherRevision)) {
        throw 'Un catálogo sin ejecutables no puede incluir una versión del launcher.'
    }
    if (!$CatalogOnly -and ($LauncherWindows -or $LauncherMac -or $LauncherRevision)) {
        if (!$LauncherRevision -or !$LauncherWindows -or !$LauncherMac) {
            throw 'Incluye una revisión y las versiones del launcher para Windows y Mac.'
        }
        $release.launcherRevision = $LauncherRevision
        $release.launcherWindows = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $LauncherWindows).ProviderPath))
        $release.launcherMac = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $LauncherMac).ProviderPath))
        if ($previous.launcherRevision -and $LauncherRevision -le $previous.launcherRevision) {
            throw 'La revisión del launcher debe aumentar al publicar nuevos ejecutables.'
        }
    } elseif (!$CatalogOnly -and $previous.launcherRevision) {
        $release.launcherRevision = $previous.launcherRevision
        $release.launcherWindows = $previous.launcherWindows
        $release.launcherMac = $previous.launcherMac
    }
    $payload = $release | ConvertTo-Json -Depth 12 -Compress
    $bytes = $utf8.GetBytes($payload)
    if ($bytes.Length -gt 8MB) { throw 'El contenido de la actualización supera 8 MiB.' }
    if ($CompressPayload) {
        $encoded = [IO.MemoryStream]::new()
        $gzip = [IO.Compression.GZipStream]::new($encoded, [IO.Compression.CompressionLevel]::Optimal, $true)
        try { $gzip.Write($bytes, 0, $bytes.Length) } finally { $gzip.Dispose() }
        $bytes = $encoded.ToArray()
        $encoded.Dispose()
    }
    $signature = $rsa.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $wrapper = @{ payload = [Convert]::ToBase64String($bytes); signature = [Convert]::ToBase64String($signature) }
    if ($CompressPayload) { $wrapper.encoding = 'gzip' }
    $envelope = $wrapper | ConvertTo-Json -Compress
    if ($utf8.GetByteCount($envelope) -gt 2097152) { throw 'La actualización pesa más de 2 MiB.' }
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($Output), $envelope, $utf8)
    Write-Output ([IO.Path]::GetFullPath($Output))
} finally { $rsa.Dispose() }
