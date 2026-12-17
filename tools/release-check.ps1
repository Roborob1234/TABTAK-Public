# Release gate on Windows (Rob's PC): runs tools/release-check.sh in Git Bash. Ship only when it ends with GATE PASSED.
#   powershell -ExecutionPolicy Bypass -File tools\release-check.ps1 0.9.28 out
#   -ArmaTak C:\path\to\armatak-private   also runs ArmaTAK's own parsers on what the app sent (needs rustc)
# Uses the .NET 8 SDK on PATH, or the repo's .dotnet folder (dotnet-install.ps1) when PATH has none.
param([Parameter(Mandatory)][string]$Version, [string]$Out = "out", [string]$ArmaTak = "")
$here = Split-Path $PSScriptRoot -Parent
$bash = @("$env:ProgramFiles\Git\bin\bash.exe", "${env:ProgramFiles(x86)}\Git\bin\bash.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $bash) { Write-Host "Git Bash not found (install Git for Windows)"; exit 1 }
$sdks = & dotnet --list-sdks 2>$null
if (-not ($sdks -match '^8\.') -and (Test-Path "$here\.dotnet\dotnet.exe")) {
  $env:PATH = "$here\.dotnet;$env:PATH"; $env:DOTNET_ROOT = "$here\.dotnet"
}
if ($ArmaTak) { $env:ARMATAK_REPO = ($ArmaTak -replace '\\', '/') }
& $bash "$here/tools/release-check.sh" $Version ($Out -replace '\\', '/')
exit $LASTEXITCODE
