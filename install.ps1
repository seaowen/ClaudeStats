# ClaudeStats 绿色安装脚本（纯文本脚本，不内嵌可执行文件、不自我复制为 exe —— 避免被杀毒软件误判为“释放器”）
# 用法：双击 install.cmd，或  powershell -ExecutionPolicy Bypass -File install.ps1 [-NoStartup] [-NoDesktop] [-NoLaunch] [-Dir <目录>]
param(
    [switch]$NoStartup,
    [switch]$NoDesktop,
    [switch]$NoLaunch,
    [string]$Dir = (Join-Path $env:LOCALAPPDATA 'ClaudeStats')
)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dst = $Dir

Write-Host '== ClaudeStats 安装 =='
Write-Host "来源：$src"
Write-Host "目标：$dst"

# 1) 关闭正在运行的旧实例
Get-Process ClaudeStats -ErrorAction SilentlyContinue | ForEach-Object {
    try { $_.Kill(); [void]$_.WaitForExit(2500) } catch { }
}
Start-Sleep -Milliseconds 300

# 2) 复制程序文件（纯文件复制；旧版遗留的 uninstall.exe 一并清理）
New-Item -ItemType Directory -Force -Path $dst | Out-Null
$files = 'ClaudeStats.exe', 'ClaudeStats.exe.config', 'claude-stats.ico', 'README.txt', 'uninstall.ps1'
foreach ($f in $files) {
    $p = Join-Path $src $f
    if (-not (Test-Path $p)) { throw "缺少文件：$p" }
}
foreach ($f in $files) { Copy-Item (Join-Path $src $f) (Join-Path $dst $f) -Force }
Remove-Item (Join-Path $dst 'uninstall.exe') -Force -ErrorAction SilentlyContinue

$exe = Join-Path $dst 'ClaudeStats.exe'
$ico = Join-Path $dst 'claude-stats.ico'
$ver = '1.0.0'
try {
    if ((Get-Item $exe).VersionInfo.FileVersion -match '^(\d+\.\d+\.\d+)') { $ver = $Matches[1] }
} catch { }

# 3) 快捷方式（桌面 / 开机启动）
$ws = New-Object -ComObject WScript.Shell
$desc = 'ClaudeStats - Claude Desktop 余额/套餐/Token/速度统计挂件'
function New-Lnk([string]$lnk) {
    $s = $ws.CreateShortcut($lnk)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $dst
    $s.IconLocation = "$exe,0"
    $s.Description = $desc
    $s.Save()
}
$desktopLnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'ClaudeStats.lnk'
$startupLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'ClaudeStats.lnk'
if ($NoDesktop) { Remove-Item $desktopLnk -Force -ErrorAction SilentlyContinue } else { New-Lnk $desktopLnk; Write-Host "已创建桌面快捷方式：$desktopLnk" }
if ($NoStartup) { Remove-Item $startupLnk -Force -ErrorAction SilentlyContinue } else { New-Lnk $startupLnk; Write-Host "已创建开机启动快捷方式：$startupLnk" }

# 4) 卸载信息（设置 → 应用 → 已安装的应用）；卸载由纯文本 uninstall.ps1 完成
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClaudeStats'
New-Item -Path $key -Force | Out-Null
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$unPs1 = Join-Path $dst 'uninstall.ps1'
$unCmd = '"' + $ps + '" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $unPs1 + '" -Silent'
Set-ItemProperty -Path $key -Name DisplayName -Value 'ClaudeStats'
Set-ItemProperty -Path $key -Name DisplayVersion -Value $ver
Set-ItemProperty -Path $key -Name Publisher -Value 'ClaudeStats'
Set-ItemProperty -Path $key -Name DisplayIcon -Value $ico
Set-ItemProperty -Path $key -Name InstallLocation -Value $dst
Set-ItemProperty -Path $key -Name UninstallString -Value $unCmd
Set-ItemProperty -Path $key -Name NoModify -Value 1 -Type DWord
Set-ItemProperty -Path $key -Name NoRepair -Value 1 -Type DWord
Set-ItemProperty -Path $key -Name InstallDate -Value (Get-Date -Format 'yyyyMMdd')
$size = 0
Get-ChildItem $dst -File | ForEach-Object { $size += $_.Length }
Set-ItemProperty -Path $key -Name EstimatedSize -Value ([int][Math]::Ceiling($size / 1KB)) -Type DWord
Write-Host "已注册卸载信息：ClaudeStats $ver"

# 5) 启动
if (-not $NoLaunch) {
    Start-Process -FilePath $exe -WorkingDirectory $dst
    Write-Host 'ClaudeStats 已启动。'
}
Write-Host '安装完成。统计条会浮在 Claude Desktop 输入框正上方（左对齐）；左键点统计条或托盘 ¥ 图标可展开/收起面板。'
