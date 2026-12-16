#!/bin/bash
# Serve the static site and supervise the .NET API in one container.
# A crashed API process is restarted; if it crashes repeatedly the whole
# container is taken down so the platform's restart policy recreates it.
# (An nginx that outlives a dead API would keep serving pages while every
# API call answers 502, which is exactly what happened during the pilot.)
nginx -g 'daemon off;' &
NGINX_PID=$!
trap 'kill "$NGINX_PID" 2>/dev/null; exit 0' TERM INT

crashes=0
while true; do
  started=$(date +%s)
  dotnet FundingRadar.Api.dll
  code=$?
  # A run that survived a minute counts as healthy: reset the crash counter.
  if [ $(( $(date +%s) - started )) -ge 60 ]; then
    crashes=0
  fi
  if [ "$code" -eq 0 ]; then
    break
  fi
  crashes=$((crashes + 1))
  if [ "$crashes" -ge 5 ]; then
    # The API cannot boot: let the container die and be recreated instead
    # of looping forever behind a healthy-looking static site.
    kill "$NGINX_PID" 2>/dev/null
    exit 1
  fi
  sleep 3
done
kill "$NGINX_PID" 2>/dev/null