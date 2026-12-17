param([switch]$Check,[switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$sdk = (dotnet --list-sdks | Select-Object -Last 1)
if ($sdk -notmatch '^(\S+) \[(.+)\]') {throw 'Install a .NET SDK (8 or later)'}
$compiler = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$refs = @('mscorlib','System','System.Core','System.Xaml','System.Xml','System.Drawing','System.Windows.Forms','PresentationCore','PresentationFramework','WindowsBase','System.IO.Compression','System.Runtime.Serialization') | ForEach-Object { "/reference:$framework\$_.dll" }
$opts = @('/noconfig','/nostdlib','/langversion:latest','/nologo','/platform:x64','/optimize+','/unsafe','/resource:Plugins\Unreal.py,Unreal.py','/resource:Plugins\Blender.py,Blender.py','/resource:Plugins\Worker.py,Worker.py','/deterministic','/codepage:65001')
if ($Check) {
  dotnet $compiler @opts @refs '/target:exe' '/out:Check.exe' 'Index.cs' 'Check.cs'
} else {
  $sources = @('Index.cs','Query.cs','Main.cs','Charts.cs','Recycle.cs','Removal.cs','AssetReader.cs','UnitySummary.cs','ModelReader.cs','Studio.cs','Plugins.cs','Media.cs','Player.cs','PreviewCache.cs','TextView.cs')
  if ($Test) {
    dotnet $compiler @opts @refs '/target:exe' '/define:TEST' '/main:DiskScan.AssetTests' '/out:AssetTests.exe' '/resource:Main.xaml,Main.xaml' @sources 'AssetTests.cs'
  } else {
    dotnet $compiler @opts @refs '/target:winexe' '/win32manifest:app.manifest' '/win32icon:DiskScan.ico' '/out:DiskScan.exe' '/resource:Main.xaml,Main.xaml' @sources
  }
}
if ($LASTEXITCODE -ne 0) {throw 'Compilation failed'}
