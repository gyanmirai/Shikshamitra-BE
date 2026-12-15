[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Enter', 'Exit')]
    [string]$Mode
)

$ErrorActionPreference = 'Stop'

if ($env:GITHUB_RUN_ID -notmatch '^\d+$' -or $env:GITHUB_RUN_ATTEMPT -notmatch '^\d+$') {
    throw 'A GitHub deployment run ID and attempt are required.'
}

$scm = & (Join-Path $PSScriptRoot 'Get-AzureScmConnection.ps1') -ExpectedSiteName 'shikshamitra-dev'
$offlineRequest = @{
    Uri = "$($scm.BaseUrl)/api/vfs/site/wwwroot/app_offline.htm"
    Authentication = 'Basic'
    Credential = $scm.Credential
    MaximumRedirection = 0
    SkipHttpErrorCheck = $true
    TimeoutSec = 20
}
$marker = "shikshamitra-staging-deploy:$($env:GITHUB_RUN_ID):$($env:GITHUB_RUN_ATTEMPT)"
$markerPattern = '<!-- shikshamitra-staging-deploy:\d+:\d+ -->'

function Get-StagingMaintenanceFile {
    # Retry the read only. A timed-out PUT or DELETE may already have changed the file.
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $response = Invoke-WebRequest @offlineRequest
            if ($response.StatusCode -notin 408, 429, 500, 502, 503, 504 -or $attempt -eq 3) {
                return $response
            }
            $reason = "HTTP $($response.StatusCode)"
        }
        catch [System.Net.Http.HttpRequestException], [System.OperationCanceledException], [System.TimeoutException] {
            if ($attempt -eq 3) { throw }
            $reason = $_.Exception.GetType().Name
        }

        Write-Warning "Staging maintenance check attempt $attempt/3 failed ($reason); retrying."
        Start-Sleep -Seconds (2 * $attempt)
    }
}

$offlineFile = Get-StagingMaintenanceFile

if ($offlineFile.StatusCode -notin 200, 404) {
    throw "Azure SCM returned HTTP $($offlineFile.StatusCode) while checking staging maintenance."
}

if ($Mode -eq 'Exit') {
    if ($offlineFile.StatusCode -eq 404 -or !$offlineFile.Content.Contains("<!-- $marker -->")) { return }

    $etag = @($offlineFile.Headers.ETag)[0]
    if (!$etag) { throw 'Azure SCM did not return an ETag for the staging maintenance file.' }
    $result = Invoke-WebRequest @offlineRequest -Method Delete -Headers @{ 'If-Match' = $etag }
    if ($result.StatusCode -notin 200, 204, 404) {
        throw "Azure SCM returned HTTP $($result.StatusCode) while resuming staging."
    }

    Write-Output 'Removed the staging maintenance file for this deployment.'
    return
}

$headers = @{}
if ($offlineFile.StatusCode -eq 200) {
    if ($offlineFile.Content -notmatch $markerPattern) {
        throw 'Staging already has a maintenance file from another source.'
    }
    # Main-only workflow concurrency prevents an earlier run from deploying at the same time.
    $etag = @($offlineFile.Headers.ETag)[0]
    if (!$etag) { throw 'Azure SCM did not return an ETag for the staging maintenance file.' }
    $headers['If-Match'] = $etag
}

$body = "<!doctype html><title>Staging maintenance</title><p>A staging update is in progress.</p><!-- $marker -->"
$result = Invoke-WebRequest @offlineRequest -Method Put -Headers $headers -ContentType 'text/html; charset=utf-8' -Body $body
if ($result.StatusCode -notin 200, 201, 204) {
    throw "Azure SCM returned HTTP $($result.StatusCode) while pausing staging."
}
Write-Output "Azure SCM accepted the staging maintenance file (HTTP $($result.StatusCode))."

$probeUri = 'https://stage-api.gyanmirai.in/.well-known/openid-configuration'
$probeAttempts = 6
foreach ($attempt in 1..$probeAttempts) {
    $probe = $null
    try {
        # App Service can take longer to return the maintenance response while IIS drains.
        $probe = Invoke-WebRequest -Uri $probeUri -MaximumRedirection 0 -SkipHttpErrorCheck -TimeoutSec 45
    }
    catch {
        Write-Output "Staging maintenance probe $attempt/$probeAttempts failed ($($_.Exception.GetType().Name))."
    }

    if ($null -ne $probe) {
        $hasCurrentMarker = ([string]$probe.Content).Contains("<!-- $marker -->")
        Write-Output "Staging maintenance probe $attempt/$probeAttempts returned HTTP $($probe.StatusCode) (current marker: $hasCurrentMarker)."
        if ($probe.StatusCode -eq 503 -and $hasCurrentMarker) {
            # IIS can serve the maintenance page while the previous in-process app is still shutting down.
            Start-Sleep -Seconds 15
            Write-Output 'IIS is serving the staging maintenance page for this deployment.'
            return
        }
    }
    if ($attempt -lt $probeAttempts) { Start-Sleep -Seconds 3 }
}

throw 'Staging did not enter maintenance mode. No release files were copied.'
