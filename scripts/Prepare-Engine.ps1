#requires -Version 7.0
# Зафиксированные версии для Windows x64. Во время перевода сеть не используется.
param(
    [ValidateNotNullOrEmpty()]
    [string] $Destination = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/engine')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$engine = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$cache = Join-Path $root 'artifacts/engine-cache'
$packages = Join-Path $engine 'Lib/site-packages'
$model = Join-Path $engine 'model'
$notices = Join-Path $engine 'notices'
New-Item -ItemType Directory -Force -Path $cache, $engine, $packages, $model, $notices | Out-Null

# Проверяем также ранее загруженные файлы. Повторный запуск с полным кешем работает без сети.
function Get-EngineFile([string] $Name, [string] $Url, [string] $Sha256) {
    $file = Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Sha256) {
        Write-Host "Загрузка $Name"
        Invoke-WebRequest -Uri $Url -OutFile $file -MaximumRetryCount 2 -RetryIntervalSec 2
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Контрольная сумма SHA-256 не совпадает для $Name"
    }
    return $file
}

# Контрольная сумма пакета CPython из python.org/ftp/python/3.12.10/*.spdx.json.
$pythonName = 'python-3.12.10-embed-amd64.zip'
$python = Get-EngineFile $pythonName "https://www.python.org/ftp/python/3.12.10/$pythonName" '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3'
[IO.Compression.ZipFile]::ExtractToDirectory($python, $engine, $true)
Set-Content -LiteralPath (Join-Path $engine 'python312._pth') -Encoding ascii -Value @('python312.zip', '.', 'Lib/site-packages')

# Опубликованные на PyPI колёса CPython 3.12 для win_amd64 и их SHA-256.
$wheels = @{
    'ctranslate2-4.9.5'   = '606b3b1cfe5a7ed4c67c1075f1d1ee64e7d0fb4827b290da855bd12941ceba30'
    'sentencepiece-0.2.3' = '972af959c63cde446210a8935524806820c253afa4b0a97d83c206b857085f44'
    'numpy-2.3.5'         = '86945f2ee6d10cdfd67bcb4069c1662dd711f7e2a4343db5cecec06b87cf31aa'
    'pyyaml-6.0.5'        = 'f570b8a68c24563f835c398a63114daabc93edac6d96500018bf944ebe6b3e17'
}
foreach ($wheel in $wheels.Keys) {
    $name = "$wheel-cp312-cp312-win_amd64.whl"
    $file = Join-Path $cache $name
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $wheels[$wheel]) {
        $package, $version = $wheel.Split('-')
        $metadata = Invoke-RestMethod "https://pypi.org/pypi/$package/$version/json"
        $release = $metadata.urls | Where-Object filename -eq $name
        if ($release.digests.sha256 -ne $wheels[$wheel] -or $release.url -notlike 'https://files.pythonhosted.org/*') {
            throw "Файл $name не найден в проверенных пакетах PyPI"
        }
        $file = Get-EngineFile $name $release.url $wheels[$wheel]
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($file, $packages, $true)
}

# OPUS-MT, Университет Хельсинки. SHA-256 из карточки конвертации INT8.
$revision = 'f415671a45be9453962e7c03d64a9c4c837c41d3'
$base = "https://huggingface.co/sankity/opus-mt-en-ru-ct2-int8/resolve/$revision"
$files = @{
    'model.bin'              = 'f5ae1da30bcb61e877c549be8fb5a434193893eb97509ccd0b954465f9a8f80c'
    'config.json'            = '8aea4e5df7a25e824bdeb73b97f969c56ef13e1cd6ff74cd64f886311099daa8'
    'shared_vocabulary.json' = 'bf1812383ed402163a2ed1b553e175e7db96a54ed68b6c15566018fdf945ed99'
    'source.spm'             = '16bebef1389a0b8ab452772c4e35b9e605e5713f8ac7baa71ca701394eaa086d'
    'target.spm'             = '745998e51ba5b058e38b7ac7765c25c43ed5c1c39cc92b27163b9b2e323c9d7c'
    'README.md'              = '5d836a787072c331d07fdf3518a5f5356a5b492d349e801a2f5c985bfdc52fac'
}
foreach ($name in $files.Keys) {
    $file = Get-EngineFile $name "$base/$name" $files[$name]
    Copy-Item -LiteralPath $file -Destination $model
}

$apache = Get-EngineFile 'LICENSE-APACHE-2.0.txt' 'https://www.apache.org/licenses/LICENSE-2.0.txt' 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30'
$ct2 = Get-EngineFile 'LICENSE-CTranslate2.txt' 'https://raw.githubusercontent.com/OpenNMT/CTranslate2/v4.9.5/LICENSE' '54aa79d9fe3c09e67a16dcd95b9e88676405a6ec174efda31036983cf7672ecb'
Copy-Item -LiteralPath $apache, $ct2 -Destination $notices
@"
OPUS-MT by the University of Helsinki
https://huggingface.co/Helsinki-NLP/opus-mt-en-ru
INT8 conversion by sankity, distributed without further changes
https://huggingface.co/sankity/opus-mt-en-ru-ct2-int8/tree/$revision
See model/README.md for conversion details and attribution.
Apache-2.0 as declared by the upstream checkpoint. CC BY 4.0 where applicable.
https://creativecommons.org/licenses/by/4.0/

CTranslate2 4.9.5 (MIT) https://github.com/OpenNMT/CTranslate2
SentencePiece 0.2.3 (Apache-2.0) https://github.com/google/sentencepiece
Python 3.12.10, NumPy 2.3.5 and PyYAML 6.0.5 retain their bundled license files.
"@ | Set-Content -LiteralPath (Join-Path $notices 'SOURCES.txt') -Encoding utf8

Copy-Item -LiteralPath (Join-Path $root 'worker/translate.py') -Destination $engine
Write-Output "Локальный переводчик подготовлен в $engine"
