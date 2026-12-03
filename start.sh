#!/bin/bash
# Start .NET API in background
dotnet FundingRadar.Api.dll &
# Start Nginx
nginx -g 'daemon off;'
