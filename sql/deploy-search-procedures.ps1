# Creates or updates all read procedures: access + search in every local dev tenant, login in TenantConfig.
# Safe to re-run (CREATE OR ALTER). Uses sqlcmd inside the SQL Server container;
# the password stays in the container (MSSQL_SA_PASSWORD), it is never typed here.
$tenantFolders = 'tenant-template\access', 'tenant-template\search'
$targets = [ordered]@{
    'TenantConfig'  = @('tenantconfig\procedures')
    'Tenant_Acme'   = $tenantFolders
    'Tenant_Globex' = $tenantFolders
}
$failed = 0

foreach ($database in $targets.Keys) {
    Write-Host $database
    $files = $targets[$database] | ForEach-Object { Get-ChildItem (Join-Path $PSScriptRoot "$_\*.sql") | Sort-Object Name }
    foreach ($file in $files) {
        $command = 'SQLCMDPASSWORD=$MSSQL_SA_PASSWORD /opt/mssql-tools18/bin/sqlcmd -C -b -I -S localhost -U sa -d ' + $database
        Get-Content $file.FullName -Raw | docker exec -i mtsp-sqlserver bash -c $command
        if ($LASTEXITCODE -eq 0) { Write-Host "  OK    $($file.BaseName)" -ForegroundColor Green }
        else { Write-Host "  FAIL  $($file.BaseName)" -ForegroundColor Red; $failed++ }
    }
}
if ($failed -eq 0) { Write-Host 'ALL PROCEDURES DEPLOYED' } else { Write-Host "$failed FAILED"; exit 1 }
