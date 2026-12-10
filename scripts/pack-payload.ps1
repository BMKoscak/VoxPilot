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

# Copy headless AI worker, package.json and the lockfile (the installer runs `npm ci` against it)
Copy-Item (Join-Path $ProjectRoot "src\*.js") (Join-Path $StageDir "src") -Force
Copy-Item (Join-Path $ProjectRoot "package.json") $StageDir -Force
Copy-Item (Join-Path $ProjectRoot "package-lock.json") $StageDir -Force
if (Test-Path (Join-Path $ProjectRoot "bin\WinBridge.exe")) {
    Copy-Item (Join-Path $ProjectRoot "bin\WinBridge.exe") (Join-Path $StageDir "bin") -Force
}
Copy-Item (Join-Path $ProjectRoot "desktop\Assets\*") (Join-Path $StageDir "Assets") -Force

# Bundle a portable Node.js runtime (node.exe + npm) so VoxPilot works on PCs without Node installed.
# Source: $env:VOXPILOT_NODE_DIR, or the Node.js install found on PATH. Must be Windows x64.
$NodeDir = $env:VOXPILOT_NODE_DIR
if (-not $NodeDir) { $NodeDir = Split-Path -Parent (Get-Command node.exe).Source }
$NodeExe = Join-Path $NodeDir "node.exe"
$NpmDir = Join-Path $NodeDir "node_modules\npm"
if (-not (Test-Path $NodeExe) -or -not (Test-Path (Join-Path $NpmDir "bin\npm-cli.js"))) {
    throw "No usable Node.js (node.exe + node_modules\npm) found in '$NodeDir'. Set VOXPILOT_NODE_DIR."
}
$NodeInfo = & $NodeExe -p "process.platform + ' ' + process.arch + ' ' + process.version"
if ($NodeInfo -notmatch '^win32 x64 ') { throw "Bundled Node must be win32 x64, got: $NodeInfo" }
$NodeVersion = ($NodeInfo -split ' ')[2]

$RuntimeDir = Join-Path $StageDir "runtime\node"
New-Item -ItemType Directory -Path (Join-Path $RuntimeDir "node_modules") -Force | Out-Null
Copy-Item $NodeExe $RuntimeDir -Force
foreach ($f in @("npm.cmd", "npx.cmd")) {
    if (Test-Path (Join-Path $NodeDir $f)) { Copy-Item (Join-Path $NodeDir $f) $RuntimeDir -Force }
}
Copy-Item $NpmDir (Join-Path $RuntimeDir "node_modules") -Recurse -Force
Set-Content -Path (Join-Path $RuntimeDir "NOTICE.txt") -Encoding UTF8 -Value @"
This folder contains Node.js $NodeVersion (https://nodejs.org) and npm, redistributed unmodified.
Node.js is licensed under the MIT License: https://github.com/nodejs/node/blob/$NodeVersion/LICENSE
npm's license is in node_modules\npm\LICENSE.
"@

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $ZipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $StageDir -Recurse -Force
Write-Host "Packed installer payload with Node.js $NodeVersion to $ZipPath ($([math]::Round((Get-Item $ZipPath).Length / 1MB, 1)) MB)"
