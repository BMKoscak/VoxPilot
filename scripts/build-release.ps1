<#
.SYNOPSIS
  Builds dist\VoxPilot-Setup.exe: the app with its .NET runtime, the speech worker with Node.js, and the speech models.
.DESCRIPTION
  Needs the .NET 10 SDK, Node.js 22 (x64) and Inno Setup 6. Used by the release workflow and works the same locally.
.PARAMETER SkipModels
  Leaves the speech models out (smaller installer, they are downloaded on first start).
.PARAMETER StageOnly
  Prepares the stage folder but does not build the installer.
#>
param([switch]$SkipModels, [switch]$StageOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'stage'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
function Invoke-Checked([string]$what, [scriptblock]$command) {
  & $command
  if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

Write-Host "VoxPilot $version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null

# 1. The app. Self-contained: nobody has to install .NET first.
Invoke-Checked 'dotnet publish' { dotnet publish "$root\desktop\VoxPilot.Desktop.csproj" -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -o "$stage\app" }

# 2. The speech worker and its packages, without what Windows x64 never loads.
Copy-Item "$root\src" "$stage\src" -Recurse
Copy-Item "$root\package.json", "$root\package-lock.json", "$root\LICENSE" $stage
Push-Location $stage
try { Invoke-Checked 'npm ci' { npm ci --omit=dev --ignore-scripts --no-audit --no-fund --os=win32 --cpu=x64 } } finally { Pop-Location }
$modules = "$stage\node_modules"
foreach ($path in @(
    'onnxruntime-node\bin\napi-v3\darwin', 'onnxruntime-node\bin\napi-v3\linux', 'onnxruntime-node\bin\napi-v3\win32\arm64',
    'onnxruntime-node\bin\napi-v3\win32\x64\DirectML.dll', 'onnxruntime-web\dist', 'onnxruntime-web\docs', 'onnxruntime-web\lib', '@types')) {
  $full = Join-Path $modules $path
  if (Test-Path $full) { Remove-Item $full -Recurse -Force }
}
Get-ChildItem $modules -Recurse -File -Include *.map, *.md, *.ts | Where-Object { $_.Name -notmatch 'LICEN[CS]E' } | Remove-Item -Force

# 3. Node.js, only the runtime.
$node = (Get-Command node.exe).Source
$nodeInfo = & $node -p "process.platform + ' ' + process.arch + ' ' + process.version"
if ($nodeInfo -notmatch '^win32 x64 ') { throw "Node.js must be Windows x64, found: $nodeInfo" }
New-Item -ItemType Directory "$stage\runtime\node" -Force | Out-Null
Copy-Item $node "$stage\runtime\node\node.exe"
$nodeVersion = ($nodeInfo -split ' ')[2]
Set-Content "$stage\runtime\node\NOTICE.txt" "node.exe is Node.js $nodeVersion (https://nodejs.org), redistributed unmodified. Licence: https://github.com/nodejs/node/blob/$nodeVersion/LICENSE"

# 4. The default speech model, so the first start works without internet.
if (-not $SkipModels) {
  $env:VOXPILOT_MODELS_DIR = "$stage\models"
  $env:VOXPILOT_BUNDLED_MODELS_DIR = "$stage\models"
  Push-Location $root
  try { Invoke-Checked 'fetching the speech models' { & $node scripts\fetch-models.js whisper-base } } finally { Pop-Location }
  Remove-Item Env:VOXPILOT_MODELS_DIR, Env:VOXPILOT_BUNDLED_MODELS_DIR
}

$size = [math]::Round((Get-ChildItem $stage -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
Write-Host "Stage folder ready: $size MB"
if ($StageOnly) { return }

# 5. The installer.
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }
Invoke-Checked 'Inno Setup' { & $iscc /Qp "/DAppVersion=$version" "/DStageDir=$stage" "$root\installer\VoxPilot.iss" }
$setup = Get-Item "$root\dist\VoxPilot-Setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$root\dist\VoxPilot-Setup.exe.sha256" "$hash  VoxPilot-Setup.exe`n" -NoNewline # sha256sum does not accept Windows line ends
Write-Host "Built $($setup.FullName), $([math]::Round($setup.Length / 1MB)) MB, SHA-256 $hash"
