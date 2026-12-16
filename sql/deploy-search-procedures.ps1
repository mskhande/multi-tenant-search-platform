# Creates or updates the search procedures in every local dev tenant.
# Safe to re-run (CREATE OR ALTER). Uses sqlcmd inside the SQL Server container;
# the password stays in the container (MSSQL_SA_PASSWORD), it is never typed here.
$tenants = 'Tenant_Acme', 'Tenant_Globex'
$files = Get-ChildItem (Join-Path $PSScriptRoot 'tenant-template\search\*.sql') | Sort-Object Name
$failed = 0

foreach ($tenant in $tenants) {
    Write-Host $tenant
    foreach ($file in $files) {
        $command = 'SQLCMDPASSWORD=$MSSQL_SA_PASSWORD /opt/mssql-tools18/bin/sqlcmd -C -b -I -S localhost -U sa -d ' + $tenant
        Get-Content $file.FullName -Raw | docker exec -i mtsp-sqlserver bash -c $command
        if ($LASTEXITCODE -eq 0) { Write-Host "  OK    $($file.BaseName)" -ForegroundColor Green }
        else { Write-Host "  FAIL  $($file.BaseName)" -ForegroundColor Red; $failed++ }
    }
}
if ($failed -eq 0) { Write-Host 'ALL PROCEDURES DEPLOYED' } else { Write-Host "$failed FAILED"; exit 1 }
