# Gorilla – Copyright (c) 2026 the Gorilla authors
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
# If a copy of the MPL was not distributed with this file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Builds Gorilla and packages it for Rhino 8.
#   Right-click > "Run with PowerShell", or:  powershell -ExecutionPolicy Bypass -File build.ps1
# Output: .\dist\  (Gorilla.rhp + GorillaGH.gha per runtime, and a .yak package if Yak.exe is found)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue

dotnet build "$root\Gorilla.sln" -c Release
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

foreach ($tfm in "net48", "net7.0") {
  $out = Join-Path $dist "package\$tfm"
  New-Item -ItemType Directory -Force $out | Out-Null
  Copy-Item "$root\src\Gorilla\bin\Release\$tfm\Gorilla.rhp" $out
  Copy-Item "$root\src\GorillaGH\bin\Release\$tfm\GorillaGH.gha" $out
}
Copy-Item "$root\manifest.yml", "$root\icon.png", "$root\LICENSE", "$root\NOTICE.md" (Join-Path $dist "package")

$yak = "C:\Program Files\Rhino 8\System\Yak.exe"
if (Test-Path $yak) {
  Push-Location (Join-Path $dist "package")
  & $yak build --platform win
  Get-ChildItem *.yak | Move-Item -Destination $dist
  Pop-Location
  Write-Host "`nDone. Drag the .yak file from $dist onto Rhino 8 to install, then restart Rhino." -ForegroundColor Green
} else {
  Write-Host "`nDone. Yak.exe not found; install manually from $dist\package\net7.0 (see README)." -ForegroundColor Yellow
}
