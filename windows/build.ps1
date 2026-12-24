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
  '/r:System.Drawing.dll',
  '/r:System.Xml.dll'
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
$new = Join-Path $out 'MusicYield.new.exe'
$old = Join-Path $out 'MusicYield.old.exe'
& $csc /nologo /utf8output /codepage:65001 /platform:x64 /target:winexe /optimize+ "/out:$new" @refs @src
if ($LASTEXITCODE -ne 0) { throw '程式編譯失敗，正在執行的舊版沒有動到' }

# 換上新版。舊版正在跑就先換檔案、再關掉舊的、馬上開新的，不會留下「關了卻沒開回來」的情況
$running = @(Get-Process MusicYield -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe -or $_.Path -eq $old })
if (Test-Path $exe) { Move-Item -LiteralPath $exe -Destination $old -Force }
Move-Item -LiteralPath $new -Destination $exe
if ($running.Count -gt 0) {
  $running | Stop-Process -Force
  $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
  Start-Process $exe
  for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    $now = @(Get-CimInstance Win32_Process -Filter "Name='MusicYield.exe'" | Where-Object { $_.CommandLine -match '--auto' })
    if ($now.Count -gt 0) { break }
  }
  if ($now.Count -gt 0) { Write-Host '已換成新版並重新啟動（由工作排程器看著，被關掉會自動恢復）' }
  elseif (Get-Process MusicYield -ErrorAction SilentlyContinue) { Write-Warning '已重新啟動，但沒有設定自動恢復。請在圖示選單勾選「開機自動執行，被關掉會自動恢復」。' }
  else { throw '新版沒有成功啟動，請看 bin\log.txt' }
}
if (Test-Path $old) { Remove-Item -LiteralPath $old -ErrorAction SilentlyContinue }
Write-Host "完成：$exe"
