param(
    [Parameter(Mandatory = $false)]
    [string]$Username = "student-2124071",

    [Parameter(Mandatory = $false)]
    [ValidateSet("User", "Admin")]
    [string]$Role = "User",

    [Parameter(Mandatory = $false)]
    [int]$ExpiresMinutes = 60,

    [Parameter(Mandatory = $false)]
    [string]$Issuer = "scm-4072-auth",

    [Parameter(Mandatory = $false)]
    [string]$Audience = "scm-4072-api",

    [Parameter(Mandatory = $false)]
    [string]$SigningKey = $env:JWT_SIGNING_KEY
)

if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
    Write-Error "Signing key is required via -SigningKey or `$env:JWT_SIGNING_KEY (minimum 32 bytes). Never commit secrets to Git."
    exit 1
}

function ConvertTo-Base64Url([byte[]]$Bytes) {
    return [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$now = [DateTimeOffset]::UtcNow
$iat = $now.ToUnixTimeSeconds()
$exp = $now.AddMinutes($ExpiresMinutes).ToUnixTimeSeconds()

$headerJson = '{"alg":"HS256","typ":"JWT"}'
$payloadObj = [ordered]@{
    sub  = $Username
    name = $Username
    role = $Role
    iss  = $Issuer
    aud  = $Audience
    iat  = $iat
    nbf  = $iat - 60
    exp  = $exp
}
$payloadJson = ($payloadObj | ConvertTo-Json -Compress)

$headerB64 = ConvertTo-Base64Url ([System.Text.Encoding]::UTF8.GetBytes($headerJson))
$payloadB64 = ConvertTo-Base64Url ([System.Text.Encoding]::UTF8.GetBytes($payloadJson))
$unsignedToken = "$headerB64.$payloadB64"

$hmac = [System.Security.Cryptography.HMACSHA256]::new([System.Text.Encoding]::UTF8.GetBytes($SigningKey))
try {
    $sigBytes = $hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($unsignedToken))
}
finally {
    $hmac.Dispose()
}

$sigB64 = ConvertTo-Base64Url $sigBytes
Write-Output "$unsignedToken.$sigB64"
