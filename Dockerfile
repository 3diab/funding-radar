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
RUN apt-get update && apt-get install -y nginx openssl curl && rm -rf /var/lib/apt/lists/*

# Generate self-signed cert for HTTPS
RUN openssl req -x509 -nodes -days 365 -newkey rsa:2048 \
    -keyout /etc/ssl/private/selfsigned.key \
    -out /etc/ssl/certs/selfsigned.crt \
    -subj "/CN=localhost"

# Copy Nginx config
COPY nginx.conf /etc/nginx/sites-available/default

# Copy static build output
COPY --from=web-build /app/out /usr/share/nginx/html

# Start both Nginx and .NET API
COPY start.sh /start.sh
RUN chmod +x /start.sh

EXPOSE 80
ENV ASPNETCORE_URLS=http://+:5000

# Fail the container's health when the API behind nginx is not answering:
# the platform then recreates it instead of leaving a static site with a
# dead API behind.
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 \
    CMD curl -fsS http://localhost:5000/healthz || exit 1

CMD ["/start.sh"]
