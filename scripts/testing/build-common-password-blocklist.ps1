param(
    [Parameter(Mandatory = $true)][string]$SourcePath
)

$ErrorActionPreference = 'Stop'
$expectedSourceHash = 'C2E5696882C603B76BB67A47EE970897E5A76FC4C3F5547ABE3D0CA340C576E0'
if ((Get-FileHash -LiteralPath $SourcePath -Algorithm SHA256).Hash -ne $expectedSourceHash) {
    throw 'The common-password source does not match the reviewed NCSC snapshot.'
}

$fingerprints = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($password in [IO.File]::ReadLines((Resolve-Path -LiteralPath $SourcePath).Path)) {
    if ($password.Length -eq 0) { continue }
    $digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($password.ToLowerInvariant()))
    [void]$fingerprints.Add([Convert]::ToHexString($digest).Substring(0, 32))
}
$sorted = [System.Collections.Generic.List[string]]::new($fingerprints)
$sorted.Sort([StringComparer]::Ordinal)
$target = Join-Path $PSScriptRoot '../../src/ShikshaMitra.Domain/Security/Passwords/Assets/common-passwords.sha256-128'
$output = [IO.File]::Create([IO.Path]::GetFullPath($target))
try {
    foreach ($hash in $sorted) {
        $bytes = [Convert]::FromHexString($hash)
        $output.Write($bytes, 0, $bytes.Length)
    }
}
finally {
    $output.Dispose()
}
Write-Output ("Embedded {0} common-password fingerprints." -f $sorted.Count)
