param(
    [Parameter(Mandatory = $false)]
    [string]$Tag = "v1.0.0",

    [Parameter(Mandatory = $false)]
    [string]$SigningKey = $env:JWT_SIGNING_KEY,

    [Parameter(Mandatory = $false)]
    [switch]$KeepRunning
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Invoke-Native {
    param([scriptblock]$Command)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $Command
    }
    finally {
        $ErrorActionPreference = $prev
    }
}

function Resolve-ToolPath([string]$Preferred, [string]$ExeName) {
    if (Test-Path $Preferred) { return $Preferred }
    $cmd = Get-Command $ExeName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "$ExeName was not found."
}

$docker = Resolve-ToolPath "C:\Program Files\Docker\Docker\resources\bin\docker.exe" "docker.exe"

if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
    $SigningKey = ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N"))
}

$network = "scm-4072-net"
$serviceBName = "scm-4072-ticket-capacity-service"
$serviceAName = "scm-4072-booking-service"
$serviceBImage = "${serviceBName}:${Tag}"
$serviceAImage = "${serviceAName}:${Tag}"

Invoke-Native { & $docker info *> $null }
if ($LASTEXITCODE -ne 0) {
    throw "Docker daemon is not running. Start Docker Desktop first."
}

Write-Host "Building $serviceBImage..." -ForegroundColor Cyan
Invoke-Native { & $docker build -f (Join-Path $repoRoot "src\TicketCapacityService\Dockerfile") -t $serviceBImage $repoRoot }
if ($LASTEXITCODE -ne 0) { throw "Docker build failed for $serviceBImage" }

Write-Host "Building $serviceAImage..." -ForegroundColor Cyan
Invoke-Native { & $docker build -f (Join-Path $repoRoot "src\BookingService\Dockerfile") -t $serviceAImage $repoRoot }
if ($LASTEXITCODE -ne 0) { throw "Docker build failed for $serviceAImage" }

try {
    Invoke-Native { & $docker rm -f $serviceAName $serviceBName 2>$null | Out-Null }
    Invoke-Native { & $docker network inspect $network *> $null }
    if ($LASTEXITCODE -ne 0) {
        Invoke-Native { & $docker network create $network | Out-Null }
    }

    Write-Host "Starting container $serviceBName on network $network..." -ForegroundColor Cyan
    Invoke-Native { & $docker run -d --name $serviceBName --network $network -p 5002:5002 $serviceBImage | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw "Failed to start $serviceBName" }

    Write-Host "Starting container $serviceAName on network $network..." -ForegroundColor Cyan
    Invoke-Native {
        & $docker run -d --name $serviceAName --network $network `
            -p 5001:5001 -p 5003:5003 `
            -e "TicketCapacityGrpcUrl=http://${serviceBName}:5002" `
            -e "JWT_SIGNING_KEY=$SigningKey" `
            $serviceAImage | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw "Failed to start $serviceAName" }

    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri "http://localhost:5001/swagger/v1/swagger.json" -UseBasicParsing -TimeoutSec 2
            if ($resp.StatusCode -eq 200) { $ready = $true; break }
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $ready) { throw "Containerized BookingService did not become ready." }

    $tokenScript = Join-Path $PSScriptRoot "generate-token.ps1"
    $userToken = & $tokenScript -Username "docker-user" -Role User -SigningKey $SigningKey
    $headers = @{ Authorization = "Bearer $userToken" }

    Write-Host "Verifying REST -> gRPC interservice communication..." -ForegroundColor Cyan
    $postBody = @{ resourceId = "4072-R1"; attendeeName = "Docker Verifier"; seats = 2 } | ConvertTo-Json
    $booking = Invoke-RestMethod -Method Post -Uri "http://localhost:5001/api/bookings" -Headers $headers -ContentType "application/json" -Body $postBody
    if ($booking.remainingCapacity -ne 4090) {
        throw "Expected remainingCapacity 4090 after booking 2 seats, got $($booking.remainingCapacity)"
    }
    Write-Host "REST POST succeeded: $($booking.id), remainingCapacity=$($booking.remainingCapacity)" -ForegroundColor Green

    Write-Host "Verifying SOAP -> gRPC interservice communication on port 5003..." -ForegroundColor Cyan
    $soapXml = Get-Content (Join-Path $repoRoot "docs\soap-requests\get-availability.xml") -Raw
    $soapResp = Invoke-WebRequest -Method Post -Uri "http://localhost:5003/soap/availability" `
        -ContentType "text/xml; charset=utf-8" `
        -Headers @{ SOAPAction = '"http://scm-4072.local/soap/availability/IAvailabilitySoapService/GetAvailability"' } `
        -Body $soapXml -UseBasicParsing
    if ($soapResp.Content -notmatch "<AvailableCapacity>4090</AvailableCapacity>") {
        throw "SOAP response did not reflect REST booking capacity 4090."
    }
    Write-Host "SOAP GetAvailability verified: AvailableCapacity=4090" -ForegroundColor Green
}
finally {
    if (-not $KeepRunning) {
        Invoke-Native { & $docker rm -f $serviceAName $serviceBName 2>$null | Out-Null }
        Invoke-Native { & $docker network rm $network 2>$null | Out-Null }
    }
}
