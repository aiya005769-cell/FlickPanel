# FlickPanel を %LOCALAPPDATA%\Programs\FlickPanel に入れて、Windows にサインインしたら自動で起動するよう登録する。
# 作り直したあと（dotnet publish のあと）にもう一度実行すると、新しい版に入れ替わる。
#   アンインストール： .\install.ps1 -Uninstall
param([switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\FlickPanel'
$exe  = Join-Path $dest 'FlickPanel.exe'
$task = 'FlickPanel'
# 以前の版はスタートアップ一覧（Run）に登録していたが、新しい Windows では黙って飛ばされることがあったので、
# タスク スケジューラ（サインイン時に実行）に切り替えた。古い登録は消す。
$run      = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$approved = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'

# 動いている FlickPanel を止める（使用中だと上書きできないため）
Get-Process FlickPanel -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

Remove-ItemProperty -Path $run -Name 'FlickPanel' -ErrorAction SilentlyContinue
Remove-ItemProperty -Path $approved -Name 'FlickPanel' -ErrorAction SilentlyContinue

if ($Uninstall) {
    Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    Write-Host 'FlickPanel を削除し、自動起動の登録を外しました（設定ファイル %APPDATA%\FlickPanel は残しています）'
    return
}

# 配布用フォルダ（exe がこのスクリプトの隣）でも、開発用フォルダ（publish\ の中）でも動くように
$src = @((Join-Path $PSScriptRoot 'FlickPanel.exe'), (Join-Path $PSScriptRoot 'publish\FlickPanel.exe')) |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $src) { throw "FlickPanel.exe が見つかりません（このスクリプトと同じフォルダに置いてください）" }

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $src $exe -Force
Unblock-File $exe -ErrorAction SilentlyContinue # ネットや別 PC から持ってきたときの「ブロック」を外す

# 今のユーザーがサインインしたら（タスクバーが出そろうよう 10 秒待って）起動する。管理者権限は不要
$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$trigger.Delay = 'PT10S'
$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $dest
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $principal `
    -Settings $settings -Description 'FlickPanel（フリック入力パネル）をサインイン時に起動する' -Force | Out-Null

Start-Process $exe
Write-Host "インストールしました：$exe"
Write-Host 'Windows にサインインすると自動で起動します（止めたいときは「アンインストール.cmd」）'
