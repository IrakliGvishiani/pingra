# syntax=docker/dockerfile:1
# Build context: repository root. docker build -f docker/worker.Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Pingra.Domain/Pingra.Domain.csproj src/Pingra.Domain/
COPY src/Pingra.Application/Pingra.Application.csproj src/Pingra.Application/
COPY src/Pingra.Infrastructure/Pingra.Infrastructure.csproj src/Pingra.Infrastructure/
COPY src/Pingra.Worker/Pingra.Worker.csproj src/Pingra.Worker/
RUN dotnet restore src/Pingra.Worker/Pingra.Worker.csproj

COPY src/ src/
RUN dotnet publish src/Pingra.Worker/Pingra.Worker.csproj -c Release -o /app --no-restore -p:UseAppHost=false

# The worker serves its management port (health, metrics) with Kestrel: the ASP.NET Core runtime image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .
EXPOSE 8081
USER $APP_UID
ENTRYPOINT ["dotnet", "Pingra.Worker.dll"]
