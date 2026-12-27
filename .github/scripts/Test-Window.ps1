param([switch]$Published)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:GTNH_TEST_HOST -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This check runs only inside a GitHub-hosted Windows job.'
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$version = ([xml](Get-Content -Raw -LiteralPath ./Directory.Build.props)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
$exe = Join-Path $env:GITHUB_WORKSPACE 'artifacts\win-x64\GTNH-Updater.exe'
if ($Published) {
    if ($env:GITHUB_EVENT_NAME -ne 'workflow_dispatch') { throw 'Manual release check only' }
    $url = "https://github.com/$env:GITHUB_REPOSITORY/releases/download/v$version"
    $name = "GTNH-Updater-v$version-win-x64.exe"
    $exe = Join-Path $env:RUNNER_TEMP $name
    $manifest = (Invoke-WebRequest -UseBasicParsing -Uri "$url/SHA256SUMS.txt" -TimeoutSec 30).Content
    if ($manifest -is [byte[]]) { $manifest = [Text.Encoding]::UTF8.GetString($manifest) }
    Invoke-WebRequest -UseBasicParsing -Uri "$url/$name" -OutFile $exe -TimeoutSec 45
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash
    if (($manifest -split '\r?\n') -notcontains "$sha  $name") { throw 'Release SHA-256 mismatch' }
    Write-Output "PASS $name SHA-256 $sha"
}
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne $version) { throw 'Unexpected binary version' }
$settingsFile = Join-Path $env:LOCALAPPDATA 'GTNH-Updater\settings.json'

function Find-UpdaterButton([string]$Label) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Label))
    for ($i = 0; $i -lt 50; $i++) {
        if ($app.HasExited) { throw "Unexpected exit $($app.ExitCode) while checking $Label" }
        try {
            $button = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if ($button) { return $button }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 200
    }
    throw "Missing button $Label"
}
function Invoke-UpdaterButton([string]$Label) {
    $button = Find-UpdaterButton $Label
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
}
function Confirm-UpdaterSettings([string]$Theme, [int]$Rate) {
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 200
        if (Test-Path -LiteralPath $settingsFile) {
            $settings = Get-Content -Encoding UTF8 -Raw -LiteralPath $settingsFile | ConvertFrom-Json
            if ($settings.theme -eq $Theme -and $settings.paceMiB -eq $Rate -and !$settings.autoScan) {
                Write-Output "PASS saved $Theme theme, $Rate MiB/s and no automatic scan"
                return
            }
        }
    }
    throw "Settings did not persist: $Theme, $Rate"
}

$app = Start-Process -FilePath $exe -PassThru
try {
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        $app.Refresh()
        if ($app.HasExited) { throw "Early exit $($app.ExitCode)" }
        if ($app.MainWindowTitle -eq 'GTNH 更新器' -and $app.Responding) { break }
    }
    if ($i -eq 60) { throw "Unexpected window '$($app.MainWindowTitle)'" }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    if ($window.Current.ProcessId -ne $app.Id) { throw 'Unexpected owner of main window' }
    # Scope every action to this particular application, never the desktop.
    $null = Find-UpdaterButton '自动选择版本'
    $null = Find-UpdaterButton '设置客户端'
    $null = Find-UpdaterButton '设置服务端'
    Invoke-UpdaterButton '迁移选项'
    $null = Find-UpdaterButton '恢复推荐'
    Invoke-UpdaterButton '服务端'
    Invoke-UpdaterButton '客户端'
    Invoke-UpdaterButton '最近任务'
    Invoke-UpdaterButton '返回更新'
    Invoke-UpdaterButton '设置'
    $null = Find-UpdaterButton '选择程序'
    Invoke-UpdaterButton '暗色'
    Invoke-UpdaterButton '4 MiB/s'
    Confirm-UpdaterSettings 'dark' 4
    Invoke-UpdaterButton '亮色'
    Invoke-UpdaterButton '8 MiB/s'
    Confirm-UpdaterSettings 'light' 8
    Invoke-UpdaterButton '整合包更新'
    $null = Find-UpdaterButton '预览更新'
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
        throw 'Window failed to close normally'
    }
    Write-Output 'PASS WPF startup, migration tabs, history, launcher settings, themes and clean shutdown'
} finally {
    if (!$app.HasExited) { $app.Kill() }
    $app.Dispose()
}
