# 音樂讓路：編譯並執行測試。用 Windows 內建的 C# 編譯器，不用另外安裝東西。
# 用法：在 windows 資料夾按右鍵「用 PowerShell 執行」，或執行 powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$meta = Join-Path $env:WINDIR 'System32\WinMetadata'
if (-not (Test-Path $csc)) { throw "找不到 C# 編譯器：$csc" }

$out = Join-Path $here 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$src = Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$refs = @(
  "/r:$meta\Windows.Media.winmd",
  "/r:$meta\Windows.Foundation.winmd",
  "/r:$fw\System.Runtime.dll",
  '/r:System.Windows.Forms.dll',
  '/r:System.Drawing.dll'
)

Write-Host '編譯測試…'
$testExe = Join-Path $out 'LogicTests.exe'
& $csc /nologo /utf8output /codepage:65001 /platform:x64 /main:LogicTests "/out:$testExe" @refs @src (Join-Path $here 'tests\LogicTests.cs')
if ($LASTEXITCODE -ne 0) { throw '測試編譯失敗' }

Write-Host '執行測試…'
& $testExe
if ($LASTEXITCODE -ne 0) { throw '測試沒有全部通過' }

Write-Host '編譯程式…'
$exe = Join-Path $out 'MusicYield.exe'
& $csc /nologo /utf8output /codepage:65001 /platform:x64 /target:winexe /optimize+ "/out:$exe" @refs @src
if ($LASTEXITCODE -ne 0) { throw '程式編譯失敗' }
Write-Host "完成：$exe"
