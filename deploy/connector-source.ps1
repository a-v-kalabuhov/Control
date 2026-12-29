# Исходники коммита коннектора вместе с submodule: git archive их не включает.
function Export-ConnectorSource {
    param([string]$Repo, [string]$Commit, [string]$Destination)
    New-Item -ItemType Directory -Force $Destination | Out-Null
    git -C $Repo archive --format=zip -o "$Destination.zip" $Commit
    Expand-Archive "$Destination.zip" $Destination -Force
    Remove-Item "$Destination.zip"
    foreach ($line in (git -C $Repo ls-tree -r $Commit)) {
        if ($line -notmatch '^160000 commit (?<sha>[0-9a-f]{40})\t(?<path>.+)$') { continue }
        $sha = $Matches.sha; $path = $Matches.path; $sub = Join-Path $Repo $path
        # Без .git внутри команда git -C молча работала бы с самим репозиторием коннектора.
        $found = Test-Path (Join-Path $sub ".git")
        if ($found) {
            $PSNativeCommandUseErrorActionPreference = $false
            git -C $sub cat-file -e "$sha^{commit}" 2>$null
            $found = $LASTEXITCODE -eq 0
            $PSNativeCommandUseErrorActionPreference = $true
        }
        if (-not $found) {
            throw "Submodule '$path' ($sha) не загружен. Переключите '$Repo' на нужную ветку и выполните: git -C `"$Repo`" submodule update --init"
        }
        $zip = "$Destination-sub.zip"
        git -C $sub archive --format=zip -o $zip $sha
        Expand-Archive $zip (Join-Path $Destination $path) -Force
        Remove-Item $zip
    }
}

# Сборка из рабочей папки берёт тот submodule, который лежит на диске: он обязан совпадать с закреплённым.
function Assert-ConnectorSubmodules {
    param([string]$Repo)
    foreach ($line in (git -C $Repo submodule status)) {
        # Префикс: '-' не загружен, '+' не тот коммит, 'U' конфликт слияния.
        if ($line -cmatch '^[-+U]') {
            throw "Submodule не совпадает с закреплённым: '$($line.Trim())'. Выполните: git -C `"$Repo`" submodule update --init"
        }
    }
}
