param([string]$OutputDir = (Join-Path $PSScriptRoot '便携版'),[string]$TestEntry = '')
$ErrorActionPreference = 'Stop'
$base = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
if ($base -notmatch 'Framework') { $base = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319' }
$dotnet = (Get-Command dotnet.exe).Source
$sdk = Get-ChildItem -Directory (Join-Path (Split-Path -Parent $dotnet) 'sdk') | Where-Object { Test-Path (Join-Path $_.FullName 'Roslyn\bincore\csc.dll') } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$csc = Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll'
$refs = @('mscorlib','System','System.Core','System.Xaml','System.Xml','System.Runtime.Serialization','System.Drawing','System.Windows.Forms','Microsoft.CSharp','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework')
$refs += @('System.Net.Http','System.IO.Compression')
$source = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })
if (!(Test-Path -LiteralPath $OutputDir)) { [void](New-Item -ItemType Directory -Path $OutputDir) }
$target = 'winexe'
$name = '桌面便签'
$entry = 'Program'
if ($TestEntry) {
  $name = $TestEntry
  $entry = $TestEntry
  $target = 'exe'
  $source += (Join-Path $PSScriptRoot "tests\$TestEntry.cs")
  if ($TestEntry -eq 'DesktopTests') { $refs += @('WPF\UIAutomationTypes','WPF\UIAutomationClient') }
}
$dest = Join-Path $OutputDir ($name+'.exe')
$opts = @('/nologo','/noconfig','/nostdlib+','/deterministic+','/utf8output','/codepage:65001','/optimize+','/langversion:7.3','/platform:anycpu',"/target:$target","/out:$dest","/main:DeskNotes.$entry","/win32manifest:$PSScriptRoot\src\app.manifest","/win32icon:$PSScriptRoot\src\notes.ico")
foreach ($ref in $refs) { $opts += '/reference:' + (Join-Path $base "$ref.dll") }
& $dotnet $csc @opts @source
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
Get-Item -LiteralPath $dest | Format-List FullName,Length
