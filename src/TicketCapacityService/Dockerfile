FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY assignment-config.json ./
COPY Protos/ ./Protos/
COPY src/TicketCapacityService/TicketCapacityService.csproj ./src/TicketCapacityService/
RUN dotnet restore ./src/TicketCapacityService/TicketCapacityService.csproj

COPY src/TicketCapacityService/ ./src/TicketCapacityService/
RUN dotnet publish ./src/TicketCapacityService/TicketCapacityService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

ENV GrpcPort=5002
EXPOSE 5002

ENTRYPOINT ["dotnet", "TicketCapacityService.dll"]
