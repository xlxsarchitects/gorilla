# Gorilla – Copyright (c) 2026 the Gorilla authors
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
# If a copy of the MPL was not distributed with this file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Builds Gorilla, packages it for Rhino 8 and checks the package.
#
#   powershell -ExecutionPolicy Bypass -File build.ps1               build + check
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Publish      build + check + push to the Package Manager
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Verify 1.2.1 check what the Package Manager serves
#
# Output: .\dist\gorilla-<version>-rh8_0-any.yak  (and .\dist\package\ with the loose files)
#
# Publish ONLY with -Publish (or: Yak.exe push <that .yak>). Do not upload the .yak or a zip of it
# through food4rhino: food4rhino wraps it in a package of its own and Rhino then loads nothing.

param(
  [switch]$Publish,
  [string]$Verify
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
$yak  = "C:\Program Files\Rhino 8\System\Yak.exe"
$packageName = "Gorilla"
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Returns a list of problems with a .yak file; empty when it is a loadable Gorilla package.
function Test-GorillaPackage([string]$path, [string]$expectedVersion) {
  $problems = @()
  $zip = [IO.Compression.ZipFile]::OpenRead($path)
  try {
    $names = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' })
    $manifest = $zip.Entries | Where-Object { $_.FullName -eq 'manifest.yml' } | Select-Object -First 1
    if (-not $manifest) {
      $problems += "no manifest.yml at the top of the package"
    } elseif ($expectedVersion) {
      $reader = New-Object IO.StreamReader($manifest.Open())
      $text = $reader.ReadToEnd(); $reader.Dispose()
      if ($text -notmatch "(?m)^version:\s*$([regex]::Escape($expectedVersion))\s*$") {
        $problems += "manifest.yml does not say version $expectedVersion"
      }
    }
    foreach ($tfm in "net48", "net7.0") {
      foreach ($file in "Gorilla.rhp", "GorillaGH.gha") {
        if ($names -notcontains "$tfm/$file") { $problems += "missing $tfm/$file" }
      }
    }
    $nested = @($names | Where-Object { $_ -match '\.(yak|zip)$' })
    if ($nested.Count -gt 0) { $problems += "package contains another package: $($nested -join ', ')" }
  } finally {
    $zip.Dispose()
  }
  return ,$problems
}

function Write-Result([string]$what, $problems) {
  if ($problems.Count -eq 0) {
    Write-Host "OK: $what is a loadable Gorilla package." -ForegroundColor Green
    return $true
  }
  Write-Host "NOT OK: $what" -ForegroundColor Red
  $problems | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
  return $false
}

# ---------------------------------------------------------------- -Verify <version>
if ($Verify) {
  $versions = Invoke-RestMethod "https://yak.rhino3d.com/versions/$packageName"
  $entry = @($versions | Where-Object { $_.version -eq $Verify }) | Select-Object -First 1
  if (-not $entry) { throw "Version $Verify of $packageName is not on the Package Manager." }
  $ok = $true
  foreach ($d in $entry.distributions) {
    $tmp = Join-Path $env:TEMP ("gorilla-verify-" + [guid]::NewGuid() + ".yak")
    Invoke-WebRequest $d.url -OutFile $tmp -UseBasicParsing
    try {
      $ok = (Write-Result "Package Manager $Verify ($($d.rhino_version)-$($d.platform))" (Test-GorillaPackage $tmp $Verify)) -and $ok
    } finally {
      Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }
  }
  if (-not $ok) { exit 1 }
  exit 0
}

# ---------------------------------------------------------------- build
$version = ((Get-Content "$root\manifest.yml") -match '^version:' | Select-Object -First 1) -replace '^version:\s*', ''
$version = $version.Trim()
foreach ($proj in "src\Gorilla\Gorilla.csproj", "src\GorillaGH\GorillaGH.csproj") {
  if ((Get-Content "$root\$proj" -Raw) -notmatch "<Version>$([regex]::Escape($version))</Version>") {
    throw "$proj does not have <Version>$version</Version> (manifest.yml says $version)."
  }
}

Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue

dotnet build "$root\Gorilla.sln" -c Release
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$pkg = Join-Path $dist "package"
foreach ($tfm in "net48", "net7.0") {
  $out = Join-Path $pkg $tfm
  New-Item -ItemType Directory -Force $out | Out-Null
  Copy-Item "$root\src\Gorilla\bin\Release\$tfm\Gorilla.rhp" $out
  Copy-Item "$root\src\GorillaGH\bin\Release\$tfm\GorillaGH.gha" $out
}
Copy-Item "$root\manifest.yml", "$root\icon.png", "$root\LICENSE", "$root\NOTICE.md" $pkg

$file = Join-Path $dist "gorilla-$version-rh8_0-any.yak"
if (Test-Path $yak) {
  Push-Location $pkg
  try {
    & $yak build --platform any
    if ($LASTEXITCODE -ne 0) { throw "yak build failed" }
    $built = Get-ChildItem *.yak | Select-Object -First 1
    Move-Item $built.FullName $file -Force
  } finally {
    Pop-Location
  }
} else {
  # No Rhino here: a .yak is a zip with the package files at the top.
  [IO.Compression.ZipFile]::CreateFromDirectory($pkg, $file)
}

if (-not (Write-Result $file (Test-GorillaPackage $file $version))) { throw "The package is not loadable; not finished." }

if ($Publish) {
  if (-not (Test-Path $yak)) { throw "Yak.exe not found; install Rhino 8 to publish." }
  Write-Host "`nPushing $file to the Rhino Package Manager (Yak asks you to log in the first time)..."
  & $yak push $file
  if ($LASTEXITCODE -ne 0) { throw "yak push failed" }
  Write-Host "`nPushed. Checking what the Package Manager now serves..."
  Start-Sleep -Seconds 5
  & $PSCommandPath -Verify $version
  if ($LASTEXITCODE -ne 0) { throw "The published package did not pass the check." }
} else {
  Write-Host "`nDone: $file"
  Write-Host "Drag it onto Rhino 8 to try it, or run build.ps1 -Publish to push it to the Package Manager."
}
