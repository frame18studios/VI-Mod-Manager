param(
    [string]$Configuration = "Release",
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe was not found. Install Visual Studio Build Tools with the C++ workload."
}

$msbuild = & $vswhere -latest -products * `
    -requires Microsoft.Component.MSBuild Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
    -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
if (-not $msbuild) {
    throw "MSBuild.exe with the C++ toolset was not found. Install Visual Studio Build Tools with the C++ workload."
}

& $msbuild (Join-Path $PSScriptRoot "AsiLoader\ViModManager.AsiLoader.vcxproj") `
    "/p:Configuration=$Configuration" "/p:Platform=$Platform" /m /nologo
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Built artifacts\asi\VIMM.dll"

# Keep the copy embedded in the app current.
Copy-Item (Join-Path $PSScriptRoot "..\artifacts\asi\VIMM.dll") `
    (Join-Path $PSScriptRoot "..\src\Loader\VIMM.dll") -Force
Write-Host "Copied to src\Loader\VIMM.dll"
