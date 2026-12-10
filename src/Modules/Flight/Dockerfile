FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder
WORKDIR /src

COPY .editorconfig global.json Directory.Build.props NuGet.Config ./
COPY nuget-feed ./nuget-feed
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Contracts/Grpc/Booking.Grpc.Contracts.csproj src/Contracts/Grpc/
COPY src/Aspire/src/ServiceDefaults/ServiceDefaults.csproj src/Aspire/src/ServiceDefaults/
COPY src/Modules/Flight/src/Flight.csproj src/Modules/Flight/src/
COPY src/Modules/Flight/Host/Flight.Host.csproj src/Modules/Flight/Host/
RUN dotnet restore src/Modules/Flight/Host/Flight.Host.csproj

COPY src/Contracts/Grpc/ src/Contracts/Grpc/
COPY src/Aspire/src/ServiceDefaults/ src/Aspire/src/ServiceDefaults/
COPY src/Modules/Flight/src/ src/Modules/Flight/src/
COPY src/Modules/Flight/Host/ src/Modules/Flight/Host/
RUN dotnet publish src/Modules/Flight/Host/Flight.Host.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=builder /app/publish .
ENV Kestrel__Endpoints__Http__Url=http://0.0.0.0:5202 \
    Kestrel__Endpoints__Grpc__Url=http://0.0.0.0:5203
EXPOSE 5202 5203
USER $APP_UID
ENTRYPOINT ["dotnet", "Flight.Host.dll"]
