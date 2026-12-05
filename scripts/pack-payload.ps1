$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$StageDir = Join-Path $ProjectRoot "installer\stage"
$ZipPath = Join-Path $ProjectRoot "installer\payload.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

New-Item -ItemType Directory -Path $StageDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $StageDir "app") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $StageDir "src") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $StageDir "bin") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $StageDir "Assets") -Force | Out-Null

# Copy compiled .NET 9 WPF desktop app
Copy-Item (Join-Path $ProjectRoot "desktop\bin\Release\net9.0-windows\*") (Join-Path $StageDir "app") -Recurse -Force

# Copy headless AI worker & package.json
Copy-Item (Join-Path $ProjectRoot "src\*.js") (Join-Path $StageDir "src") -Force
Copy-Item (Join-Path $ProjectRoot "package.json") $StageDir -Force
if (Test-Path (Join-Path $ProjectRoot "bin\WinBridge.exe")) {
    Copy-Item (Join-Path $ProjectRoot "bin\WinBridge.exe") (Join-Path $StageDir "bin") -Force
}
Copy-Item (Join-Path $ProjectRoot "desktop\Assets\*") (Join-Path $StageDir "Assets") -Force

# Record source cache hint so local installs can link/copy pre-cached models & node_modules in <1s
Set-Content -Path (Join-Path $StageDir "source_cache_hint.txt") -Value $ProjectRoot -Encoding UTF8

Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
Remove-Item $StageDir -Recurse -Force
Write-Host "Packed installer payload to $ZipPath ($(([math]::Round((Get-Item $ZipPath).Length / 1KB, 1))) KB)"
