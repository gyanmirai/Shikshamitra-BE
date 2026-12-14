[CmdletBinding()]
param([Parameter(Mandatory)][string]$ExpectedScmHost)

$ErrorActionPreference = 'Stop'

try {
    [xml]$document = $env:AZURE_PUBLISH_PROFILE
}
catch {
    throw 'The Azure publish profile could not be parsed.'
}

# azure/webapps-deploy uses the first publish profile in the XML.
$profile = $document.publishData.publishProfile | Select-Object -First 1
$scmEndpoint = [string]$profile.publishUrl
if ($profile.publishMethod -ne 'MSDeploy' -or $scmEndpoint -notin @($ExpectedScmHost, "${ExpectedScmHost}:443")) {
    throw 'The first Azure publish profile must be the MSDeploy profile for the expected staging SCM host.'
}
if (!$profile.userName -or !$profile.userPWD) {
    throw 'The Azure publish profile is missing its deployment credentials.'
}

$password = ConvertTo-SecureString -String $profile.userPWD -AsPlainText -Force
[pscustomobject]@{
    BaseUrl = "https://$ExpectedScmHost"
    Credential = [pscredential]::new($profile.userName, $password)
}
