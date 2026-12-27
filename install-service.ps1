# Installs or updates the FbPageAgent Windows service. Run it from an elevated PowerShell window
# after "dotnet publish FbPageAgent -c Release -o <InstallDir>".
# The keys are copied from User Secrets into the service's own environment and are never printed.
param(
    [Parameter(Mandatory)] [string] $InstallDir,
    # Pass this explicitly if you elevate with a different Windows account.
    [string] $SecretsFile = "$env:APPDATA\Microsoft\UserSecrets\dotnet-FbPageAgent-32ad8b29-953b-45b3-9c0b-f42c8fcfa87c\secrets.json",
    [string] $LogFile
)

$ErrorActionPreference = 'Stop'
$name = 'FbPageAgent'
$account = "NT SERVICE\$name"

function Write-Step([string] $text) {
    Write-Host $text
    if ($LogFile) { Add-Content -Path $LogFile -Value $text -Encoding UTF8 }
}

function Invoke-Native([string] $file, [string[]] $arguments) {
    $output = & $file $arguments
    if ($LASTEXITCODE -ne 0) { throw "$file $($arguments[0]) failed: $output" }
}

try {
    $exe = Join-Path $InstallDir "$name.exe"
    if ($exe -match '\s') { throw 'Choose an install folder without spaces in its path.' }
    if (-not (Test-Path $exe)) { throw "$exe was not found. Publish the project first." }

    $secrets = Get-Content $SecretsFile -Raw | ConvertFrom-Json
    $environment = foreach ($key in 'Facebook:PageAccessToken', 'Ai:TextApiKey', 'Ai:ImageApiKey') {
        $value = $secrets.$key
        if (-not $value) { throw "$key is missing from User Secrets." }
        "$($key.Replace(':', '__'))=$($value.Trim())"
    }

    # Telegram alerts are optional, but need both values.
    $telegram = @(foreach ($key in 'Telegram:BotToken', 'Telegram:ChatId') {
        $value = $secrets.$key
        if ($value) { "$($key.Replace(':', '__'))=$($value.Trim())" }
    })
    if ($telegram.Count -eq 1) { throw 'Set both Telegram:BotToken and Telegram:ChatId in User Secrets, or neither.' }
    $environment = @($environment) + $telegram

    # Only needed when email is turned on in appsettings.json.
    $emailPassword = $secrets.'Email:Password'
    if ($emailPassword) { $environment += "Email__Password=$($emailPassword.Trim())" }

    if (Get-Service $name -ErrorAction SilentlyContinue) {
        Stop-Service $name
        Invoke-Native 'sc.exe' @('config', $name, 'binPath=', $exe, 'start=', 'delayed-auto', 'obj=', $account)
        Write-Step 'Updated the existing service.'
    }
    else {
        Invoke-Native 'sc.exe' @('create', $name, 'binPath=', $exe, 'start=', 'delayed-auto', 'obj=', $account, 'DisplayName=', 'Facebook Page Agent')
        Write-Step 'Created the service.'
    }

    Invoke-Native 'sc.exe' @('description', $name, 'Writes and publishes one Facebook Page post each day.')
    Invoke-Native 'sc.exe' @('failure', $name, 'reset=', '86400', 'actions=', 'restart/60000/restart/300000/restart/900000')
    Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$name" -Name Environment -Type MultiString -Value $environment
    Write-Step 'Saved the keys for the service.'
    Write-Step "Telegram alerts: $(if ($telegram) { 'on' } else { 'off' })"
    Write-Step "Email password: $(if ($emailPassword) { 'saved' } else { 'not set' })"

    # The service runs under its own limited account, which may only write to the data folder.
    $data = Join-Path $InstallDir 'data'
    New-Item -ItemType Directory -Force $data, (Join-Path $InstallDir 'Media') | Out-Null
    Invoke-Native 'icacls.exe' @($InstallDir, '/grant', "${account}:(OI)(CI)RX", '/T', '/Q')
    Invoke-Native 'icacls.exe' @($data, '/grant', "${account}:(OI)(CI)M", '/T', '/Q')

    if (-not [Diagnostics.EventLog]::SourceExists($name)) {
        New-EventLog -LogName Application -Source $name
    }

    Start-Service $name
    Start-Sleep -Seconds 4
    Write-Step "Service status: $((Get-Service $name).Status)"
}
catch {
    Write-Step "FAILED: $($_.Exception.Message)"
    exit 1
}
