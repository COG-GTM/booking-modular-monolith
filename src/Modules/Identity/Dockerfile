FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder

WORKDIR /src
COPY .editorconfig global.json Directory.Build.props NuGet.Config ./
COPY nuget-feed ./nuget-feed
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Aspire/src/ServiceDefaults/ src/Aspire/src/ServiceDefaults/
COPY src/Modules/Identity/src/Identity.csproj src/Modules/Identity/src/
COPY src/Modules/Identity/Host/Identity.Host.csproj src/Modules/Identity/Host/
RUN dotnet restore src/Modules/Identity/Host/Identity.Host.csproj

COPY src/Modules/Identity/src/ src/Modules/Identity/src/
COPY src/Modules/Identity/Host/ src/Modules/Identity/Host/
RUN dotnet publish src/Modules/Identity/Host/Identity.Host.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0

WORKDIR /app
COPY --from=builder /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV Jwt__MetadataAddress=http://localhost:8080/.well-known/openid-configuration
EXPOSE 8080
ENTRYPOINT ["dotnet", "Identity.Host.dll"]
