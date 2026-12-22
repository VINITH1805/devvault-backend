# Stage 1: Build the application
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy the project file and restore dependencies
COPY ["DevVault/DevVault.csproj", "DevVault/"]
RUN dotnet restore "DevVault/DevVault.csproj"

# Copy the rest of the code and build
COPY DevVault/ DevVault/
RUN dotnet publish "DevVault/DevVault.csproj" -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Stage 2: Run the application
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

ENV ASPNETCORE_URLS=http://+:8080 

COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "DevVault.dll"]