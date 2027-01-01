#requires -Version 7.0
param(
    [string] $Branch,
    [string] $PullRequestTitle
)

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $files = @(git -c core.quotepath=false ls-files)
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось прочитать индекс Git.' }

    if ($Branch) {
        if ($Branch -cnotmatch '^(LST-[1-9][0-9]*)--([a-z0-9]+(?:-[a-z0-9]+)*)$') {
            throw "Неверное имя ветки задачи — $Branch"
        }
        $ticket = $Matches[1]
        $slug = $Matches[2].Replace('-', '_').ToUpperInvariant()
        $report = "docs/${ticket}_${slug}.md"
        if ($report -cnotin $files) { throw "Нет отчёта $report" }
        if ($PSBoundParameters.ContainsKey('PullRequestTitle') -and
            $PullRequestTitle -cnotmatch "^$ticket \S") {
            throw "Заголовок PR должен начинаться с $ticket и описывать результат"
        }
    }

    $documents = @($files | Where-Object { $_ -like '*.md' })
    if ('README.md' -cnotin $documents) { throw 'Нет README.md' }
    $links = 0
    foreach ($path in $documents) {
        $text = Get-Content -LiteralPath $path -Raw -Encoding utf8
        if ([string]::IsNullOrWhiteSpace($text)) { throw "Пустой документ $path" }
        foreach ($link in [regex]::Matches($text, '\]\(([^)\s]+)\)')) {
            $target = $link.Groups[1].Value.Split('#')[0]
            if (!$target -or $target -match '^(https?://|mailto:)') { continue }
            $file = [IO.Path]::GetFullPath($target, (Split-Path (Resolve-Path -LiteralPath $path).Path))
            $relative = [IO.Path]::GetRelativePath($PWD.Path, $file).Replace('\', '/')
            if ($relative -cnotin $files -or !(Test-Path -LiteralPath $file -PathType Leaf)) {
                throw "Ссылка из $path ведёт к отсутствующему файлу $target"
            }
            $links++
        }
    }
    Write-Output "Проверено документов — $($documents.Count), локальных ссылок — $links."
}
finally {
    Pop-Location
}
