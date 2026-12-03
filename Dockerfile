FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

COPY Directory.Build.props NuGet.Config ComprasMonitor.slnx ./
COPY src/ComprasMonitor.Domain/ComprasMonitor.Domain.csproj src/ComprasMonitor.Domain/
COPY src/ComprasMonitor.Persistence/ComprasMonitor.Persistence.csproj src/ComprasMonitor.Persistence/
COPY src/ComprasMonitor.Collector/ComprasMonitor.Collector.csproj src/ComprasMonitor.Collector/
COPY src/ComprasMonitor.Web/ComprasMonitor.Web.csproj src/ComprasMonitor.Web/
RUN dotnet restore src/ComprasMonitor.Web/ComprasMonitor.Web.csproj

COPY src/ src/
RUN dotnet publish src/ComprasMonitor.Web/ComprasMonitor.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
WORKDIR /app
COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "ComprasMonitor.Web.dll"]
