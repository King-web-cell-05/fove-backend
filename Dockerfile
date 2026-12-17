# Builds the API for an online server such as Render.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY fove-backend/fove-backend.csproj fove-backend/
RUN dotnet restore fove-backend/fove-backend.csproj
COPY fove-backend/ fove-backend/
RUN dotnet publish fove-backend/fove-backend.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# Render sends visitors to this port
ENV ASPNETCORE_HTTP_PORTS=10000
EXPOSE 10000

# Not root
USER $APP_UID
ENTRYPOINT ["dotnet", "fove-backend.dll"]
