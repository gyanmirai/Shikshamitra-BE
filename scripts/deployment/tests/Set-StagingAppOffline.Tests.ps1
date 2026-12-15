#requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$deploymentScript = Join-Path $PSScriptRoot '../Set-StagingAppOffline.ps1'
$offlineTest = @{
    ScmUri = 'https://shikshamitra-dev.scm.azurewebsites.net/api/vfs/site/wwwroot/app_offline.htm'
    StartupUri = 'https://stage-api.gyanmirai.in/.well-known/openid-configuration'
}
$ownedMarker = '<!-- shikshamitra-staging-deploy:42:1 -->'
$previousMarker = '<!-- shikshamitra-staging-deploy:41:1 -->'

function Invoke-WebRequest {
    param(
        [string]$Uri, [string]$Method = 'Get', [string]$Authentication,
        [pscredential]$Credential, [int]$MaximumRedirection, [switch]$SkipHttpErrorCheck,
        [int]$TimeoutSec, [hashtable]$Headers, [string]$ContentType, [string]$Body
    )

    if ($Uri -cnotin @($offlineTest.ScmUri, $offlineTest.StartupUri) -or $offlineTest.Responses.Count -eq 0) {
        throw "Unexpected HTTP request: $Method $Uri"
    }
    $offlineTest.Requests.Add([pscustomobject]@{
        Uri = $Uri
        Method = $Method
        Headers = $Headers
        Body = $Body
        TimeoutSec = $TimeoutSec
    })
    $response = $offlineTest.Responses.Dequeue()
    if ($response -is [Exception]) { throw $response }
    return $response
}

function Start-Sleep {
    param([int]$Seconds)
}

function New-TestResponse([int]$StatusCode, [string]$Content = '', [string]$ETag = '') {
    return [pscustomobject]@{ StatusCode = $StatusCode; Content = $Content; Headers = @{ ETag = $ETag } }
}

function Invoke-DrainTest {
    param([string]$Mode, [object[]]$Responses, [string]$ExpectedMethods, [string]$ExpectedError)

    $offlineTest.Responses = [System.Collections.Generic.Queue[object]]::new($Responses)
    $offlineTest.Requests = [System.Collections.Generic.List[object]]::new()
    $offlineTest.Messages = [System.Collections.Generic.List[string]]::new()
    try {
        & $deploymentScript -Mode $Mode | ForEach-Object { $offlineTest.Messages.Add([string]$_) }
        if ($ExpectedError) { throw "Expected a failure containing '$ExpectedError'." }
    }
    catch {
        if (!$ExpectedError -or !$_.Exception.Message.Contains($ExpectedError) -or
            $_.Exception.Message.StartsWith('Expected a failure')) { throw }
    }
    $actualMethods = $offlineTest.Requests.Method -join ' '
    if ($actualMethods -cne $ExpectedMethods -or $offlineTest.Responses.Count -ne 0) {
        throw "Expected requests '$ExpectedMethods', sent '$actualMethods'."
    }
}

$originalProfile = $env:AZURE_PUBLISH_PROFILE
$originalRun = $env:GITHUB_RUN_ID
$originalAttempt = $env:GITHUB_RUN_ATTEMPT
try {
    $env:AZURE_PUBLISH_PROFILE = '<publishData><publishProfile publishMethod="MSDeploy" publishUrl="shikshamitra-dev.scm.azurewebsites.net" userName="test" userPWD="fake" /></publishData>'
    $env:GITHUB_RUN_ID = '42'
    $env:GITHUB_RUN_ATTEMPT = '1'

    $timeout = [System.Threading.Tasks.TaskCanceledException]::new('Synthetic request timeout.')
    Invoke-DrainTest -Mode Enter -ExpectedMethods 'Get Get Put Get' -Responses @(
        $timeout; (New-TestResponse 404); (New-TestResponse 201); (New-TestResponse 503 $ownedMarker)
    )
    if (!$offlineTest.Requests[2].Body.Contains($ownedMarker)) { throw 'The drain must write its own run marker.' }
    if ($offlineTest.Requests[3].Uri -ne $offlineTest.StartupUri -or $offlineTest.Requests[3].TimeoutSec -ne 45) {
        throw 'The drain must allow 45 seconds for the public staging probe.'
    }

    Invoke-DrainTest -Mode Exit -ExpectedMethods 'Get Get Delete' -Responses @(
        (New-TestResponse 503); (New-TestResponse 200 $ownedMarker '"current"'); (New-TestResponse 204)
    )
    if ($offlineTest.Requests[2].Headers['If-Match'] -cne '"current"') {
        throw 'The cleanup must send the ETag it read for this deployment.'
    }

    Invoke-DrainTest -Mode Exit -ExpectedMethods 'Get' -Responses @((New-TestResponse 200 $previousMarker '"previous"'))
    Invoke-DrainTest -Mode Enter -ExpectedMethods 'Get' -Responses @((New-TestResponse 401)) -ExpectedError 'HTTP 401'
    Invoke-DrainTest -Mode Enter -ExpectedMethods 'Get Get Get' -Responses @(
        (New-TestResponse 504); (New-TestResponse 504); (New-TestResponse 504)
    ) -ExpectedError 'HTTP 504'
    Invoke-DrainTest -Mode Enter -ExpectedMethods 'Get Put' -Responses @(
        (New-TestResponse 404); $timeout
    ) -ExpectedError 'Synthetic request timeout.'

    $privateBody = 'synthetic response body'
    Invoke-DrainTest -Mode Enter -ExpectedMethods 'Get Put Get Get Get Get Get Get' -Responses @(
        (New-TestResponse 404); (New-TestResponse 201)
        $timeout
        (New-TestResponse 200 "$ownedMarker $privateBody")
        (New-TestResponse 503 $previousMarker)
        (New-TestResponse 502)
        (New-TestResponse 302)
        (New-TestResponse 503 $privateBody)
    ) -ExpectedError 'No release files were copied.'
    $probeLog = $offlineTest.Messages -join [Environment]::NewLine
    foreach ($message in @(
        'Azure SCM accepted the staging maintenance file (HTTP 201).'
        'Staging maintenance probe 1/6 failed (TaskCanceledException).'
        'Staging maintenance probe 2/6 returned HTTP 200 (current marker: True).'
        'Staging maintenance probe 3/6 returned HTTP 503 (current marker: False).'
    )) {
        if (!$probeLog.Contains($message)) { throw "Expected the diagnostic '$message'." }
    }
    if ($probeLog -match 'synthetic response body|Synthetic request timeout|shikshamitra-staging-deploy:') {
        throw 'Diagnostics included response content, exception details, or deployment markers.'
    }
}
finally {
    $env:AZURE_PUBLISH_PROFILE = $originalProfile
    $env:GITHUB_RUN_ID = $originalRun
    $env:GITHUB_RUN_ATTEMPT = $originalAttempt
}

Write-Output 'Seven staging maintenance regression cases passed.'
