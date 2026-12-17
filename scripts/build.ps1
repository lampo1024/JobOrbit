$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
function Invoke-DotNet { & dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $LASTEXITCODE" } }
Invoke-DotNet restore JobOrbit.sln
Invoke-DotNet build JobOrbit.sln -c Release --no-restore
Invoke-DotNet test JobOrbit.sln -c Release --no-build --filter 'Category!=MySql'
# 同一个 MySQL 库只允许一个调度所有者，两个框架的集成测试必须串行运行。
if ($env:ES_TEST_MYSQL) { Invoke-DotNet test JobOrbit.sln -c Release --no-build -p:TestTfmsInParallel=false --filter 'Category=MySql' }
New-Item -ItemType Directory -Path artifacts -Force | Out-Null
Get-ChildItem src/*/*.csproj | ForEach-Object { Invoke-DotNet pack $_.FullName -c Release --no-build -p:SkipDashboardClientBuild=true -o artifacts }
