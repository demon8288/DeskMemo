$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
function New-NoteIcon([string]$Path) {
 $entries = @()
 foreach ($size in @(16,20,24,32,40,48,64,128,256)) {
  $bmp = New-Object Drawing.Bitmap $size, $size
  $g=[Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode='AntiAlias'
  $g.ScaleTransform($size/64.0,$size/64.0)
  $border=New-Object Drawing.Drawing2D.GraphicsPath
  $border.AddArc(4,3,20,20,180,90)
  $border.AddArc(40,3,20,20,270,90)
  $border.AddLine(60,13,60,42)
  $border.AddLine(60,42,42,60)
  $border.AddArc(4,40,20,20,90,90)
  $border.CloseFigure()
  $fill=New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.Rectangle]::new(0,3,64,58)),([Drawing.Color]::FromArgb(255,237,134)),([Drawing.Color]::FromArgb(255,185,51)),90.0
  $g.FillPath($fill,$border)
  $g.DrawPath([Drawing.Pen]::new([Drawing.Color]::FromArgb(220,153,39),1.5),$border)
  $g.FillPolygon([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255,247,209)),[Drawing.Point[]]@([Drawing.Point]::new(41,41),[Drawing.Point]::new(59,41),[Drawing.Point]::new(41,59)))
  $pen=New-Object Drawing.Pen ([Drawing.Color]::FromArgb(43,67,75)),5.8
  $pen.StartCap='Round'
  $pen.EndCap='Round'
  $g.DrawLine($pen,18,29,26,37)
  $g.DrawLine($pen,26,37,44,18)
  $stream=New-Object IO.MemoryStream
  $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
  $entries += [PSCustomObject]@{Size=$size;Data=$stream.ToArray()}
  $stream.Dispose();$pen.Dispose();$fill.Dispose();$border.Dispose();$g.Dispose();$bmp.Dispose()
 }
 $file=[IO.File]::Create($Path)
 $writer=[IO.BinaryWriter]::new($file)
 try {
   $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$entries.Count)
   $offset=6+16*$entries.Count
   foreach($e in $entries){
     $writer.Write([byte]($e.Size%256));$writer.Write([byte]($e.Size%256))
     $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]32)
     $writer.Write([int]$e.Data.Length);$writer.Write([int]$offset)
     $offset+=$e.Data.Length
   }
   foreach($e in $entries){$writer.Write([byte[]]$e.Data)}
 }finally{$writer.Dispose();$file.Dispose()}
}
New-NoteIcon (Join-Path $PSScriptRoot 'notes.ico')
