# syntax=docker/dockerfile:1
# Build context: repository root. docker build -f docker/demo-target.Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Pingra.DemoTarget/Pingra.DemoTarget.csproj src/Pingra.DemoTarget/
RUN dotnet restore src/Pingra.DemoTarget/Pingra.DemoTarget.csproj

COPY src/Pingra.DemoTarget/ src/Pingra.DemoTarget/
RUN dotnet publish src/Pingra.DemoTarget/Pingra.DemoTarget.csproj -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Pingra.DemoTarget.dll"]
