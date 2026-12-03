# ---- Stage 1: Build .NET API ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS api-build
WORKDIR /src
COPY ["src/FundingRadar.Api/FundingRadar.Api.csproj", "FundingRadar.Api/"]
COPY ["src/FundingRadar.Core/FundingRadar.Core.csproj", "FundingRadar.Core/"]
COPY ["src/FundingRadar.Infrastructure/FundingRadar.Infrastructure.csproj", "FundingRadar.Infrastructure/"]
RUN dotnet restore "FundingRadar.Api/FundingRadar.Api.csproj"
COPY src/ .
WORKDIR "/src/FundingRadar.Api"
RUN dotnet publish "FundingRadar.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

# ---- Stage 2: Build Next.js frontend ----
FROM node:20-alpine AS web-build
WORKDIR /app
COPY web/package.json web/package-lock.json* ./
RUN npm install
COPY web/ .
RUN npm run build

# ---- Stage 3: Serve with Nginx + API ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Copy published API
COPY --from=api-build /app/publish .

# Install Nginx
RUN apt-get update && apt-get install -y nginx openssl && rm -rf /var/lib/apt/lists/*

# Generate self-signed cert for HTTPS
RUN openssl req -x509 -nodes -days 365 -newkey rsa:2048 \
    -keyout /etc/ssl/private/selfsigned.key \
    -out /etc/ssl/certs/selfsigned.crt \
    -subj "/CN=localhost"

# Nginx config: serve static + proxy /api to .NET
RUN echo 'server {
    listen 80;
    server_name _;

    location / {
        root /usr/share/nginx/html;
        index index.html;
        try_files $uri $uri/ /index.html;
    }

    location /api/ {
        proxy_pass http://localhost:5000/;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection keep-alive;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_cache_bypass $http_upgrade;
        proxy_read_timeout 86400;
    }
}' > /etc/nginx/sites-available/default

# Copy static build
COPY --from=web-build /app/out /usr/share/nginx/html

# Start both Nginx and .NET API
COPY <<'EOF' /start.sh
#!/bin/bash
# Start .NET API in background
dotnet FundingRadar.Api.dll &
# Start Nginx
nginx -g 'daemon off;'
EOF
RUN chmod +x /start.sh

EXPOSE 80
ENV ASPNETCORE_URLS=http://+:5000

CMD ["/start.sh"]
