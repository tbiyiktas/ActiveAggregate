#!/usr/bin/env bash
set -euo pipefail

dotnet restore ActiveAggregate.sln
dotnet build ActiveAggregate.sln --configuration Release --no-restore
dotnet test ActiveAggregate.sln --configuration Release --no-build
dotnet run --project src/ActiveAggregate.Examples.ExamAttempt.Console --configuration Release --no-build
