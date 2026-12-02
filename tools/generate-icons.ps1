[CmdletBinding()]
param(
  [string]$SvgPath = "assets/speakerphone.svg",
  [string]$LightOutputPath = "src/MiniAec/Assets/icon.ico",
  [string]$DarkOutputPath = "src/MiniAec/Assets/tray-dark.ico"
)

$ErrorActionPreference = "Stop"

function Resolve-RepositoryPath {
  param([Parameter(Mandatory)][string]$Path)

  $repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
  if ([System.IO.Path]::IsPathRooted($Path)) {
    return [System.IO.Path]::GetFullPath($Path)
  }

  return [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot $Path))
}

function New-IconPng {
  param(
    [Parameter(Mandatory)][System.Collections.Generic.List[System.Windows.Media.Geometry]]$Geometries,
    [Parameter(Mandatory)][System.Windows.Rect]$VisibleBounds,
    [Parameter(Mandatory)][int]$Size,
    [Parameter(Mandatory)][System.Windows.Media.Pen]$Pen
  )

  $padding = [math]::Max(1.0, $Size * 0.06)
  $drawableWidth = [math]::Max(1.0, $Size - (2.0 * $padding))
  $drawableHeight = [math]::Max(1.0, $Size - (2.0 * $padding))
  $scale = [math]::Min(
    $drawableWidth / $VisibleBounds.Width,
    $drawableHeight / $VisibleBounds.Height
  )
  $offsetX = (($Size - ($VisibleBounds.Width * $scale)) / 2.0) - ($VisibleBounds.X * $scale)
  $offsetY = (($Size - ($VisibleBounds.Height * $scale)) / 2.0) - ($VisibleBounds.Y * $scale)

  $visual = [System.Windows.Media.DrawingVisual]::new()
  $drawingContext = $visual.RenderOpen()
  $matrix = [System.Windows.Media.Matrix]::new($scale, 0.0, 0.0, $scale, $offsetX, $offsetY)
  $transform = [System.Windows.Media.MatrixTransform]::new($matrix)
  $transform.Freeze()
  $drawingContext.PushTransform($transform)

  foreach ($geometry in $Geometries) {
    $drawingContext.DrawGeometry($null, $Pen, $geometry)
  }

  $drawingContext.Pop()
  $drawingContext.Close()

  $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new(
    $Size,
    $Size,
    96,
    96,
    [System.Windows.Media.PixelFormats]::Pbgra32
  )
  $bitmap.Render($visual)

  $memoryStream = [System.IO.MemoryStream]::new()
  try {
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $encoder.Save($memoryStream)
    return ,$memoryStream.ToArray()
  } finally {
    $memoryStream.Dispose()
  }
}

function Write-IcoFile {
  param(
    [Parameter(Mandatory)][object[]]$Images,
    [Parameter(Mandatory)][string]$Path
  )

  $outputDirectory = Split-Path -Parent $Path
  New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

  $memoryStream = [System.IO.MemoryStream]::new()
  $writer = [System.IO.BinaryWriter]::new($memoryStream)
  try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$Images.Count)

    $imageOffset = 6 + (16 * $Images.Count)
    foreach ($image in $Images) {
      $dimension = if ($image.Size -ge 256) { 0 } else { [byte]$image.Size }
      $writer.Write([byte]$dimension)
      $writer.Write([byte]$dimension)
      $writer.Write([byte]0)
      $writer.Write([byte]0)
      $writer.Write([uint16]1)
      $writer.Write([uint16]32)
      $writer.Write([uint32]$image.Bytes.Length)
      $writer.Write([uint32]$imageOffset)
      $imageOffset += $image.Bytes.Length
    }

    foreach ($image in $Images) {
      $writer.Write($image.Bytes)
    }

    $writer.Flush()
    [System.IO.File]::WriteAllBytes($Path, $memoryStream.ToArray())
  } finally {
    $writer.Dispose()
    $memoryStream.Dispose()
  }
}

function Build-IcoFromSvg {
  param(
    [Parameter(Mandatory)][System.Collections.Generic.List[System.Windows.Media.Geometry]]$Geometries,
    [Parameter(Mandatory)][int[]]$Sizes,
    [Parameter(Mandatory)][System.Windows.Media.Color]$Color,
    [Parameter(Mandatory)][double]$StrokeWidth,
    [Parameter(Mandatory)][string]$OutputPath
  )

  $brush = [System.Windows.Media.SolidColorBrush]::new($Color)
  $brush.Freeze()
  $pen = [System.Windows.Media.Pen]::new($brush, $StrokeWidth)
  $pen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
  $pen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
  $pen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
  $pen.Freeze()

  $visibleBounds = $null
  foreach ($geometry in $Geometries) {
    $bounds = $geometry.GetRenderBounds($pen)
    if ($null -eq $visibleBounds) {
      $visibleBounds = $bounds
    } else {
      $visibleBounds = [System.Windows.Rect]::Union($visibleBounds, $bounds)
    }
  }

  $images = foreach ($size in $Sizes) {
    [pscustomobject]@{
      Size = $size
      Bytes = New-IconPng -Geometries $Geometries -VisibleBounds $visibleBounds -Size $size -Pen $pen
    }
  }

  Write-IcoFile -Images $images -Path $OutputPath
}

Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$resolvedSvgPath = Resolve-RepositoryPath $SvgPath
$resolvedLightPath = Resolve-RepositoryPath $LightOutputPath
$resolvedDarkPath = Resolve-RepositoryPath $DarkOutputPath

$svgText = [System.IO.File]::ReadAllText($resolvedSvgPath)
$xml = [System.Xml.XmlDocument]::new()
$xml.XmlResolver = $null
$xml.LoadXml($svgText)

$pathNodes = $xml.SelectNodes("//*[local-name()='path']")
$geometries = [System.Collections.Generic.List[System.Windows.Media.Geometry]]::new()
foreach ($pathNode in $pathNodes) {
  $pathData = $pathNode.GetAttribute("d")
  $pathStroke = $pathNode.GetAttribute("stroke")
  if ([string]::IsNullOrWhiteSpace($pathData) -or $pathStroke -eq "none") {
    continue
  }
  $geometries.Add([System.Windows.Media.Geometry]::Parse($pathData))
}

if ($geometries.Count -lt 3) {
  throw "The icon source does not contain the expected speakerphone line work."
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$renderStrokeWidth = 1.9

Build-IcoFromSvg `
  -Geometries $geometries `
  -Sizes $sizes `
  -Color ([System.Windows.Media.Color]::FromRgb(0x1A, 0x1A, 0x1A)) `
  -StrokeWidth $renderStrokeWidth `
  -OutputPath $resolvedLightPath

Build-IcoFromSvg `
  -Geometries $geometries `
  -Sizes $sizes `
  -Color ([System.Windows.Media.Color]::FromRgb(0xF3, 0xF3, 0xF3)) `
  -StrokeWidth $renderStrokeWidth `
  -OutputPath $resolvedDarkPath

foreach ($path in @($resolvedLightPath, $resolvedDarkPath)) {
  $header = [System.IO.File]::ReadAllBytes($path)
  $count = [BitConverter]::ToUInt16($header, 4)
  if ($count -ne $sizes.Count) {
    throw "Generated ICO $path expected $($sizes.Count) frames, got $count."
  }
  Write-Output "Generated $path ($count frames: $($sizes -join ', '))"
}
