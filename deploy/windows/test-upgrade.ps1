# Run on a clean, hosted Windows runner only. Exercise both installers and their silent relaunch.
param([Parameter(Mandatory)][string]$Installer, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or (Test-Path "$env:LOCALAPPDATA\ZoomCheck")) {
    throw 'This test needs an unused GitHub-hosted runner.'
}
$env:ZOOMCHECK_Update__Enabled = 'false'
$env:ZOOMCHECK_Dashboard__OpenBrowserOnStart = 'false'
$root = 'http://127.0.0.1:5078'
$old = Join-Path $env:RUNNER_TEMP 'ZoomCheck-0.8.0.exe'
Invoke-WebRequest 'https://github.com/ianlyoo/zoomcheck/releases/download/v0.8.0/ZoomCheck-Setup-x64.exe' -OutFile $old
if ((Get-FileHash $old).Hash -ne '47d604044773aa395ea43c4c46775d5fb2f489215a13b6e055605d1d16039a3e') {
    throw 'Unexpected v0.8.0 installer hash.'
}
function Install-ZoomCheck([string]$Path, [string]$Expected) {
    $setup = Start-Process -FilePath $Path -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -PassThru
    if (!$setup.WaitForExit(120000) -or $setup.ExitCode -ne 0) { throw "Setup failed for $Expected" }
    for ($i = 0; $i -lt 40; $i++) {
        try { $health = Invoke-RestMethod "$root/health" -TimeoutSec 2 } catch { $health = $null }
        if ($health.status -eq 'ok') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($health.status -ne 'ok') { throw "Startup failed for $Expected" }
    $app = Get-Process -Name ZoomCheck.Backend
    $versionInfo = (Get-Item $app.Path).VersionInfo
    if ($versionInfo.ProductVersion.Split('+')[0] -ne $Expected) { throw "Wrong version $($versionInfo.ProductVersion)" }
    Write-Host "Installer launched version $Expected and /health returned ok."
    return $app
}
$previous = Install-ZoomCheck $old '0.8.0'
$settings = "$root/api/settings/zoom-relay"
$relay = 'https://relay.example.invalid/'
Invoke-RestMethod $settings -Method Put -ContentType 'application/json' -Body (@{baseUrl=$relay} | ConvertTo-Json) | Out-Null
$installed = $previous.Path
$previous.Kill()
$previous.WaitForExit()
$current = Install-ZoomCheck (Resolve-Path $Installer).Path $Version
try {
    if ($current.Path -ne $installed) { throw 'Install location changed.' }
    if ((Invoke-RestMethod $settings).baseUrl -ne $relay) { throw 'Lost saved relay URL.' }
    if ((Invoke-WebRequest "$root/").Content -notmatch 'id="btn-share"') { throw 'Missing sharing UI.' }
    if ((Invoke-WebRequest "$root/registration.js").Content -notmatch 'ZoomRegistration') { throw 'Missing form lookup.' }
    if ((Invoke-WebRequest "$root/sharing.js").Content -notmatch 'share-received') { throw 'Missing share status UI.' }
    if ((Invoke-RestMethod "$root/api/sharing").share) { throw 'Unexpected active share.' }
    Write-Host "Upgrade 0.8.0 -> $Version preserved the relay setting and served the updated dashboard."
} finally {
    $current.Kill()
    $current.WaitForExit()
}
