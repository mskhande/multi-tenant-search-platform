# Load test. The API must be running: dotnet run -c Release --project src/Api
#   powershell -ExecutionPolicy Bypass -File load-tests\run.ps1                  50 mixed users
#   powershell -ExecutionPolicy Bypass -File load-tests\run.ps1 -Users heavy     the two admins (worst case)
# k6 runs in Docker, nothing to install. SQL Server is only read; nothing is changed.
param(
    [ValidateSet('normal', 'heavy')] [string] $Users = 'normal',
    [int] $Threads = 20,
    [double] $Minutes = 2
)

Write-Host 'Collecting users, suppliers and documents from Tenant_Acme ...'
$command = 'SQLCMDPASSWORD=$MSSQL_SA_PASSWORD /opt/mssql-tools18/bin/sqlcmd -C -b -I -y 0 -S localhost -U sa -d Tenant_Acme -i /dev/stdin'
$output = (Get-Content (Join-Path $PSScriptRoot 'get-data.sql') -Raw | docker exec -i mtsp-sqlserver bash -c $command) -join ''
if ($LASTEXITCODE -ne 0) { Write-Host "SQL failed: $output" -ForegroundColor Red; exit 1 }
$start = $output.IndexOf('{'); $end = $output.LastIndexOf('}')
if ($start -lt 0) { Write-Host "No data returned: $output" -ForegroundColor Red; exit 1 }
$json = $output.Substring($start, $end - $start + 1)
$data = $json | ConvertFrom-Json
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'data.json'), $json)
Write-Host "  $($data.users.Count) users, $($data.suppliers.Count) suppliers, $($data.documents.Count) documents"

docker run --rm -v "${PSScriptRoot}:/tests" -w /tests -e K6_NO_USAGE_REPORT=true -e USERS=$Users -e THREADS=$Threads -e MINUTES=$Minutes grafana/k6:1.4.2 run --quiet search.js
exit $LASTEXITCODE
