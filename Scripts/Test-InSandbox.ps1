# 깨끗한 Windows(Windows 샌드박스)에서 Build\Standalone\Veloce.exe 를 실행해 본다.
# .NET 이 설치되지 않은 새 PC에서 처음 실행하는 상황을 그대로 재현한다.
# 저장소 루트의 Veloce-Sandbox.cmd 를 더블클릭하면 이 스크립트가 실행된다.
#
# 결과: Build\sandbox\result 폴더
#   run.txt  : 실행 여부, 20초 뒤 살아 있는지, 종료 시각
#   Logs\    : 샌드박스 안에서 쓰인 Veloce 로그
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

function Exit-WithPause([int]$code) {
    Write-Host ""
    Read-Host "Enter 키를 누르면 창이 닫힙니다" | Out-Null
    exit $code
}

$standalone = Join-Path $root "Build\Standalone"
$exe = Join-Path $standalone "Veloce.exe"
if (-not (Test-Path $exe)) {
    Write-Host "exe 가 없습니다: $exe" -ForegroundColor Red
    Write-Host "먼저 Veloce-Update.cmd 를 실행해서 exe 를 만드세요." -ForegroundColor Red
    Exit-WithPause 1
}

# 1. Windows 샌드박스 사용 가능 여부
$sandboxExe = Join-Path $env:windir "System32\WindowsSandbox.exe"
if (-not (Test-Path $sandboxExe)) {
    Write-Host "Windows 샌드박스가 꺼져 있습니다." -ForegroundColor Yellow
    Write-Host "켜려면 관리자 권한이 필요하고, 켠 뒤 PC를 다시 시작해야 합니다."
    Write-Host "(Windows 11 Pro/Enterprise/Education 에서만 사용할 수 있습니다.)"
    $answer = Read-Host "지금 켤까요? (Y/N)"
    if ($answer -match '^[Yy]') {
        $cmd = "Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All -NoRestart; Read-Host '완료. PC를 다시 시작한 뒤 Veloce-Sandbox.cmd 를 다시 실행하세요. Enter'"
        Start-Process powershell.exe -Verb RunAs -ArgumentList @("-NoProfile", "-Command", $cmd)
    }
    else {
        Write-Host "직접 켜려면: 시작 메뉴 -> 'Windows 기능 켜기/끄기' -> 'Windows 샌드박스' 체크 -> 다시 시작"
    }
    Exit-WithPause 0
}

# 2. 샌드박스용 폴더와 실행 스크립트 준비
$work = Join-Path $root "Build\sandbox"
$result = Join-Path $work "result"
if (Test-Path $result) { Remove-Item $result -Recurse -Force }
New-Item -ItemType Directory -Force -Path $result | Out-Null

$sandboxDesktop = "C:\Users\WDAGUtilityAccount\Desktop"
$runScript = @'
$exe = "C:\Users\WDAGUtilityAccount\Desktop\Veloce\Veloce.exe"
$out = "C:\Users\WDAGUtilityAccount\Desktop\VeloceTest\result"
$logs = Join-Path $env:LOCALAPPDATA "Veloce\Logs"
function Note($text) { "[{0:HH:mm:ss}] {1}" -f (Get-Date), $text | Out-File (Join-Path $out "run.txt") -Append -Encoding utf8 }
function Copy-Logs { if (Test-Path $logs) { Copy-Item $logs (Join-Path $out "Logs") -Recurse -Force } }

$os = Get-CimInstance Win32_OperatingSystem
Note ("Sandbox OS: {0} (Build {1})" -f $os.Caption, $os.BuildNumber)
Note (".NET installed: " + [bool](Get-Command dotnet -ErrorAction SilentlyContinue))
try {
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
    Note "Veloce started"
} catch {
    Note ("FAILED to start: " + $_.Exception.Message)
    exit 1
}
Start-Sleep -Seconds 20
$p = Get-Process -Name Veloce -ErrorAction SilentlyContinue
if ($p) { Note "Alive after 20s: YES" } else { Note "Alive after 20s: NO (exited or crashed)" }
Copy-Logs
while (Get-Process -Name Veloce -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 2 }
Note "Veloce exited"
Copy-Logs
'@
# Windows PowerShell 5.1 reads BOM-less files as ANSI; write UTF-8 with BOM.
[System.IO.File]::WriteAllText((Join-Path $work "run.ps1"), $runScript, (New-Object System.Text.UTF8Encoding($true)))

$xmlStandalone = [System.Security.SecurityElement]::Escape($standalone)
$xmlWork = [System.Security.SecurityElement]::Escape($work)
$wsb = @"
<Configuration>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$xmlStandalone</HostFolder>
      <SandboxFolder>$sandboxDesktop\Veloce</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$xmlWork</HostFolder>
      <SandboxFolder>$sandboxDesktop\VeloceTest</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File $sandboxDesktop\VeloceTest\run.ps1</Command>
  </LogonCommand>
  <MemoryInMB>4096</MemoryInMB>
</Configuration>
"@
$wsbPath = Join-Path $work "Veloce.wsb"
[System.IO.File]::WriteAllText($wsbPath, $wsb, (New-Object System.Text.UTF8Encoding($false)))

# 3. 실행
Write-Host "Windows 샌드박스를 시작합니다. 처음에는 1~2분 걸릴 수 있습니다." -ForegroundColor Cyan
Write-Host ""
Write-Host "샌드박스 안에서 확인할 것:" -ForegroundColor Cyan
Write-Host "  1. 권한 확인 창이 뜨면 '예'"
Write-Host "  2. 'Windows의 PC 보호' 경고가 뜨면 '추가 정보' -> '실행' (서명 없는 exe 라서 정상)"
Write-Host "  3. Veloce 첫 화면이 뜨는지, 화면 몇 개를 눌러 보기"
Write-Host "  4. 트레이 아이콘 오른쪽 클릭 -> '종료' 로 끈 뒤 샌드박스 창 닫기"
Write-Host ""
Write-Host "결과는 여기에 저장됩니다: $result" -ForegroundColor Green
Write-Host "  run.txt (실행 기록), Logs\ (샌드박스 안의 Veloce 로그)"
Start-Process $wsbPath
Exit-WithPause 0
