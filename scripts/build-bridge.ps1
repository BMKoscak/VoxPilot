$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$SourceFile = Join-Path $ProjectRoot "native\WinBridge.cs"
$OutDir = Join-Path $ProjectRoot "bin"
if (-not (Test-Path $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir | Out-Null
}
$OutExe = Join-Path $OutDir "WinBridge.exe"

$CscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$SpeechDll = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\System.Speech.dll"
$WebExtDll = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Web.Extensions.dll"
$FormsDll = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Windows.Forms.dll"
$DrawingDll = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Drawing.dll"

& $CscPath /nologo /optimize+ /target:exe /out:$OutExe `
    /reference:$SpeechDll `
    /reference:$WebExtDll `
    /reference:$FormsDll `
    /reference:$DrawingDll `
    $SourceFile

if ($LASTEXITCODE -ne 0) {
    throw "WinBridge compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Compiled $OutExe successfully."
