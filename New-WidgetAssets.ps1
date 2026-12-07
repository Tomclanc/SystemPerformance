param(
    [Parameter(Mandatory)][string]$CardPath,
    [Parameter(Mandatory)][string]$AssetDirectory
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$card = Get-Content -LiteralPath $CardPath -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force $AssetDirectory | Out-Null

function Write-Label($Graphics, [string]$Text, [float]$X, [float]$Y, [float]$Size, [string]$Color, [bool]$Bold = $false) {
    $style = if ($Bold) { [Drawing.FontStyle]::Bold } else { [Drawing.FontStyle]::Regular }
    $font = [Drawing.Font]::new('Microsoft YaHei UI', $Size, $style, [Drawing.GraphicsUnit]::Pixel)
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Color))
    try { $Graphics.DrawString($Text, $font, $brush, $X, $Y) }
    finally { $brush.Dispose(); $font.Dispose() }
}

foreach ($asset in @{ StoreLogo = 50; Square44x44Logo = 44; Square150x150Logo = 150 }.GetEnumerator()) {
    $size = $asset.Value
    $icon = [Drawing.Bitmap]::new($size, $size)
    $canvas = [Drawing.Graphics]::FromImage($icon)
    $canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $background = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#2068BA'))
    $pen = [Drawing.Pen]::new([Drawing.Color]::White, $size * 0.07)
    try {
        $canvas.FillEllipse($background, $size * 0.06, $size * 0.06, $size * 0.88, $size * 0.88)
        $points = [Drawing.PointF[]]@(
            [Drawing.PointF]::new($size * 0.2, $size * 0.55)
            [Drawing.PointF]::new($size * 0.38, $size * 0.55)
            [Drawing.PointF]::new($size * 0.48, $size * 0.32)
            [Drawing.PointF]::new($size * 0.61, $size * 0.69)
            [Drawing.PointF]::new($size * 0.73, $size * 0.48)
            [Drawing.PointF]::new($size * 0.81, $size * 0.48)
        )
        $canvas.DrawLines($pen, $points)
        $icon.Save((Join-Path $AssetDirectory "$($asset.Key).png"), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $pen.Dispose(); $background.Dispose(); $canvas.Dispose(); $icon.Dispose() }
}

$preview = [Drawing.Bitmap]::new(600, 600)
$graphics = [Drawing.Graphics]::FromImage($preview)
$graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$graphics.Clear([Drawing.ColorTranslator]::FromHtml('#2E2E2E'))
Write-Label $graphics '系统性能' 33 34 29 '#F7F9FC'
for ($row = 0; $row -lt 2; $row++) {
    $top = 100 + 208 * $row
    for ($column = 0; $column -lt 2; $column++) {
        $left = 33 + 276 * $column
        $elements = $card.body[$row].columns[$column].items
        Write-Label $graphics $elements[0].text $left ($top + 7) 22 '#D7D7D7'
        Write-Label $graphics $elements[1].text $left ($top + 42) 36 '#F7F9FC' $true
        Write-Label $graphics $elements[2].text $left ($top + 93) 21 '#D7D7D7'
        $bytes = [Convert]::FromBase64String($elements[3].url.Split(',')[1])
        $stream = [IO.MemoryStream]::new($bytes)
        $image = [Drawing.Image]::FromStream($stream)
        try { $graphics.DrawImage($image, $left, ($top + 125), 252, 59) }
        finally { $image.Dispose(); $stream.Dispose() }
    }
}
Write-Label $graphics $card.body[2].text 33 533 21 '#D7D7D7'
$preview.Save((Join-Path $AssetDirectory 'Preview.png'), [Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$preview.Dispose()
