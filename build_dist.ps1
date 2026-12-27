# Build the release: compile ClaudeStats.exe (icon + version) and assemble a GREEN package.
# No embedded-payload installer: the old self-extracting ClaudeStatsSetup.exe (PE resource payload,
# self-copy to uninstall.exe, registry/startup writes) tripped Microsoft Defender's dropper heuristics,
# so the package ships plain files + plain-text PowerShell scripts (install.ps1 / uninstall.ps1 / install.cmd).
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$ver = '1.4.2'
$dist = Join-Path $src "dist\ClaudeStats-$ver"
$zip = Join-Path $src "dist\ClaudeStats-$ver-win64.zip"

# 1) main app (with icon + version info)
& (Join-Path $src 'build.ps1')
if (-not (Test-Path (Join-Path $src 'ClaudeStats.exe'))) { throw 'ClaudeStats.exe missing' }

# 2) assemble the green package
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force $dist | Out-Null
$payload = 'ClaudeStats.exe', 'ClaudeStats.exe.config', 'claude-stats.ico', 'README.txt', 'install.ps1', 'uninstall.ps1', 'install.cmd'
foreach ($f in $payload) {
  $p = Join-Path $src $f
  if (-not (Test-Path $p)) { throw "missing payload file: $p" }
  Copy-Item $p $dist -Force
}
# PowerShell scripts must carry a UTF-8 BOM so Windows PowerShell 5.1 reads the Chinese text correctly
foreach ($ps in 'install.ps1', 'uninstall.ps1') {
  $p = Join-Path $dist $ps
  $t = [System.IO.File]::ReadAllText($p, [System.Text.Encoding]::UTF8)
  [System.IO.File]::WriteAllText($p, $t, (New-Object System.Text.UTF8Encoding($true)))
}
# sanity: the package must not contain any exe besides ClaudeStats.exe (no dropper / installer binaries)
Get-ChildItem $dist -Filter *.exe | Where-Object { $_.Name -ne 'ClaudeStats.exe' } | ForEach-Object { throw "unexpected exe in package: $($_.Name)" }
# sanity: PowerShell syntax check of the scripts
foreach ($ps in 'install.ps1', 'uninstall.ps1') {
  $errors = $null
  [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $dist $ps), [ref]$null, [ref]$errors)
  if ($errors -and $errors.Count -gt 0) { throw "$ps syntax errors: $($errors[0].Message)" }
}

# 3) zip
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($dist, $zip)
Write-Host "dist: $dist"
Get-ChildItem $dist | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Host
Write-Host "zip: $zip ($((Get-Item $zip).Length) bytes)"
