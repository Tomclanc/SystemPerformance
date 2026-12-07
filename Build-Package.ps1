param([string]$MakeAppx)

$ErrorActionPreference = 'Stop'
if (-not $MakeAppx) {
    $tool = Get-Command makeappx.exe -ErrorAction SilentlyContinue
    if ($tool) {
        $MakeAppx = $tool.Source
    } else {
        $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        $tool = Get-ChildItem -Path (Join-Path $sdk '*\x64\makeappx.exe') -File -ErrorAction SilentlyContinue |
            Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
            Select-Object -First 1
        if (-not $tool) {
            throw '未找到 MakeAppx.exe。请安装 Windows SDK 或通过 -MakeAppx 指定路径。'
        }
        $MakeAppx = $tool.FullName
    }
}

$artifacts = Join-Path $PSScriptRoot 'artifacts'
$stage = Join-Path $artifacts ('stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    $project = Join-Path $PSScriptRoot 'SystemPerformance.csproj'
    dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw '构建失败。' }

    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.xml'),(Join-Path $PSScriptRoot 'LICENSE-Microsoft.txt') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Assets'),(Join-Path $PSScriptRoot 'Public') -Destination $stage -Recurse
    $package = Join-Path $artifacts 'SystemPerformance-x64.msix'
    & $MakeAppx pack /d $stage /p $package /o
    if ($LASTEXITCODE -ne 0) { throw 'MSIX 打包失败。' }
    Get-Item -LiteralPath $package
} finally {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    $resolvedRoot = (Resolve-Path -LiteralPath $artifacts).Path
    if ((Split-Path -Path $resolvedStage -Parent) -eq $resolvedRoot -and
        (Split-Path -Path $resolvedStage -Leaf) -match '^stage-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
