#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet restore JobOrbit.sln
dotnet build JobOrbit.sln -c Release --no-restore
dotnet test JobOrbit.sln -c Release --no-build --filter 'Category!=MySql'
if [[ -n "${ES_TEST_MYSQL:-}" ]]; then
  dotnet test JobOrbit.sln -c Release --no-build --filter 'Category=MySql'
fi
mkdir -p artifacts
for project in src/*/*.csproj; do
  dotnet pack "$project" -c Release --no-build -p:SkipDashboardClientBuild=true -o artifacts
done
