param(
    [Parameter(Mandatory = $false)]
    [string]$SigningKey = $env:JWT_SIGNING_KEY,

    [Parameter(Mandatory = $false)]
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
    $SigningKey = ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N"))
    Write-Host "No JWT_SIGNING_KEY >= 32 bytes set; generated ephemeral runtime signing key for this session." -ForegroundColor Yellow
}

$env:JWT_SIGNING_KEY = $SigningKey

if (-not $SkipBuild) {
    Write-Host "Building SCM-4072.sln..." -ForegroundColor Cyan
    dotnet build (Join-Path $repoRoot "SCM-4072.sln")
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }
}

$serviceBProc = $null
$serviceAProc = $null

try {
    Write-Host "Starting TicketCapacityService (gRPC HTTP/2 on http://localhost:5002)..." -ForegroundColor Cyan
    $serviceBProc = Start-Process -FilePath "dotnet" `
        -ArgumentList @("run", "--project", (Join-Path $repoRoot "src\TicketCapacityService"), "--no-build") `
        -WorkingDirectory $repoRoot `
        -PassThru -NoNewWindow

    Start-Sleep -Seconds 1

    Write-Host "Starting BookingService (REST/WS on http://localhost:5001, internal SOAP on http://localhost:5003)..." -ForegroundColor Cyan
    $serviceAProc = Start-Process -FilePath "dotnet" `
        -ArgumentList @("run", "--project", (Join-Path $repoRoot "src\BookingService"), "--no-build") `
        -WorkingDirectory $repoRoot `
        -PassThru -NoNewWindow

    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        if ($serviceAProc.HasExited) { throw "BookingService exited early with code $($serviceAProc.ExitCode)." }
        if ($serviceBProc.HasExited) { throw "TicketCapacityService exited early with code $($serviceBProc.ExitCode)." }
        try {
            $resp = Invoke-WebRequest -Uri "http://localhost:5001/swagger/v1/swagger.json" -UseBasicParsing -TimeoutSec 2
            if ($resp.StatusCode -eq 200) {
                $ready = $true
                break
            }
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }

    if (-not $ready) {
        throw "Services did not become ready in time."
    }

    Write-Host ""
    Write-Host "Both services are running:" -ForegroundColor Green
    Write-Host "  Swagger UI : http://localhost:5001/swagger"
    Write-Host "  REST API   : http://localhost:5001/api"
    Write-Host "  WebSocket  : ws://localhost:5001/ws/bookings"
    Write-Host "  SOAP 1.1   : http://localhost:5003/soap/availability?singleWsdl (internal only)"
    Write-Host "  gRPC (h2c) : http://localhost:5002 (internal only)"
    Write-Host ""
    Write-Host "To generate tokens in another terminal, set the same key:" -ForegroundColor Yellow
    Write-Host "  `$env:JWT_SIGNING_KEY = `"$SigningKey`""
    Write-Host "  .\scripts\generate-token.ps1 -Username `"user-2124071`" -Role User"
    Write-Host "  .\scripts\generate-token.ps1 -Username `"admin-2124071`" -Role Admin"
    Write-Host ""
    Write-Host "Press Ctrl+C to stop both services..."

    while (-not $serviceAProc.HasExited -and -not $serviceBProc.HasExited) {
        Start-Sleep -Seconds 1
    }
}
finally {
    foreach ($p in @($serviceAProc, $serviceBProc)) {
        if ($null -ne $p -and -not $p.HasExited) {
            try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch {}
        }
    }
    Write-Host "Stopped services." -ForegroundColor Cyan
}
