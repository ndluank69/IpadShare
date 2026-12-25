# Cài "Màn hình iPad" cho Windows 11 (x64). Cách chạy xem trong README.md.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'  # thanh tiến trình làm tải tệp rất chậm trên PowerShell 5.1
$app = Join-Path $env:LOCALAPPDATA 'Programs\IpadMonitor'
$exe = Join-Path $app 'IpadMonitor.exe'

function Fail($text) { Write-Host $text -ForegroundColor Red; exit 1 }

if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { Fail 'Driver màn hình ảo chỉ có bản cho máy x64.' }
$sdk = if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    dotnet --list-sdks | Where-Object { [int]($_ -split '\.')[0] -ge 9 }
}
if (-not $sdk) { Fail 'Cần .NET SDK 9. Cài bằng lệnh: winget install Microsoft.DotNet.SDK.9' }
if (-not (Get-Service 'Apple Mobile Device Service' -ErrorAction SilentlyContinue)) {
    Write-Host 'Lưu ý: chưa thấy dịch vụ của Apple. Hãy cài app "Apple Devices" từ Microsoft Store.' -ForegroundColor Yellow
}

Write-Host '1/3  Biên dịch chương trình...'
if (Test-Path $exe) {
    $quit = Start-Process $exe '--quit' -Wait -PassThru
    if ($quit.ExitCode -ne 0) { Fail 'Không dừng được bản đang chạy. Hãy bấm Thoát ở biểu tượng khay rồi chạy lại.' }
}
dotnet publish (Join-Path $PSScriptRoot 'IpadMonitor.csproj') -c Release --no-self-contained -o $app -v quiet --nologo
if ($LASTEXITCODE -ne 0) { Fail 'Biên dịch không thành công.' }

Write-Host '2/3  Cài driver màn hình ảo (Windows sẽ hỏi quyền quản trị)...'
# Ghim đúng bản đã thử; tệp khác đi một byte là dừng.
$url = 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/25.7.23/VirtualDisplayDriver-x86.Driver.Only.zip'
$sha256 = 'E24210692B442B39AF763536330CE78B423F19342B7A7792C26DE3944E418B3A'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('ipad-monitor-' + [guid]::NewGuid())
New-Item -ItemType Directory $temp | Out-Null
try {
    $zip = Join-Path $temp 'driver.zip'
    Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha256) { Fail 'Tệp driver tải về không đúng mã kiểm tra nên không cài.' }
    Expand-Archive $zip $temp
    $folder = Join-Path $temp 'VirtualDisplayDriver'
    $driver = Start-Process $exe @('--install-driver', "`"$folder`"") -Wait -PassThru
    if ($driver.ExitCode -eq 2) { Fail 'Chưa được cấp quyền quản trị nên chưa cài driver.' }
    if ($driver.ExitCode -ne 0) { Fail 'Cài driver không thành công.' }
} finally { Remove-Item $temp -Recurse -Force }

Write-Host '3/3  Thêm vào Start và tự chạy khi đăng nhập...'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'IpadMonitor.lnk'))
$link.TargetPath = $exe
$link.Description = 'Màn hình iPad'
$link.Save()
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' IpadMonitor "`"$exe`" --background"
Start-Process $exe
Write-Host 'Xong. Cắm iPad, mở khóa rồi mở app OpenDisplay.' -ForegroundColor Green
