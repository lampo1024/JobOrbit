$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
function Invoke-DotNet { & dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $LASTEXITCODE" } }
Invoke-DotNet restore EventScheduler.sln
Invoke-DotNet build EventScheduler.sln -c Release --no-restore
Invoke-DotNet test EventScheduler.sln -c Release --no-build --filter 'Category!=MySql'
if ($env:ES_TEST_MYSQL) { Invoke-DotNet test EventScheduler.sln -c Release --no-build --filter 'Category=MySql' }
New-Item -ItemType Directory -Path artifacts -Force | Out-Null
Get-ChildItem src -Recurse -Filter *.csproj | ForEach-Object { Invoke-DotNet pack $_.FullName -c Release --no-build -o artifacts }
