FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project files for restore
COPY ["src/FundingRadar.Api/FundingRadar.Api.csproj", "FundingRadar.Api/"]
COPY ["src/FundingRadar.Core/FundingRadar.Core.csproj", "FundingRadar.Core/"]
COPY ["src/FundingRadar.Infrastructure/FundingRadar.Infrastructure.csproj", "FundingRadar.Infrastructure/"]
RUN dotnet restore "FundingRadar.Api/FundingRadar.Api.csproj"

# Copy source files
COPY src/ .

WORKDIR "/src/FundingRadar.Api"
RUN dotnet build "FundingRadar.Api.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "FundingRadar.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=publish /app/publish .
EXPOSE 80
ENTRYPOINT ["dotnet", "FundingRadar.Api.dll"]
