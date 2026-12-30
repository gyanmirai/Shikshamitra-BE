param(
  [string]$MobileRoot = (Join-Path $PSScriptRoot '../../../Gyanmirai-Mobile')
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../test/ShikshaMitra.HttpApi.Tests/Academic/Timetable/PortalElectiveContract.json'
$copy = Join-Path $MobileRoot 'test/features/subject_preferences/portal_elective_contract.json'

function Read-ContractExample([string]$Path) {
  $text = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
  $null = ConvertFrom-Json -InputObject $text
  return $text.Replace("`r`n", "`n").Trim()
}

if ((Read-ContractExample $source) -cne (Read-ContractExample $copy)) {
  throw 'Elective examples differ. Review the backend and mobile contract changes before synchronizing the fixture.'
}
Write-Output 'Mobile and backend elective examples match.'
