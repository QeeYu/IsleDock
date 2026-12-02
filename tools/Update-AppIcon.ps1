$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase, PresentationCore

$resources = Join-Path $PSScriptRoot '../src/QingzhouDock/Resources'
[xml] $svg = Get-Content -Raw -LiteralPath (Join-Path $resources 'IsleDock.svg')
$drawing = [Windows.Media.DrawingVisual]::new()
$context = $drawing.RenderOpen()
try {
    foreach ($node in $svg.DocumentElement.ChildNodes) {
        if ($node.LocalName -ne 'path') { continue }
        $color = [Windows.Media.ColorConverter]::ConvertFromString($node.GetAttribute('fill'))
        $brush = [Windows.Media.SolidColorBrush]::new($color)
        $context.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse($node.GetAttribute('d')))
    }
} finally {
    $context.Close()
}

$images = [System.Collections.Generic.List[byte[]]]::new()
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
foreach ($size in $sizes) {
    $visual = [Windows.Media.ContainerVisual]::new()
    $visual.Transform = [Windows.Media.ScaleTransform]::new($size / 64.0, $size / 64.0)
    $copy = [Windows.Media.DrawingVisual]::new()
    $render = $copy.RenderOpen()
    try { $render.DrawDrawing($drawing.Drawing) } finally { $render.Close() }
    [void] $visual.Children.Add($copy)
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        $images.Add($stream.ToArray())
    } finally { $stream.Dispose() }
}

$icon = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $resources 'IsleDock.ico')))
try {
    $icon.Write([uint16]0)
    $icon.Write([uint16]1)
    $icon.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($index = 0; $index -lt $sizes.Count; $index++) {
        $dimension = [byte]($sizes[$index] % 256)
        $icon.Write($dimension)
        $icon.Write($dimension)
        $icon.Write([uint16]0)
        $icon.Write([uint16]1)
        $icon.Write([uint16]32)
        $icon.Write([uint32]$images[$index].Length)
        $icon.Write([uint32]$offset)
        $offset += $images[$index].Length
    }
    foreach ($image in $images) { $icon.Write($image) }
} finally { $icon.Dispose() }
