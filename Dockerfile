# Builds the API for an online server such as Render.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY fove-backend/fove-backend.csproj fove-backend/
RUN dotnet restore fove-backend/fove-backend.csproj -r linux-x64 -p:PublishReadyToRun=true
COPY fove-backend/ fove-backend/
# ReadyToRun prepares the code here, so a small server that was asleep starts sooner
RUN dotnet publish fove-backend/fove-backend.csproj -c Release -o /app --no-restore \
    -r linux-x64 --self-contained false -p:PublishReadyToRun=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# Render sends visitors to this port
ENV ASPNETCORE_HTTP_PORTS=10000
EXPOSE 10000

# Not root
USER $APP_UID
ENTRYPOINT ["dotnet", "fove-backend.dll"]
