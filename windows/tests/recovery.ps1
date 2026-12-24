# 音樂讓路：故意弄壞正在執行的程式，確認它會自己恢復。會讓音樂讓路中斷幾十秒，約 3～4 分鐘跑完。
# 用法：先執行過 build.ps1 並勾選「開機自動執行，被關掉會自動恢復」，再執行
#   powershell -ExecutionPolicy Bypass -File windows\tests\recovery.ps1
$ErrorActionPreference = 'Stop'
$bin = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'bin'
$exe = Join-Path $bin 'MusicYield.exe'
$flag = Join-Path $bin 'exited-by-user.txt'
$log = Join-Path $bin 'log.txt'
$script:failed = 0

Add-Type -Namespace Native -Name Thread -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern System.IntPtr OpenThread(int access, bool inherit, int id);
[DllImport("kernel32.dll")] public static extern int SuspendThread(System.IntPtr h);
'@

# 只看由工作排程器啟動的那個（--auto）；手動打開的只負責交接，馬上就會關掉
function Get-Helper { @(Get-CimInstance Win32_Process -Filter "Name='MusicYield.exe'" | Where-Object { $_.ExecutablePath -eq $exe -and $_.CommandLine -match '--auto' })[0] }
function Write-Check($ok, $name) { if ($ok) { "  通過  $name" } else { $script:failed++; "  失敗  $name" } }
# 等到新的一個出現，回傳花了幾秒；逾時回傳 -1
function Wait-Helper($notPid, $timeout) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  while ($sw.Elapsed.TotalSeconds -lt $timeout) {
    $p = Get-Helper
    if ($p -and $p.ProcessId -ne $notPid) { return [math]::Round($sw.Elapsed.TotalSeconds, 1) }
    Start-Sleep -Milliseconds 500
  }
  return -1
}

$p = Get-Helper
if (-not $p) { throw '音樂讓路沒有在執行，請先打開它' }
schtasks.exe /query /tn MusicYield | Out-Null
if ($LASTEXITCODE -ne 0) { throw '還沒設定自動恢復，請在圖示選單勾選「開機自動執行，被關掉會自動恢復」' }

try {
  '1. 被別的程式強制關掉'
  $was = $p.ProcessId
  Stop-Process -Id $was -Force
  $s = Wait-Helper $was 75
  Write-Check ($s -ge 0) "自動開回來（花了 $s 秒）"

  '2. 使用者自己按「結束」'
  Start-Sleep -Seconds 3
  $was = (Get-Helper).ProcessId
  Set-Content -LiteralPath $flag -Value 'test' -Encoding UTF8
  Stop-Process -Id $was -Force
  # 排程在每分鐘的第 0 秒檢查，等它檢查過一次
  Start-Sleep -Seconds (60 - (Get-Date).Second + 6)
  Write-Check (-not (Get-Helper)) '檢查過了也不會硬開回來'

  '3. 從別的程式裡打開'
  Start-Process $exe
  $s = Wait-Helper $was 20
  $p = Get-Helper
  $parent = if ($p) { (Get-CimInstance Win32_Process -Filter "ProcessId=$($p.ParentProcessId)").Name } else { '沒有啟動' }
  Write-Check ($s -ge 0 -and $parent -eq 'svchost.exe') "改由 Windows 接手，不會跟著那個程式被關掉（上層：$parent）"
  Write-Check (-not (Test-Path -LiteralPath $flag)) '重新打開後，自動恢復跟著恢復'

  '4. 沒被關掉，但偵測卡住不動'
  Start-Sleep -Seconds 6
  $was = (Get-Helper).ProcessId
  $before = @{}; (Get-Process -Id $was).Threads | ForEach-Object { $before[$_.Id] = $_.TotalProcessorTime.TotalMilliseconds }
  Start-Sleep -Seconds 3
  $busy = (Get-Process -Id $was).Threads | Where-Object { $before.ContainsKey($_.Id) } |
    Sort-Object { $_.TotalProcessorTime.TotalMilliseconds - $before[$_.Id] } -Descending | Select-Object -First 1
  [void][Native.Thread]::SuspendThread([Native.Thread]::OpenThread(2, $false, $busy.Id))
  $s = Wait-Helper $was 140
  Write-Check ($s -ge 0) "自己發現並重新啟動（花了 $s 秒）"
  Write-Check ([bool](Get-Content -LiteralPath $log -Tail 6 -Encoding UTF8 | Select-String '偵測卡住 1 分鐘')) '紀錄裡有寫原因'
}
finally {
  if (Test-Path -LiteralPath $flag) { Remove-Item -LiteralPath $flag }
  if (-not (Get-Helper)) { Start-Process $exe }
}
if ($script:failed) { "結果：$($script:failed) 項失敗"; exit 1 }
'結果：全部通過'
