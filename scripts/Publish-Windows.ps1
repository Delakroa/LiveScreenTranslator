#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = '0.1.0'
$project = Join-Path $root 'src/LiveScreenTranslator/LiveScreenTranslator.csproj'
$artifacts = Join-Path $root 'artifacts'
$work = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'package'
$temporaryZip = Join-Path $work 'package.zip'
$destination = Join-Path $artifacts "LiveScreenTranslator-$version-win-x64.zip"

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

# Включаем только файлы приложения, среды выполнения и документацию.
$files = Get-ChildItem -LiteralPath $publish -File -Recurse | Where-Object {
    $_.Extension -in @('.dll', '.txt') -or $_.Name -in @(
        'LiveScreenTranslator.exe', 'createdump.exe', 'LiveScreenTranslator.deps.json',
        'LiveScreenTranslator.runtimeconfig.json', 'LICENSE', 'QUICKSTART_RU.txt'
    )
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
