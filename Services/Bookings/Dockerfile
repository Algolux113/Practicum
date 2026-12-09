FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json ./
COPY Contracts/ Contracts/
COPY Services/Shared/Presentation/ Services/Shared/Presentation/
COPY Services/Bookings/ Services/Bookings/
RUN dotnet publish Services/Bookings/Presentation/Practicum.Bookings.Presentation.csproj \
    --configuration Release --output /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app/ ./
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Practicum.Bookings.Presentation.dll"]
