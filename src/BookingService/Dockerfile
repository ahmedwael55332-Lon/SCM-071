FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY assignment-config.json ./
COPY Protos/ ./Protos/
COPY src/BookingService/BookingService.csproj ./src/BookingService/
RUN dotnet restore ./src/BookingService/BookingService.csproj

COPY src/BookingService/ ./src/BookingService/
RUN dotnet publish ./src/BookingService/BookingService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

ENV RestPort=5001
ENV SoapPort=5003
EXPOSE 5001 5003

ENTRYPOINT ["dotnet", "BookingService.dll"]
