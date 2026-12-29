# Gỡ "Màn hình iPad" khỏi Windows, kể cả driver màn hình ảo mà install.ps1 đã cài.
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:LOCALAPPDATA 'Programs\IpadMonitor'
$exe = Join-Path $app 'IpadMonitor.exe'
if (Test-Path $exe) {
    $quit = Start-Process $exe '--quit' -Wait -PassThru
    if ($quit.ExitCode -ne 0) { Write-Host 'Hãy bấm Thoát ở biểu tượng khay rồi chạy lại.' -ForegroundColor Red; exit 1 }
    $driver = Start-Process $exe '--uninstall-driver' -Wait -PassThru
    if ($driver.ExitCode -ne 0) { Write-Host 'Chưa gỡ được driver nên dừng lại.' -ForegroundColor Red; exit 1 }
    Remove-Item $app -Recurse -Force
}
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' IpadMonitor -ErrorAction SilentlyContinue
foreach ($name in 'IpadMonitor.lnk','IpadShare.lnk') {
    $link = Join-Path ([Environment]::GetFolderPath('Programs')) $name
    if ((Test-Path -LiteralPath $link) -and (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -eq $exe) {
        Remove-Item -LiteralPath $link
    }
}
$data = Join-Path $env:LOCALAPPDATA 'IpadMonitor'
if (Test-Path $data) { Remove-Item $data -Recurse -Force }
Write-Host 'Đã gỡ.' -ForegroundColor Green
