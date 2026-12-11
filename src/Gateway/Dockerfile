FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder

WORKDIR /src

COPY .editorconfig .
COPY global.json .
COPY Directory.Build.props .
COPY NuGet.Config .
COPY nuget-feed ./nuget-feed

COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Gateway/src/Gateway.csproj src/Gateway/src/
COPY src/Aspire/src/ServiceDefaults/ServiceDefaults.csproj src/Aspire/src/ServiceDefaults/

RUN dotnet restore src/Gateway/src/Gateway.csproj

COPY src/Gateway/src ./src/Gateway/src
COPY src/Aspire/src/ServiceDefaults ./src/Aspire/src/ServiceDefaults

RUN dotnet publish src/Gateway/src/Gateway.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0

WORKDIR /app
COPY --from=builder /app/publish .

ENV ASPNETCORE_URLS=http://+:80
ENV ASPNETCORE_ENVIRONMENT=docker

EXPOSE 80

ENTRYPOINT ["dotnet", "Gateway.dll"]
