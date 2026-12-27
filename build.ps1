# Build ClaudeStats.exe (C# 5 / .NET Framework 4.8 csc) with ¥ icon + version info,
# then optionally install it. Usage:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Install]
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$fx  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $fx 'WPF'
$out = Join-Path $src 'ClaudeStats.exe'
$ico = Join-Path $src 'claude-stats.ico'
if (Get-Process ClaudeStats -ErrorAction SilentlyContinue) { Get-Process ClaudeStats | Stop-Process -Force; Start-Sleep -Milliseconds 400 }
& (Join-Path $fx 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$out" `
  "/win32manifest:$src\app.manifest" "/win32icon:$ico" `
  "/r:$fx\System.dll" "/r:$fx\System.Core.dll" "/r:$fx\System.Drawing.dll" "/r:$fx\System.Windows.Forms.dll" "/r:$fx\System.Xaml.dll" `
  "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" "/r:$wpf\WindowsBase.dll" `
  "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" `
  (Join-Path $src 'AssemblyInfo.cs') (Join-Path $src 'ClaudeStats.cs')
if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }
Write-Host "built: $out ($((Get-Item $out).Length) bytes)"
if ($Install) {
  $dst = Join-Path $env:LOCALAPPDATA 'ClaudeStats'
  New-Item -ItemType Directory -Force $dst | Out-Null
  Copy-Item $out $dst -Force
  Copy-Item (Join-Path $src 'ClaudeStats.exe.config') $dst -Force
  Copy-Item $ico $dst -Force
  Copy-Item (Join-Path $src 'README.txt') $src -Force -ErrorAction SilentlyContinue
  Copy-Item (Join-Path $src 'README.txt') $dst -Force -ErrorAction SilentlyContinue
  Write-Host "installed to $dst"
}
