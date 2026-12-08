# Renders Ember's app icon (rounded ember-gradient square with a white "E") at all standard sizes
# and packs them as PNG entries into a single .ico (supported since Windows Vista).
param([string]$Out)
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.Clear([System.Drawing.Color]::Transparent)
  $r = [Math]::Max(3, $s * 0.22); $d = $r * 2; $m = [Math]::Max(0, [Math]::Floor($s * 0.03))
  $rect = New-Object System.Drawing.RectangleF $m, $m, ($s - 2*$m), ($s - 2*$m)
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90); $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
  $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90); $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90); $path.CloseFigure()
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255,255,138,61)), ([System.Drawing.Color]::FromArgb(255,230,46,30)), 60
  $g.FillPath($brush, $path)
  $font = New-Object System.Drawing.Font 'Segoe UI', ($s * 0.62), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
  $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
  $textRect = New-Object System.Drawing.RectangleF 0, ($s * 0.02), $s, $s
  $g.DrawString('E', $font, [System.Drawing.Brushes]::White, $textRect, $fmt)
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  if ($s -eq 256) { [IO.File]::WriteAllBytes(($Out -replace '\.ico$', '-256.png'), $ms.ToArray()) }
  $pngs += ,@($s, $ms.ToArray())
}
# ICO: ICONDIR (6 bytes) + ICONDIRENTRY (16 bytes each) + image data
$fs = [IO.File]::Create($Out); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) { $s = $p[0]; $len = $p[1].Length
  $w.Write([byte]($(if ($s -ge 256) {0} else {$s}))); $w.Write([byte]($(if ($s -ge 256) {0} else {$s})))
  $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset); $offset += $len }
foreach ($p in $pngs) { $w.Write($p[1]) }
$w.Close(); "wrote $Out ($((Get-Item $Out).Length) bytes, $($pngs.Count) sizes)"
