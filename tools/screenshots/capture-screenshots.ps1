#requires -Version 7.0
<#
.SYNOPSIS
    使用真实 WPF 控件和内存示例数据生成中英文、深浅主题的 24 张产品截图。
.DESCRIPTION
    在 Windows 上使用 .NET 8 SDK 和 PowerShell 7 运行。无需启动产品或访问用户数据。
    布局、命中测试以及曲线像素检查全部通过后才更新目标目录。
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\docs\assets\screenshots'),
    [string]$ArtifactsPath = (Join-Path $PSScriptRoot '..\..\.dsh-dev\showcase')
)

$ErrorActionPreference = 'Stop'
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$ArtifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
$project = Join-Path $PSScriptRoot '..\..\tests\NetSpeedTest.Tests\NetSpeedTest.Tests.csproj'
$staging = Join-Path ([IO.Path]::GetFullPath($ArtifactsPath)) ("render-" + [guid]::NewGuid().ToString('N'))
$previous = $env:NST_UI_PREVIEW_DIR
try {
    $env:NST_UI_PREVIEW_DIR = $staging
    $filter = '(FullyQualifiedName~Home_uses_one_localized|FullyQualifiedName~Live_metrics_use_real|FullyQualifiedName~Actual_embedded_pages)&DisplayName~1280x720'
    dotnet test $project -c Release --artifacts-path $ArtifactsPath --filter $filter
    if ($LASTEXITCODE -ne 0) { throw "WPF 渲染验证失败 ($LASTEXITCODE)" }

    $images = foreach ($lang in 'zh-CN', 'en-US') {
        foreach ($theme in 'dark', 'light') {
            foreach ($page in 'home', 'running', 'history', 'settings', 'tools', 'server') {
                $file = Get-Item -LiteralPath (Join-Path $staging "$page-1280x720-$theme-$lang.png")
                $name = "$page-$($lang.Substring(0, 2))-$theme.png"
                [pscustomobject]@{ Source = $file.FullName; Name = $name }
            }
        }
    }
    [IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
    foreach ($image in $images) {
        Copy-Item -LiteralPath $image.Source -Destination (Join-Path $OutputDirectory $image.Name) -Force
    }
    Write-Host "已生成 $($images.Count) 张截图 → $OutputDirectory"
}
finally {
    $env:NST_UI_PREVIEW_DIR = $previous
    if (Test-Path -LiteralPath $staging) {
        Get-ChildItem -LiteralPath $staging -Filter '*.png' -File | Remove-Item
        [IO.Directory]::Delete($staging)
    }
}
