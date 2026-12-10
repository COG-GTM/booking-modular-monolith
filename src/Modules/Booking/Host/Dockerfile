FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder

WORKDIR /src

COPY .editorconfig global.json Directory.Build.props NuGet.Config ./
COPY nuget-feed ./nuget-feed
COPY src/BuildingBlocks/ ./src/BuildingBlocks/
COPY src/Contracts/Grpc/ ./src/Contracts/Grpc/
COPY src/Aspire/src/ServiceDefaults/ ./src/Aspire/src/ServiceDefaults/
COPY src/Modules/Booking/src/ ./src/Modules/Booking/src/
COPY src/Modules/Booking/Host/ ./src/Modules/Booking/Host/

RUN dotnet publish src/Modules/Booking/Host/Booking.Host.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0

WORKDIR /app
COPY --from=builder /app/publish .

USER $APP_UID
EXPOSE 8080

ENTRYPOINT ["dotnet", "Booking.Host.dll"]
