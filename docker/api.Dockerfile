# syntax=docker/dockerfile:1
# Build context: repository root. docker build -f docker/api.Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Small build machines (CI runners, Docker Desktop with little memory): one MSBuild node, not kept alive, workstation GC.
ENV MSBUILDDISABLENODEREUSE=1 DOTNET_gcServer=0

# Restore first (cached until a project file changes).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Pingra.Domain/Pingra.Domain.csproj src/Pingra.Domain/
COPY src/Pingra.Application/Pingra.Application.csproj src/Pingra.Application/
COPY src/Pingra.Infrastructure/Pingra.Infrastructure.csproj src/Pingra.Infrastructure/
COPY src/Pingra.Api/Pingra.Api.csproj src/Pingra.Api/
RUN dotnet restore src/Pingra.Api/Pingra.Api.csproj -m:1

COPY src/ src/
RUN dotnet publish src/Pingra.Api/Pingra.Api.csproj -c Release -o /app --no-restore -p:UseAppHost=false -m:1

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app .
# Non-root user provided by the official image.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Pingra.Api.dll"]
