# ClaudeStats 卸载脚本（纯文本；由“设置 → 应用 → 已安装的应用”调用，或手动运行）
# 用法：powershell -ExecutionPolicy Bypass -File uninstall.ps1 [-Silent]
param([switch]$Silent)
$ErrorActionPreference = 'Continue'
$dst = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $Silent) {
    $ans = Read-Host "确定要卸载 ClaudeStats 吗？（会删除 $dst、桌面/开机启动快捷方式与卸载注册项）输入 y 确认"
    if ($ans -notmatch '^[yY]') { Write-Host '已取消。'; exit 0 }
}

# 1) 关闭正在运行的 ClaudeStats
Get-Process ClaudeStats -ErrorAction SilentlyContinue | ForEach-Object {
    try { $_.Kill(); [void]$_.WaitForExit(2500) } catch { }
}
Start-Sleep -Milliseconds 300

# 2) 删除快捷方式
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'ClaudeStats.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Startup')) 'ClaudeStats.lnk') -Force -ErrorAction SilentlyContinue

# 3) 删除卸载注册项与程序设置（悬浮条位置偏好）
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClaudeStats' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\ClaudeStats' -Recurse -Force -ErrorAction SilentlyContinue

# 4) 删除安装目录里的文件（先删其余文件；脚本自身与目录由 cmd 在进程退出后删除）
Get-ChildItem $dst -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'uninstall.ps1' } | ForEach-Object {
    Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
}
$cmd = '/c ping -n 3 127.0.0.1 >nul & del /f /q "' + (Join-Path $dst 'uninstall.ps1') + '" >nul 2>&1 & rmdir /s /q "' + $dst + '"'
Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList $cmd -WindowStyle Hidden -ErrorAction SilentlyContinue

Write-Host 'ClaudeStats 已卸载。'
