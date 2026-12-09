FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json ./
COPY Services/Shared/Presentation/ Services/Shared/Presentation/
COPY Services/Users/ Services/Users/
RUN dotnet publish Services/Users/Presentation/Practicum.Users.Presentation.csproj \
    --configuration Release --output /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app/ ./
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Practicum.Users.Presentation.dll"]
