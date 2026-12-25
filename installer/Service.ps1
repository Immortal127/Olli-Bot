param(
    [ValidateSet('Stop', 'Register')]
    [string]$Action,
    [string]$Executable
)

$ErrorActionPreference = 'Stop'
$service = Get-CimInstance Win32_Service -Filter "Name='OlliBot'"
$stateFile = Join-Path $PSScriptRoot 'restart-service'

if ($Action -eq 'Stop') {
    if ($service -and $service.State -ne 'Stopped') {
        New-Item -Path $stateFile -ItemType File -Force | Out-Null
        $controller = Get-Service -Name OlliBot
        $controller.Stop()
        $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    return
}

if (-not $service) {
    New-Service -Name OlliBot -BinaryPathName ('"' + $Executable + '"') -StartupType Automatic
} elseif (Test-Path -LiteralPath $stateFile) {
    Start-Service -Name OlliBot
}
