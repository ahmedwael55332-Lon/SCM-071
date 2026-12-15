param(
    [Parameter(Mandatory = $false)]
    [string]$SigningKey = $env:JWT_SIGNING_KEY,

    [Parameter(Mandatory = $false)]
    [string]$KindClusterName = "",

    [Parameter(Mandatory = $false)]
    [switch]$SkipK8sDeploy
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $repoRoot "docs\evidence"
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
$logPath = Join-Path $logDir "task6-cicd-execution.log"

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
    if (-not [string]::IsNullOrWhiteSpace($Preferred) -and (Test-Path $Preferred)) { return $Preferred }
    $cmd = Get-Command $ExeName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

$docker = Resolve-ToolPath "C:\Program Files\Docker\Docker\resources\bin\docker.exe" "docker.exe"
$kubectl = Resolve-ToolPath "C:\Program Files\Docker\Docker\resources\bin\kubectl.exe" "kubectl.exe"
$kind = Resolve-ToolPath "" "kind.exe"

if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
    $SigningKey = ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N"))
}

Start-Transcript -Path $logPath -Force | Out-Null
try {
    Push-Location $repoRoot
    Write-Host "=== SCM-4072 Automated Build / Test / Deploy Pipeline ===" -ForegroundColor Cyan
    Write-Host "Timestamp (UTC): $([DateTime]::UtcNow.ToString('o'))"

    $gitCommit = "local"
    if (Test-Path (Join-Path $repoRoot ".git")) {
        $gitCommit = (Invoke-Native { git rev-parse --short HEAD }).Trim()
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($gitCommit)) {
            throw "Failed to resolve Git commit."
        }
    }
    $imageTag = "git-$gitCommit"
    Write-Host "Source Commit / Image Tag: $imageTag"

    Write-Host "`n[Stage 1] dotnet build SCM-4072.sln" -ForegroundColor Cyan
    Invoke-Native { dotnet build SCM-4072.sln }
    if ($LASTEXITCODE -ne 0) { throw "Build failed; stopping pipeline." }

    Write-Host "`n[Stage 2] Automated Integration Tests (Tasks 1-5)" -ForegroundColor Cyan
    Invoke-Native { dotnet run --project tests/IntegrationTests --no-build }
    if ($LASTEXITCODE -ne 0) { throw "Integration tests failed; stopping pipeline." }

    if ($null -eq $docker) { throw "docker.exe not found." }
    Invoke-Native { & $docker info *> $null }
    if ($LASTEXITCODE -ne 0) { throw "Docker daemon is not running; stopping pipeline." }

    $serviceBImage = "scm-4072-ticket-capacity-service:$imageTag"
    $serviceAImage = "scm-4072-booking-service:$imageTag"

    Write-Host "`n[Stage 3] Build Version-Tagged Docker Images" -ForegroundColor Cyan
    Invoke-Native { & $docker build -f src/TicketCapacityService/Dockerfile -t $serviceBImage -t "scm-4072-ticket-capacity-service:v1.0.0" . }
    if ($LASTEXITCODE -ne 0) { throw "Docker build failed for TicketCapacityService." }
    Invoke-Native { & $docker build -f src/BookingService/Dockerfile -t $serviceAImage -t "scm-4072-booking-service:v1.0.0" . }
    if ($LASTEXITCODE -ne 0) { throw "Docker build failed for BookingService." }

    if (-not [string]::IsNullOrWhiteSpace($KindClusterName) -and $null -ne $kind) {
        Write-Host "`n[Stage 4] Load Images into kind cluster '$KindClusterName'" -ForegroundColor Cyan
        Invoke-Native { & $kind load docker-image $serviceBImage --name $KindClusterName }
        if ($LASTEXITCODE -ne 0) { throw "kind load failed for $serviceBImage" }
        Invoke-Native { & $kind load docker-image $serviceAImage --name $KindClusterName }
        if ($LASTEXITCODE -ne 0) { throw "kind load failed for $serviceAImage" }
    }

    if ($SkipK8sDeploy) {
        Write-Host "`n[Stage 5] Kubernetes deploy skipped (-SkipK8sDeploy)." -ForegroundColor Yellow
        return
    }

    if ($null -eq $kubectl) { throw "kubectl.exe not found." }
    Invoke-Native { & $kubectl cluster-info *> $null }
    if ($LASTEXITCODE -ne 0) { throw "No reachable Kubernetes cluster; enable Kubernetes in Docker Desktop or start kind/minikube." }

    Write-Host "`n[Stage 5] Deploy to Kubernetes Namespace scm-4072" -ForegroundColor Cyan
    Invoke-Native { & $kubectl apply -f k8s/00-namespace.yaml }
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply namespace." }

    $secretYaml = Invoke-Native {
        & $kubectl create secret generic scm-4072-jwt-secret -n scm-4072 `
            --from-literal="jwt-signing-key=$SigningKey" --dry-run=client -o yaml
    }
    Invoke-Native { $secretYaml | & $kubectl apply -f - }
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply runtime Secret." }

    Invoke-Native { & $kubectl apply -f k8s/02-ticket-capacity.yaml }
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply ticket-capacity-service." }
    Invoke-Native { & $kubectl apply -f k8s/03-booking.yaml }
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply booking-service." }

    Invoke-Native { & $kubectl set image deployment/ticket-capacity-service -n scm-4072 "ticket-capacity-service=$serviceBImage" }
    Invoke-Native { & $kubectl set image deployment/booking-service -n scm-4072 "booking-service=$serviceAImage" }
    Invoke-Native { & $kubectl rollout status deployment/ticket-capacity-service -n scm-4072 --timeout=120s }
    if ($LASTEXITCODE -ne 0) { throw "TicketCapacityService rollout failed." }
    Invoke-Native { & $kubectl rollout status deployment/booking-service -n scm-4072 --timeout=120s }
    if ($LASTEXITCODE -ne 0) { throw "BookingService rollout failed." }

    Write-Host "`nCluster state in namespace scm-4072:" -ForegroundColor Green
    Invoke-Native { & $kubectl get all -n scm-4072 }
    Write-Host "`nPIPELINE SUCCEEDED." -ForegroundColor Green
}
finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
