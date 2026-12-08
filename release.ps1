param(
    [Parameter(Mandatory=$true)]
    [string]$Version  # 例: "1.0.1" ("v"なしで指定)
)

$csprojPath = "ComicPdfToEpub\ComicPdfToEpub.csproj"
$tagName = "v$Version"

# 1. .csproj 内の <Version>...</Version> を書き換え
$content = Get-Content $csprojPath -Raw -Encoding UTF8
$updated = $content -replace '<Version>.*?</Version>', "<Version>$Version</Version>"
Set-Content $csprojPath $updated -Encoding UTF8 -NoNewline

# 2. 変更をコミットしてタグを付与
git add $csprojPath
git commit -m "Bump version to $tagName"
git tag -a $tagName -m "Release $tagName"

# 3. コミットとタグをリモート（GitHub）へプッシュ
git push origin HEAD
git push origin $tagName

Write-Host "==> バージョン $Version の更新とタグ $tagName のプッシュが完了しました。" -ForegroundColor Green