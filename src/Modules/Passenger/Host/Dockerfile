FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder
WORKDIR /src

COPY .editorconfig global.json Directory.Build.props NuGet.Config ./
COPY nuget-feed/ nuget-feed/
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Contracts/Grpc/ src/Contracts/Grpc/
COPY src/Aspire/src/ServiceDefaults/ src/Aspire/src/ServiceDefaults/
COPY src/Modules/Passenger/src/Passenger.csproj src/Modules/Passenger/src/
COPY src/Modules/Passenger/Host/Passenger.Host.csproj src/Modules/Passenger/Host/
RUN dotnet restore src/Modules/Passenger/Host/Passenger.Host.csproj

COPY src/Modules/Passenger/src/ src/Modules/Passenger/src/
COPY src/Modules/Passenger/Host/ src/Modules/Passenger/Host/
RUN dotnet publish src/Modules/Passenger/Host/Passenger.Host.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=builder /app/publish .

ENV Kestrel__Endpoints__Http__Url=http://+:5200 \
    Kestrel__Endpoints__Grpc__Url=http://+:5201
EXPOSE 5200 5201
USER $APP_UID
ENTRYPOINT ["dotnet", "Passenger.Host.dll"]
