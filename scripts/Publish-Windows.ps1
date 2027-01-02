#requires -Version 7.0
param([switch] $WithEngine)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = '0.2.5'
$project = Join-Path $root 'src/LiveScreenTranslator/LiveScreenTranslator.csproj'
$artifacts = Join-Path $root 'artifacts'
$work = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'package'
$engine = Join-Path $publish 'engine'
$temporaryZip = Join-Path $work 'package.zip'
$suffix = if ($WithEngine) { '' } else { '-ocr-only' }
$destination = Join-Path $artifacts "LiveScreenTranslator-$version-win-x64$suffix.zip"

if (!$WithEngine) {
    Write-Warning 'Сборка только для распознавания текста (OCR), без локального перевода. Для полной версии запустите ./scripts/Publish-Windows.ps1 -WithEngine.'
}

dotnet publish $project -c Release -r win-x64 --self-contained true `
    --artifacts-path $work --output $publish -p:Version=$version `
    -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать приложение.' }
if (!(Test-Path -LiteralPath (Join-Path $publish 'LiveScreenTranslator.exe') -PathType Leaf)) {
    throw 'В результате сборки отсутствует LiveScreenTranslator.exe.'
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE'), (Join-Path $root 'docs/QUICKSTART_RU.txt') -Destination $publish

# Добавить уведомления именно тех версий, которые вошли в автономную сборку.
$dependencies = Get-Content -Raw (Join-Path $publish 'LiveScreenTranslator.deps.json') | ConvertFrom-Json -AsHashtable
$assets = Get-ChildItem (Join-Path $work 'obj') -File -Recurse -Filter project.assets.json | Select-Object -First 1
$packages = (Get-Content -Raw -LiteralPath $assets.FullName | ConvertFrom-Json -AsHashtable).packageFolders.Keys
foreach ($lib in $dependencies.libraries.Keys) {
    if ($lib -notmatch '^runtimepack\.(Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64)/(.+)$') { continue }
    $component = $Matches[2]
    $relative = $Matches[1].ToLowerInvariant() + '/' + $Matches[3]
    $pack = $packages | ForEach-Object { Join-Path $_ $relative } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$pack) { throw "Нет пакета $relative" }
    foreach ($notice in Get-ChildItem -LiteralPath $pack -File) {
        if ($notice.Name -in @('LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $publish "$component-$($notice.BaseName).txt")
        }
    }
}

# До подготовки движка в каталоге этой сборки не должно быть его файлов.
if (Test-Path -LiteralPath $engine) {
    throw 'Каталог engine уже существует в результате dotnet publish. Проверьте состав сборки.'
}
$files = @(Get-ChildItem -LiteralPath $publish -File -Recurse | Where-Object {
    $_.Extension -in @('.dll', '.txt') -or $_.Name -in @(
        'LiveScreenTranslator.exe', 'createdump.exe', 'LiveScreenTranslator.deps.json',
        'LiveScreenTranslator.runtimeconfig.json', 'LICENSE', 'QUICKSTART_RU.txt'
    )
})

if ($WithEngine) {
    # Общий кеш используется только для подготовки, в архив идёт новый пакет целиком.
    & (Join-Path $PSScriptRoot 'Prepare-Engine.ps1') -Destination $engine
    foreach ($required in 'python.exe', 'translate.py', 'model/model.bin', 'notices/SOURCES.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $engine $required) -PathType Leaf)) {
            throw "В локальном движке отсутствует файл $required."
        }
    }
    $files += @(Get-ChildItem -LiteralPath $engine -Recurse -Force | ForEach-Object {
        if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "В локальном движке обнаружена ссылка $($_.Name)."
        }
        if (!$_.PSIsContainer) { $_ }
    })
}
[string[]] $paths = $files.FullName
[array]::Sort($paths, [StringComparer]::Ordinal)
$timestamp = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$zip = [IO.Compression.ZipFile]::Open($temporaryZip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($path in $paths) {
        $name = [IO.Path]::GetRelativePath($publish, $path).Replace('\', '/')
        $entry = $zip.CreateEntry($name)
        $entry.LastWriteTime = $timestamp
        $stream = $entry.Open()
        try {
            $source = [IO.File]::OpenRead($path)
            try { $source.CopyTo($stream) }
            finally { $source.Dispose() }
        }
        finally { $stream.Dispose() }
    }
}
finally { $zip.Dispose() }

[IO.File]::Move($temporaryZip, $destination, $true)
$hash = Get-FileHash -LiteralPath $destination -Algorithm SHA256
Write-Output "$($hash.Hash)  $destination"
