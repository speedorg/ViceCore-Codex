FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY .editorconfig Directory.Build.props ./
COPY src/Api/Api.csproj src/Api/
COPY src/Contract/Contract.csproj src/Contract/
RUN --mount=type=secret,id=ca \
    if [ -f /run/secrets/ca ]; then export SSL_CERT_FILE=/run/secrets/ca; fi; \
    dotnet restore src/Api/Api.csproj
COPY src/Api/*.cs src/Api/
COPY src/Contract/*.cs src/Contract/
RUN dotnet publish src/Api/Api.csproj -c Release --no-restore -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
ENV VICE_KEYS=/keys VICE_PORT=5100 VICE_STAFF_PORT=5101
USER $APP_UID
ENTRYPOINT ["dotnet", "Api.dll"]
