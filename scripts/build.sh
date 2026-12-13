#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet restore EventScheduler.sln
dotnet build EventScheduler.sln -c Release --no-restore
dotnet test EventScheduler.sln -c Release --no-build --filter 'Category!=MySql'
if [[ -n "${ES_TEST_MYSQL:-}" ]]; then
  dotnet test EventScheduler.sln -c Release --no-build --filter 'Category=MySql'
fi
mkdir -p artifacts
for project in src/*/*.csproj; do
  dotnet pack "$project" -c Release --no-build -o artifacts
 done
