#!/usr/bin/env bash
set -e
cd "$(dirname "$0")"
echo "Starting WFR Studio at http://localhost:5050/ ..."
(sleep 2 && (open "http://localhost:5050/" 2>/dev/null || xdg-open "http://localhost:5050/" 2>/dev/null || true)) &
dotnet run -c Release -- ui --port 5050
