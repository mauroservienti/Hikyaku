# syntax=docker/dockerfile:1
# Hikyaku's container image, see docs/design.md section 9 and docs/deployment.md.
# Build from the repository root: docker build -t hikyaku .

FROM node:26-alpine AS ui
WORKDIR /src/ui
COPY src/ui/package.json src/ui/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/ui/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG VERSION=0.0.0-local
WORKDIR /src
# global.json pins the SDK for development; the image's SDK is used here
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Hikyaku/Hikyaku.csproj src/Hikyaku/
COPY src/Hikyaku.Delivery/Hikyaku.Delivery.csproj src/Hikyaku.Delivery/
COPY src/Hikyaku.Storage/Hikyaku.Storage.csproj src/Hikyaku.Storage/
COPY src/Hikyaku.Transports/Hikyaku.Transports.csproj src/Hikyaku.Transports/
RUN dotnet restore src/Hikyaku/Hikyaku.csproj
COPY src/ src/
COPY --from=ui /src/ui/dist src/ui/dist
RUN dotnet publish src/Hikyaku/Hikyaku.csproj --no-restore -c Release -o /app -p:SkipUiBuild=true -p:Version=$VERSION

# The default ASP.NET image includes ICU, which Microsoft.Data.SqlClient needs
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app ./

# Kerberos, which Npgsql and Microsoft.Data.SqlClient load for integrated authentication
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

# The Data Protection key ring, which encrypts destination secrets: mount a volume here and back it up
RUN mkdir /keys && chown "$APP_UID" /keys
VOLUME /keys

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Logging__Console__FormatterName=json
EXPOSE 8080

# The non-root user the .NET images provide
USER $APP_UID
ENTRYPOINT ["dotnet", "Hikyaku.dll"]
