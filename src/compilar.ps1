# Crea Despeja.exe con el compilador que ya trae Windows. No instala nada.
param($out = (Join-Path (Split-Path $PSScriptRoot) 'Despeja.exe'))
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$ico = Join-Path $PSScriptRoot 'despeja.ico'

if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 256, 256
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    # Cuadro redondeado con la barra del disco: usado, basura y libre
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc(8, 8, 96, 96, 180, 90); $p.AddArc(152, 8, 96, 96, 270, 90)
    $p.AddArc(152, 152, 96, 96, 0, 90); $p.AddArc(8, 152, 96, 96, 90, 90); $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#25313D'))), $p)
    $rows = @(@('#E8590C', 44, 62, 168), @('#F2B84B', 44, 110, 112), @('#DCE2E8', 44, 158, 56))
    foreach ($r in $rows) { $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($r[0]))), $r[1], $r[2], $r[3], 34) }
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $png = $ms.ToArray()
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
    $w.Write([byte[]](0, 0, 0, 0)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write($png)
    $w.Close(); $g.Dispose(); $bmp.Dispose()
}

& "$net\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe "/out:$out" `
    "/win32icon:$ico" "/win32manifest:$PSScriptRoot\app.manifest" "/resource:$PSScriptRoot\window.xaml,window.xaml" `
    "/r:$net\WPF\PresentationFramework.dll" "/r:$net\WPF\PresentationCore.dll" "/r:$net\WPF\WindowsBase.dll" `
    "/r:$net\System.Xaml.dll" "/r:$net\System.ServiceProcess.dll" `
    "$PSScriptRoot\Cleaner.cs" "$PSScriptRoot\Catalog.cs" "$PSScriptRoot\Folders.cs" "$PSScriptRoot\Ui.cs"
if ($LASTEXITCODE) { throw 'No se pudo compilar.' }
Get-Item $out | Select-Object Name, Length
