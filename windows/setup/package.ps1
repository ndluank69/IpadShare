param([string]$Output = (Join-Path $PSScriptRoot '..\..\dist'))
$ErrorActionPreference = 'Stop'
$win = Split-Path $PSScriptRoot
$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
$root = Split-Path $dotnet
$runtime = Get-ChildItem "$root\shared\Microsoft.WindowsDesktop.App" -Directory |
    Where-Object { $_.Name -match '^9\.0\.\d+$' -and (Test-Path "$root\shared\Microsoft.NETCore.App\$($_.Name)") -and (Test-Path "$root\host\fxr\$($_.Name)") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$runtime) { throw 'Install .NET 9 SDK and matching Windows Desktop runtime (x64).' }
$stage = Join-Path $win ('obj\package-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'app'
New-Item -ItemType Directory -Force -Path $app,$Output | Out-Null
& $dotnet publish "$win\IpadMonitor.csproj" -c Release --no-restore --self-contained false -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=runtime -o $app
if ($LASTEXITCODE) { throw 'Publish failed. Run dotnet restore windows/IpadMonitor.csproj first.' }
foreach ($part in 'host\fxr','shared\Microsoft.NETCore.App','shared\Microsoft.WindowsDesktop.App') {
    $dest = Join-Path "$app\runtime" $part
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -LiteralPath "$root\$part\$runtime" -Destination $dest -Recurse
}
Copy-Item "$root\LICENSE.txt","$root\ThirdPartyNotices.txt" -Destination "$app\runtime"
Copy-Item -LiteralPath "$win\..\LICENSE" -Destination $app
Copy-Item -LiteralPath "$PSScriptRoot\THIRD-PARTY.txt" -Destination $app
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $stage 'app.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($app,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
$exe = Join-Path $Output 'IpadShare-Setup.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/win32icon:$win\app.ico" "/win32manifest:$win\app.manifest" "/resource:$zip,app.zip" "/out:$exe" "$PSScriptRoot\Setup.cs"
if ($LASTEXITCODE) { throw 'Setup compilation failed' }
$verify = Start-Process -FilePath $exe -ArgumentList '--verify', ('"' + $stage + '"') -WindowStyle Hidden -Wait -PassThru
if ($verify.ExitCode -ne 0) { throw "Package verification failed: $($verify.ExitCode)" }
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
"$hash  IpadShare-Setup.exe" | Set-Content -LiteralPath "$exe.sha256" -Encoding ascii
Write-Output "Verified runtime $runtime, SHA256 $hash"
